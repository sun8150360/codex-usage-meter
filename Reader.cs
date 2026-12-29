using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

public sealed class UsageRow
{
    public DateTime Time;
    public string FileId, ParentId, Account, Turn, Model, Plan, Tier, Effort;
    public long Input, Cached, CacheWrite, Output;
    public long Reset;
    public double Used = -1;
    public long ShortReset;
    public double ShortUsed = -1;
    public bool Compaction;
    internal string EventId, Response;
}

// One background polling thread owns a reader. Published rows are never mutated.
public sealed class UsageReader
{
    private readonly string home;
    private readonly Dictionary<string, Cursor> files =
        new Dictionary<string, Cursor>(StringComparer.OrdinalIgnoreCase);
    private sealed class BufferSet
    {
        public readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        public readonly byte[] Chunk = new byte[256 * 1024];
        public readonly byte[] Split = new byte[1024 * 1024];
    }
    private readonly BufferSet primaryBuffer = new BufferSet();
    private long indexLength = -1;
    private DateTime indexWrite;
    private readonly string cacheDirectory;
    public int CompressedFiles { get; private set; }
    public int DuplicateCount { get; private set; }
    public int CacheHits { get; private set; }
    public int Errors { get; private set; }
    public Dictionary<string, string> Titles { get; private set; }
    public List<UsageRow> LatestSettings { get; private set; }

    private sealed class Cursor
    {
        public long Next, Length, SkipBefore = -1;
        public DateTime Modified, Created, Started;
        public bool HasMeta, OtherProvider;
        public string Id = "", Parent = "", Account = "", Turn = "", Model = "";
        public string Tier, Effort;
        public bool Reviewing;
        public UsageRow LastSetting;
        public long Input, Cached, CacheWrite, Output;
        public bool HaveTotal;
        public int BadLines;
        public bool Compressed, Loaded, Saved;
        public string CachePath;
        public UsageRow Pending, Marked;
        public int Repeated;
        public readonly HashSet<string> ResponseIds = new HashSet<string>(StringComparer.Ordinal);
        public readonly List<UsageRow> Rows = new List<UsageRow>();
    }

    public UsageReader(string codexHome) : this(codexHome, DefaultCache()) { }

