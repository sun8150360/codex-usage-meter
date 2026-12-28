using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    private DateTime cutoff;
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
        public readonly List<UsageRow> Rows = new List<UsageRow>();
    }

    public UsageReader(string codexHome)
    {
        home = codexHome;
        Titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public List<UsageRow> Scan()
    {
        Errors = 0;
        // Retain all locally recorded token totals for conversations spanning a reset.
        cutoff = DateTime.MinValue;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<UsageRow>();
        var pending = new List<FileInfo>();
        foreach (string name in new[] { "sessions", "archived_sessions" })
        {
            var folder = new DirectoryInfo(Path.Combine(home, name));
            if (!folder.Exists) continue;
            try
            {
                foreach (FileInfo f in folder.EnumerateFiles("*.jsonl", SearchOption.AllDirectories))
                {
                    if (f.LastWriteTime < cutoff || (f.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    found.Add(f.FullName);
                    Cursor c;
                    if (!files.TryGetValue(f.FullName, out c) || c.Created != f.CreationTimeUtc ||
                        f.Length < c.Length || (f.Length == c.Length && c.Modified != f.LastWriteTimeUtc))
                    {
                        c = new Cursor { Created = f.CreationTimeUtc, Id = Path.GetFileNameWithoutExtension(f.Name) };
                        if (c.Id.Length >= 36)
                        {
                            Guid id;
                            if (Guid.TryParse(c.Id.Substring(c.Id.Length - 36), out id)) c.Id = id.ToString();
                        }
                        files[f.FullName] = c;
                    }
                    if (f.Length != c.Length) pending.Add(f);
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
        foreach (Cursor c in files.Values)
        {
            if (c.LastSetting != null) LatestSettings.Add(c.LastSetting);
            Errors += c.BadLines;
            c.Rows.RemoveAll(IsExpired);
            result.AddRange(c.Rows);
        }
        ReadTitles();
        return result;
    }

    private bool Refresh(FileInfo f, BufferSet buffers)
    {
        Cursor c = files[f.FullName];
        try
        {
            ReadNew(f, c, buffers);
            c.Length = f.Length;
            c.Modified = f.LastWriteTimeUtc;
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private bool IsExpired(UsageRow row) { return row.Time < cutoff; }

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
                Titles = new Dictionary<string, string>(Titles, StringComparer.OrdinalIgnoreCase);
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
        using (FileStream s = Open(f))
        {
            long pos = s.Seek(c.Next, SeekOrigin.Begin);
            int pending = 0;
            bool oversized = false;
            while (pos < f.Length)
            {
                int n = s.Read(chunk, 0, (int)Math.Min(chunk.Length, f.Length - pos));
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
                        else oversized = true;
                    }
                    if (end < 0) break;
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
        Encoding.ASCII.GetBytes("\"thread_settings_applied\"")
    };

    private static bool IsMetadata(byte[] bytes, int start, int len)
    {
        int end = start + Math.Min(256, len);
        for (int i = start; i < end - 12; ++i)
        {
            if (bytes[i] != 34) continue;
            byte b = bytes[i + 1];
            if (b != 115 && b != 116) continue;
            byte[] field = Fields[b == 115 ? 0 : (bytes[i + 2] == 117 ? 1 : (bytes[i + 2] == 104 ? 3 : 2))];
            if (i + field.Length > end) continue;
            int j = 2;
            while (j < field.Length && field[j] == bytes[i + j]) j++;
            if (j == field.Length) return true;
        }
        return false;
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
        if (!IsMetadata(bytes, start, len)) return;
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
        if (time < cutoff || (bucket.Length > 0 && bucket != "codex")) return;
        if (!c.Reviewing)
        {
            sample.Input = Math.Max(0, input);
            sample.Cached = Math.Min(sample.Input, Math.Max(0, cached));
            sample.CacheWrite = Math.Min(sample.Input-sample.Cached, Math.Max(0, written));
            sample.Output = Math.Max(0, output);
        }
        Map weekly = Sub(limits, "primary");
        if (Number(weekly, "window_minutes") != 10080) weekly = Sub(limits, "secondary");
        if (Number(weekly, "window_minutes") == 10080)
        {
            double used;
            if (Double.TryParse(Text(weekly, "used_percent"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out used) && used >= 0 && used <= 100)
            {
                sample.Used = used;
                sample.Reset = Number(weekly, "resets_at");
            }
        }
        if (sample.Used >= 0 || sample.Input > 0 || sample.Output > 0) c.Rows.Add(sample);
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