    // A null cache directory explicitly disables disk caching.
    public UsageReader(string codexHome, string cacheFolder)
    {
        home = codexHome;
        cacheDirectory = cacheFolder;
        Titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private static string DefaultCache()
    {
        string path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return path.Length == 0 ? null : Path.Combine(path, "CodexUsageMeter", "Cache", "v1");
    }

    public List<UsageRow> Scan()
    {
        Errors = CompressedFiles = DuplicateCount = CacheHits = 0;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<UsageRow>();
        var pending = new List<FileInfo>();
        foreach (string name in new[] { "sessions", "archived_sessions" })
        {
            var folder = new DirectoryInfo(Path.Combine(home, name));
            if (!folder.Exists) continue;
            try
            {
                foreach (FileInfo f in folder.EnumerateFiles("*.jsonl*", SearchOption.AllDirectories))
                {
                    bool compressed = f.Name.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase);
                    if ((!compressed && !f.Name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) ||
                        (f.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    if (compressed) CompressedFiles++;
                    found.Add(f.FullName);
                    Cursor c;
                    if (!files.TryGetValue(f.FullName, out c) || c.Length < 0 || c.Created != f.CreationTimeUtc ||
                        f.Length < c.Length || (compressed && f.Length != c.Length) ||
                        (f.Length == c.Length && c.Modified != f.LastWriteTimeUtc))
                    {
                        string stem = compressed ? Path.GetFileNameWithoutExtension(f.Name) : f.Name;
                        c = new Cursor { Created = f.CreationTimeUtc, Id = Path.GetFileNameWithoutExtension(stem),
                                         Compressed = compressed, CachePath = CacheFile(f.FullName) };
                        if (c.Id.Length >= 36)
                        {
                            Guid id;
                            if (Guid.TryParse(c.Id.Substring(c.Id.Length - 36), out id)) c.Id = id.ToString();
                        }
                        files[f.FullName] = c;
                    }
                    if (f.Length != c.Length) pending.Add(f);
                    else if (c.CachePath != null && !c.Saved && c.Length > 0 &&
                             c.Modified < DateTime.UtcNow.AddMinutes(-1)) SaveCache(c);
                }
            }
            catch (IOException) { Errors++; }
            catch (UnauthorizedAccessException) { Errors++; }
        }
        foreach (var path in new List<string>(files.Keys))
            if (!found.Contains(path)) files.Remove(path);

        // Parallelize the initial scan only. Each file and parser is owned by a
        // single worker. The file map stays read-only until all workers finish.
        long backlog = 0;
        foreach (FileInfo f in pending) backlog += f.Length - files[f.FullName].Next;
        int workers = backlog >= 32 * 1024 * 1024
            ? Math.Min(4, Math.Min(pending.Count, Environment.ProcessorCount)) : 1;
        if (workers > 1)
        {
            pending.Sort((a, b) => b.Length.CompareTo(a.Length));
            int next = -1, failed = 0;
            Parallel.For(0, workers, i =>
            {
                var buffers = i == 0 ? primaryBuffer : new BufferSet();
                int j;
                while ((j = Interlocked.Increment(ref next)) < pending.Count)
                    if (!Refresh(pending[j], buffers)) Interlocked.Increment(ref failed);
            });
            Errors += failed;
        }
        else
        {
            foreach (FileInfo f in pending) if (!Refresh(f, primaryBuffer)) Errors++;
        }
        LatestSettings = new List<UsageRow>();
        // Merge events, not whole sessions. Archive copies can overlap real continuation shards.
        var bySession = new Dictionary<string, List<Cursor>>(StringComparer.Ordinal);
        foreach (Cursor c in files.Values)
        {
            if (c.Length < 0) continue;
            if (c.Loaded) CacheHits++;
            DuplicateCount += c.Repeated;
            if (c.LastSetting != null) LatestSettings.Add(c.LastSetting);
            Errors += c.BadLines;
            if (c.Rows.Count == 0) continue;
            string key = c.Account + "\n" + c.Id;
            List<Cursor> group;
            if (!bySession.TryGetValue(key, out group)) bySession[key] = group = new List<Cursor>();
            group.Add(c);
        }
        foreach (var group in bySession.Values)
        {
            if (group.Count == 1) { result.AddRange(group[0].Rows); continue; }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Cursor c in group)
            {
                foreach (var row in c.Rows)
                {
                    if (seen.Contains(row.EventId)) DuplicateCount++;
                    else result.Add(row);
                }
                foreach (var row in c.Rows) seen.Add(row.EventId);
            }
        }
        ReadTitles();
        return result;
    }

    private bool Refresh(FileInfo f, BufferSet buffers)
    {
        Cursor c = files[f.FullName];
        try
        {
            if (c.Length == 0 && TryCache(f, c)) return true;
            c.Saved = c.Loaded = false;
            ReadNew(f, c, buffers);
            c.Length = f.Length;
            c.Modified = f.LastWriteTimeUtc;
            if (c.Compressed || c.Modified < DateTime.UtcNow.AddMinutes(-1)) SaveCache(c);
            return true;
        }
        catch (IOException) { c.Length = -1; c.Rows.Clear(); return false; }
        catch (UnauthorizedAccessException) { c.Length = -1; c.Rows.Clear(); return false; }
        catch (InvalidDataException) { c.Length = -1; c.Rows.Clear(); return false; }
    }

    // A cache entry is disposable. Never save the source JSON, titles, prompts or tokens
    // used for authentication. DPAPI binds the metadata and counters to this Windows user.
    private const int CacheVersion = 2;
    private const int MaxCache = 32 * 1024 * 1024;
    private string CacheFile(string path)
    {
        if (String.IsNullOrEmpty(cacheDirectory)) return null;
        try
        {
            using (var hash = SHA256.Create())
                return Path.Combine(cacheDirectory, BitConverter.ToString(hash.ComputeHash(
                    Encoding.UTF8.GetBytes(path.ToUpperInvariant()))).Replace("-", "") + ".bin");
        }
        catch (CryptographicException) { return null; }
    }

    private static void WriteRow(BinaryWriter w, UsageRow row)
    {
        w.Write(row.Time.ToBinary());
        w.Write(row.Turn ?? ""); w.Write(row.Model ?? ""); w.Write(row.Plan ?? "");
        w.Write(row.Tier ?? ""); w.Write(row.Effort ?? "");
        w.Write(row.Input); w.Write(row.Cached); w.Write(row.CacheWrite); w.Write(row.Output);
        w.Write(row.Reset); w.Write(row.Used); w.Write(row.ShortReset); w.Write(row.ShortUsed);
        w.Write(row.Compaction); w.Write(row.EventId ?? ""); w.Write(row.Response ?? "");
    }

    private static UsageRow ReadRow(BinaryReader r, Cursor c)
    {
        return new UsageRow {
            FileId=c.Id, ParentId=c.Parent, Account=c.Account, Time=DateTime.FromBinary(r.ReadInt64()),
            Turn=r.ReadString(), Model=r.ReadString(), Plan=r.ReadString(), Tier=r.ReadString(), Effort=r.ReadString(),
            Input=r.ReadInt64(), Cached=r.ReadInt64(), CacheWrite=r.ReadInt64(), Output=r.ReadInt64(),
            Reset=r.ReadInt64(), Used=r.ReadDouble(), ShortReset=r.ReadInt64(), ShortUsed=r.ReadDouble(),
            Compaction=r.ReadBoolean(), EventId=r.ReadString(), Response=r.ReadString()
        };
    }

    private static byte[] Entropy(Cursor c)
    {
        return Encoding.UTF8.GetBytes("CodexUsageMeter/" + Path.GetFileName(c.CachePath));
    }

    private static bool TryCache(FileInfo f, Cursor c)
    {
        if (c.CachePath == null) return false;
        try
        {
            FileInfo cache = new FileInfo(c.CachePath);
            if (!cache.Exists || cache.Length > MaxCache || (cache.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(cache.FullName), Entropy(c), DataProtectionScope.CurrentUser);
            using (var r = new BinaryReader(new MemoryStream(data, false)))
            {
                if (r.ReadInt32() != CacheVersion || r.ReadInt64() != f.Length ||
                    r.ReadInt64() != f.LastWriteTimeUtc.Ticks || r.ReadInt64() != f.CreationTimeUtc.Ticks) return false;
                c.Id = r.ReadString(); c.Account = r.ReadString(); c.Parent = r.ReadString();
                c.HasMeta = r.ReadBoolean(); c.OtherProvider = r.ReadBoolean(); c.Started = DateTime.FromBinary(r.ReadInt64());
                c.SkipBefore = r.ReadInt64(); c.Next = r.ReadInt64();
                c.Turn = r.ReadString(); c.Model = r.ReadString(); c.Tier = r.ReadString(); c.Effort = r.ReadString();
                c.Reviewing = r.ReadBoolean(); c.HaveTotal = r.ReadBoolean();
                c.Input = r.ReadInt64(); c.Cached = r.ReadInt64(); c.CacheWrite = r.ReadInt64(); c.Output = r.ReadInt64();
                c.Repeated = r.ReadInt32();
                if (r.ReadBoolean()) c.LastSetting = ReadRow(r, c);
                if (r.ReadBoolean()) c.Pending = ReadRow(r, c);
                int count = r.ReadInt32();
                if (count < 0 || count > data.Length / 64) throw new InvalidDataException();
                for (int i = 0; i < count; i++)
                {
                    var row = ReadRow(r, c);
                    if (row.Response.Length != 0) c.ResponseIds.Add(row.Response);
                    c.Rows.Add(row);
                }
                if (r.ReadBoolean() && count > 0) c.Marked = c.Rows[count - 1];
                c.Length = f.Length; c.Modified = f.LastWriteTimeUtc;
                c.Saved = c.Loaded = true;
                return true;
            }
        }
        catch (CryptographicException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (InvalidDataException) { return false; }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static void SaveCache(Cursor c)
    {
        c.Saved = true;
        if (c.CachePath == null || c.BadLines > 0 || c.Length <= 0 || (!c.Compressed && c.Next != c.Length)) return;
        string temp = null;
        try
        {
            using (var buffer = new MemoryStream())
            using (var w = new BinaryWriter(buffer))
            {
                w.Write(CacheVersion); w.Write(c.Length); w.Write(c.Modified.Ticks); w.Write(c.Created.Ticks);
                w.Write(c.Id); w.Write(c.Account); w.Write(c.Parent);
                w.Write(c.HasMeta); w.Write(c.OtherProvider); w.Write(c.Started.ToBinary());
                w.Write(c.SkipBefore); w.Write(c.Next);
                w.Write(c.Turn); w.Write(c.Model); w.Write(c.Tier ?? ""); w.Write(c.Effort ?? "");
                w.Write(c.Reviewing); w.Write(c.HaveTotal);
                w.Write(c.Input); w.Write(c.Cached); w.Write(c.CacheWrite); w.Write(c.Output);
                w.Write(c.Repeated);
                w.Write(c.LastSetting != null); if (c.LastSetting != null) WriteRow(w, c.LastSetting);
                w.Write(c.Pending != null); if (c.Pending != null) WriteRow(w, c.Pending);
                w.Write(c.Rows.Count);
                foreach (var row in c.Rows)
                {
                    WriteRow(w, row);
                    if (buffer.Length > MaxCache) return;
                }
                w.Write(c.Marked != null); w.Flush();
                byte[] encrypted = ProtectedData.Protect(buffer.ToArray(), Entropy(c), DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(c.CachePath));
                temp = c.CachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, encrypted);
                if (File.Exists(c.CachePath)) File.Replace(temp, c.CachePath, null);
                else File.Move(temp, c.CachePath);
                temp = null;
            }
        }
        catch (CryptographicException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (NotSupportedException) { }
        finally
        {
            if (temp != null)
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static FileStream Open(FileInfo f)
    {
        return new FileStream(f.FullName, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 16384, FileOptions.SequentialScan);
    }

    private void ReadTitles()
    {
        FileInfo f = new FileInfo(Path.Combine(home, "session_index.jsonl"));
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (f.Exists && f.Length == indexLength && f.LastWriteTimeUtc == indexWrite)
            {
                return;
            }
            if (f.Exists && (f.Attributes & FileAttributes.ReparsePoint) == 0)
            using (var sr = new StreamReader(Open(f), Encoding.UTF8))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.Length < 2 || !line.EndsWith("}", StringComparison.Ordinal)) continue;
                    Map d = Decode(primaryBuffer.Json, line);
                    string id = Text(d, "id"), title = Text(d, "thread_name");
                    if (id.Length > 0 && title.Length > 0) titles[id] = title;
                }
            }
            Titles = titles;
            indexLength = f.Exists ? f.Length : -1;
            indexWrite = f.LastWriteTimeUtc;
        }
        catch (IOException) { Errors++; }
        catch (UnauthorizedAccessException) { Errors++; }
    }

    // Search for line endings before decoding. Large image/tool lines are skipped
    // without building their strings. Next never advances past an incomplete line.
    private void ReadNew(FileInfo f, Cursor c, BufferSet buffers)
    {
        byte[] chunk = buffers.Chunk, split = buffers.Split;
        using (Stream s = c.Compressed ? ZstdReader.Open(f.FullName) : Open(f))
        {
            long pos = c.Compressed ? 0 : s.Seek(c.Next, SeekOrigin.Begin);
            int pending = 0;
            bool oversized = false;
            MarkerId marker = null;
            while (c.Compressed || pos < f.Length)
            {
                int n = s.Read(chunk, 0, c.Compressed ? chunk.Length : (int)Math.Min(chunk.Length, f.Length - pos));
                if (n == 0 && c.Compressed)
                {
                    if (!oversized && pending != 0) Consume(c, split, 0, pending, buffers.Json);
                    else if (marker != null) CheckMarker(c, marker);
                    break;
                }
                if (n == 0) throw new EndOfStreamException();
                int start = 0;
                while (start < n)
                {
                    int end = Array.IndexOf(chunk, (byte)10, start, n - start);
                    int len = (end < 0 ? n : end) - start;
                    if (!oversized)
                    {
                        if (pending == 0 && end >= 0)
                            Consume(c, chunk, start, len, buffers.Json);
                        else if (pending + len <= split.Length)
                        {
                            Buffer.BlockCopy(chunk, start, split, pending, len);
                            pending += len;
                            if (end >= 0) Consume(c, split, 0, pending, buffers.Json);
                        }
                        else
                        {
                            oversized = true;
                            marker = BeginMarker(c, split, 0, pending);
                        }
                    }
                    if (marker != null) marker.Feed(chunk, start, len);
                    if (end < 0) break;
                    if (marker != null) { CheckMarker(c, marker); marker = null; }
                    pending = 0;
                    oversized = false;
                    start = end + 1;
                    c.Next = pos + start;
                }
                pos += n;
            }
        }
    }

    private static readonly byte[][] Fields = {
        Encoding.ASCII.GetBytes("\"session_meta\""),
        Encoding.ASCII.GetBytes("\"turn_context\""),
        Encoding.ASCII.GetBytes("\"token_count\""),
        Encoding.ASCII.GetBytes("\"thread_settings_applied\""),
        Encoding.ASCII.GetBytes("\"token_usage_record\""),
        Encoding.ASCII.GetBytes("\"compacted\"")
    };

    private static int Metadata(byte[] bytes, int start, int len)
    {
        int end = start + Math.Min(256, len);
        for (int i = start; i < end - 12; ++i)
        {
            if (bytes[i] != 34) continue;
            byte b = bytes[i + 1];
            if (b != 115 && b != 116 && b != 99) continue;
            int kind = b == 99 ? 5 : b == 115 ? 0 : bytes[i + 2] == 117 ? 1 :
                       bytes[i + 2] == 104 ? 3 : bytes[i + 7] == 117 ? 4 : 2;
            byte[] field = Fields[kind];
            if (i + field.Length > end) continue;
            int j = 2;
            while (j < field.Length && field[j] == bytes[i + j]) j++;
            if (j == field.Length) return kind;
        }
        return -1;
    }

    // The response id can follow many megabytes of replacement_history and span chunks.
    // Match just the field and the expected id, without buffering any conversation text.
    private sealed class MarkerId
    {
        private static readonly byte[] Key = Encoding.ASCII.GetBytes("\"compaction_response_id\"");
        private readonly byte[] expected;
        private int pos, value;
        public bool Matches = true; // Legacy markers sometimes omit the field or supply null.
        public MarkerId(string response) { expected = Encoding.UTF8.GetBytes(response); }
        public void Feed(byte[] bytes, int start, int length)
        {
            int end = start + length;
            for (int j = start; j < end; j++)
            {
                byte b = bytes[j];
                if (pos < Key.Length)
                {
                    if (pos == 0 && b != 34)
                    {
                        j = Array.IndexOf(bytes, (byte)34, j, end-j);
                        if (j < 0) break;
                        b = bytes[j];
                    }
                    pos = b == Key[pos] ? pos+1 : b == 34 ? 1 : 0;
                }
                else if (pos <= Key.Length + 1)
                {
                    if (b <= 32) continue;
                    if (pos == Key.Length && b == 58) pos++;
                    else if (pos == Key.Length+1 && b == 34) { pos++; value=0; Matches=false; }
                    else pos=0;
                }
                else if (b == 34) { Matches = value == expected.Length; pos=0; }
                else if (value < expected.Length && b == expected[value]) value++;
                else value=expected.Length+1;
            }
        }
    }

    private static MarkerId BeginMarker(Cursor c, byte[] bytes, int start, int len)
    {
        if (c.Pending == null || Metadata(bytes, start, len) != 5) return null;
        string header = Encoding.UTF8.GetString(bytes, start, Math.Min(256, len));
        int type = header.IndexOf("\"type\"", StringComparison.Ordinal);
        int payload = header.IndexOf("\"payload\"", StringComparison.Ordinal);
        if (type < 0 || (payload >= 0 && payload < type)) return null;
        int colon = header.IndexOf(':', type + 6);
        if (colon < 0 || !header.Substring(colon + 1).TrimStart().StartsWith("\"compacted\"", StringComparison.Ordinal)) return null;
        var marker = new MarkerId(c.Pending.Response);
        marker.Feed(bytes,start,len);
        return marker;
    }

    private static void CheckMarker(Cursor c, MarkerId marker)
    {
        if (marker == null) return;
        var candidate = c.Pending;
        c.Pending = null;
        if (!marker.Matches) return;
        if (!c.ResponseIds.Add(candidate.Response)) { c.Repeated++; return; }
        c.Marked = candidate;
        c.Rows.Add(candidate);
    }

    // Only a response explicitly followed by a compaction marker is an extra candidate.
    // Raw response records otherwise mirror token_count and must never be added wholesale.
    private static void Response(Cursor c, Map row, Map p)
    {
        c.Pending = null;
        c.Marked = null;
        long ordinal = Number(row, "ordinal", -1);
        DateTime at = ParseTime(Text(row, "timestamp"));
        string id = Text(p, "response_id"), model = Text(p, "model");
        Map u = Sub(p, "usage");
        if (u == null || id.Length == 0 || model == "codex-auto-review" ||
            (ordinal >= 0 && ordinal < c.SkipBefore) || at < c.Started || at == DateTime.MinValue) return;
        long input = Math.Max(0, Number(u, "input_tokens")), output = Math.Max(0, Number(u, "output_tokens"));
        if (input == 0 && output == 0) return;
        long cached = Math.Min(input, Math.Max(0, Number(u, "cached_input_tokens")));
        string turn = Text(p, "root_turn_id");
        if (turn.Length == 0) turn = Text(p, "turn_id");
        c.Pending = new UsageRow {
            Time=at, FileId=c.Id, ParentId=c.Parent, Account=c.Account,
            Model=model.Length == 0 ? c.Model : model, Turn=turn.Length == 0 ? c.Turn : turn,
            Tier=c.Tier, Effort=c.Effort, Input=input, Output=output, Cached=cached,
            CacheWrite=Math.Min(input-cached, Math.Max(0, Number(u, "cache_write_input_tokens"))),
            Compaction=true, Response=id, EventId="r:" + id
        };
    }

    // Snapshot the latest configuration independently of previously emitted token samples.
    private static void ReadSettings(Cursor c, Map row, Map settings, bool context)
    {
        if (settings == null) return;
        long ordinal = Number(row, "ordinal", -1);
        if (ordinal >= 0 && ordinal < c.SkipBefore) return;
        DateTime at = ParseTime(Text(row, "timestamp"));
        if (at < c.Started || (c.LastSetting != null && at < c.LastSetting.Time)) return;
        Map nested = Sub(Sub(settings, "collaboration_mode"), "settings");
        string model = Text(settings, "model");
        if (model.Length == 0) model = Text(nested, "model");
        if (context) c.Reviewing = model == "codex-auto-review";
        if (model == "codex-auto-review") return;
        if (model.Length != 0 && model != c.Model) { c.Model = model; c.Effort = null; }
        if (settings.ContainsKey("service_tier")) c.Tier = settings["service_tier"] as string;
        if (settings.ContainsKey("effort")) c.Effort = Text(settings, "effort");
        else if (settings.ContainsKey("reasoning_effort")) c.Effort = Text(settings, "reasoning_effort");
        else if (nested != null && nested.ContainsKey("reasoning_effort")) c.Effort = Text(nested, "reasoning_effort");
        c.LastSetting = new UsageRow { FileId=c.Id, Account=c.Account, ParentId=c.Parent,
                                     Model=c.Model, Effort=c.Effort, Tier=c.Tier, Time=at };
    }

    private void Consume(Cursor c, byte[] bytes, int start, int len, JavaScriptSerializer parser)
    {
        int kind = Metadata(bytes, start, len);
        if (kind < 0) return;
        if (kind == 5) { CheckMarker(c, BeginMarker(c, bytes, start, len)); return; }
        if (len >= 3 && bytes[start] == 239 && bytes[start + 1] == 187 && bytes[start + 2] == 191)
        {
            start += 3;
            len -= 3;
        }
        Map row = Decode(parser, Encoding.UTF8.GetString(bytes, start, len));
        if (row == null) { c.BadLines++; return; }
        Map p = Sub(row, "payload");
        if (p == null) return;
        string type = Text(row, "type");
        if (type == "session_meta")
        {
            // A fork can contain its ancestors' metadata after its own.
            if (c.HasMeta) return;
            c.HasMeta = true;
            string id = Text(p, "id");
            if (id.Length == 0) id = Text(p, "session_id");
            if (id.Length != 0) c.Id = id;
            c.Parent = Text(p, "parent_thread_id");
            if (c.Parent.Length == 0)
                c.Parent = Text(Sub(Sub(Sub(p, "source"), "subagent"), "thread_spawn"), "parent_thread_id");
            c.Account = Text(p, "creator_account_id");
            string provider = Text(p, "model_provider");
            c.OtherProvider = provider.Length > 0 && provider != "openai";
            c.Started = ParseTime(Text(p, "timestamp"));
            c.SkipBefore = Number(p, "subagent_history_start_ordinal", -1);
            return;
        }
        if (c.OtherProvider) return;
        if (type == "token_usage_record") { Response(c, row, p); return; }
        if (type == "turn_context")
        {
            ReadSettings(c, row, p, true);
            c.Turn = Text(p, "root_turn_id");
            if (c.Turn.Length == 0) c.Turn = Text(p, "turn_id");
            return;
        }
        if (type != "event_msg") return;
        if (Text(p, "type") == "thread_settings_applied")
        {
            ReadSettings(c, row, Sub(p, "thread_settings"), false);
            return;
        }
        if (Text(p, "type") != "token_count") return;
        long ordinal = Number(row, "ordinal", -1);
        if (ordinal >= 0 && ordinal < c.SkipBefore) return;
        DateTime time = ParseTime(Text(row, "timestamp"));
        if (time == DateTime.MinValue) { c.BadLines++; return; }
        if (time < c.Started) return;
        Map limits = Sub(p, "rate_limits");
        string bucket = Text(limits, "limit_id");
        var sample = new UsageRow {
            FileId = c.Id, Time = time, ParentId = c.Parent, Account = c.Account,
            Turn = c.Turn, Model = c.Model, Plan = Text(limits, "plan_type"), Tier = c.Tier, Effort = c.Effort
        };
        Map info = Sub(p, "info"), total = Sub(info, "total_token_usage"), last = Sub(info, "last_token_usage");
        // On the first event of a fork, totals may include its parent's work.
        long input = Number(last, "input_tokens"), cached = Number(last, "cached_input_tokens");
        long written = Number(last, "cache_write_input_tokens");
        long output = Number(last, "output_tokens");
        if (total != null && total.ContainsKey("input_tokens") && total.ContainsKey("output_tokens"))
        {
            long ti = Number(total, "input_tokens"), tc = Number(total, "cached_input_tokens");
            long tw = Number(total, "cache_write_input_tokens");
            long to = Number(total, "output_tokens");
            if (c.HaveTotal && ti >= c.Input && tc >= c.Cached && to >= c.Output)
            {
                input = ti - c.Input;
                cached = tc - c.Cached;
                if (total.ContainsKey("cache_write_input_tokens") && tw >= c.CacheWrite) written = tw - c.CacheWrite;
                output = to - c.Output;
            }
            c.Input = ti;
            c.Cached = tc;
            c.CacheWrite = tw;
            c.Output = to;
            c.HaveTotal = true;
        }
        var raw = c.Pending ?? c.Marked;
        c.Pending = null;
        c.Marked = null;
        if (bucket.Length > 0 && bucket != "codex") return;
        if (!c.Reviewing)
        {
            sample.Input = Math.Max(0, input);
            sample.Cached = Math.Min(sample.Input, Math.Max(0, cached));
            sample.CacheWrite = Math.Min(sample.Input-sample.Cached, Math.Max(0, written));
            sample.Output = Math.Max(0, output);
        }
        ReadLimit(sample, Sub(limits, "primary"));
        ReadLimit(sample, Sub(limits, "secondary"));
        string response = Text(p, "response_id");
        if (response.Length == 0) response = Text(info, "response_id");
        if (raw != null && (sample.Input > 0 || sample.Output > 0) &&
            (response == raw.Response || (response.Length == 0 && raw.Input == sample.Input && raw.Output == sample.Output)))
        {
            response = raw.Response;
            // Some versions also report the same response in their cumulative counters.
            if (c.Rows.Count != 0 && c.Rows[c.Rows.Count - 1] == raw)
            {
                c.Rows.RemoveAt(c.Rows.Count - 1);
                c.ResponseIds.Remove(response);
            }
        }
        if (response.Length != 0 && (sample.Input > 0 || sample.Output > 0))
        {
            if (!c.ResponseIds.Add(response)) { c.Repeated++; return; }
            sample.EventId = "r:" + response;
            sample.Response = response;
        }
        else
        {
            sample.EventId = String.Format(CultureInfo.InvariantCulture, "e:{0}:{1}:{2}:{3}:{4}:{5}:{6}:{7}",
                time.Ticks, ordinal, c.Input, c.Output, input, output, sample.Used, sample.ShortUsed);
        }
        if (sample.Used >= 0 || sample.ShortUsed >= 0 || sample.Input > 0 || sample.Output > 0) c.Rows.Add(sample);
    }

    private static void ReadLimit(UsageRow sample, Map limit)
    {
        long minutes = Number(limit, "window_minutes");
        if (minutes != 10080 && minutes != 300) return;
        double used;
        if (!Double.TryParse(Text(limit, "used_percent"), NumberStyles.Float, CultureInfo.InvariantCulture,
            out used) || !(used >= 0 && used <= 100)) return;
        long reset = Number(limit, "resets_at");
        if (minutes == 300) { sample.ShortUsed = used; sample.ShortReset = reset; }
        else { sample.Used = used; sample.Reset = reset; }
    }

    private static Map Decode(JavaScriptSerializer json, string line)
    {
        try { return json.DeserializeObject(line) as Map; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (FormatException) { return null; }
        catch (OverflowException) { return null; }
    }

    private static DateTime ParseTime(string value)
    {
        DateTime dt;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)
            ? dt.ToLocalTime() : DateTime.MinValue;
    }

    private static Map Sub(Map d, string field)
    {
        object v;
        return d != null && d.TryGetValue(field, out v) ? v as Map : null;
    }

    private static string Text(Map d, string field)
    {
        object v;
        return d != null && d.TryGetValue(field, out v) && v != null
            ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
    }

    private static long Number(Map d, string field, long fallback = 0)
    {
        long v;
        return Int64.TryParse(Text(d, field), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
    }
}
