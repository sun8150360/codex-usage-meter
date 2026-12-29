using System;
using System.Text;
using System.IO;
using System.Linq;
class IncrementTest {
    static string stamp = DateTime.UtcNow.ToString("o");
    static int n=0;
    static string Row(string type,string p) { return "{\"timestamp\":\""+stamp+"\",\"type\":\""+type+"\",\"ordinal\":"+(n++)+",\"payload\":{"+p+"}}\n"; }
    static string Count(long t,long last,int remain,string bucket="codex"){
        return Row("event_msg", "\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"input_tokens\":"+t+",\"cached_input_tokens\":"+(t/2)+",\"output_tokens\":"+t+"},\"last_token_usage\":{\"input_tokens\":"+last+",\"cached_input_tokens\":"+(last/2)+",\"output_tokens\":"+last+"}},\"rate_limits\":{\"limit_id\":\""+bucket+"\",\"secondary\":{\"window_minutes\":10080,\"used_percent\":"+remain+",\"resets_at\":"+DateTimeOffset.UtcNow.AddDays(4).ToUnixTimeSeconds()+"}}");}
    static void Confirm(bool cond, string why){if(!cond)throw new Exception("FAILED "+why);Console.WriteLine("OK "+why);}
    static void ZstdFixture(string path,string text){
        // A single-segment Zstandard frame containing one raw block.
        byte[] bytes=Encoding.UTF8.GetBytes(text);
        if(bytes.Length>131072)throw new ArgumentException();
        using(var w=new BinaryWriter(File.Create(path))){
            w.Write(0xFD2FB528u);w.Write((byte)0xA0);w.Write(bytes.Length);
            int header=(bytes.Length<<3)|1;
            w.Write((byte)header);w.Write((byte)(header>>8));w.Write((byte)(header>>16));
            w.Write(bytes);
        }
    }
    static string Raw(string id,int amount){
        return Row("token_usage_record","\"response_id\":\""+id+"\",\"root_turn_id\":\"r\",\"model\":\"gpt-6.3-astra\",\"usage\":{\"input_tokens\":"+amount+",\"output_tokens\":"+amount+"}");
    }
    static void ArchiveTests(){
        string root=Path.GetFullPath(Path.Combine("readtest_inputs","multi"));
        string dir=Path.Combine(root,"sessions"),archive=Path.Combine(root,"archived_sessions");
        Directory.CreateDirectory(dir);Directory.CreateDirectory(archive);
        string cache=Path.Combine(root,"cache");
        string log=Path.Combine(dir,"one.jsonl");
        string archived=Path.Combine(archive,"other-name.jsonl.zst");
        string history=Path.Combine(archive,"third.jsonl.zst");
        string meta=Row("session_meta","\"id\":\"sample\",\"creator_account_id\":\"fake-account-for-cache-review\"");
        string start=meta+Row("turn_context","\"turn_id\":\"r\",\"model\":\"gpt-6.3-astra\",\"service_tier\":\"default\"");
        string a=start+Raw("normal",10)+Count(10,10,4);
        string b=start+Raw("normal-2",3)+Count(13,3,5);
        File.WriteAllText(log,a);File.SetLastWriteTimeUtc(log,DateTime.UtcNow.AddMinutes(-5));
        ZstdFixture(archived,a);ZstdFixture(history,b.TrimEnd());
        var reader=new UsageReader(root,cache);
        var rows=reader.Scan();
        Confirm(reader.Errors==0&&reader.CompressedFiles==2&&reader.DuplicateCount==1,"dedupe plain + Zstandard archive across renamed paths");
        Confirm(rows.Count==2&&rows.Sum(x=>x.Input)==13,"same session continuation shard preserved");
        Confirm(rows.All(x=>x.Used>=4&&x.Reset>0),"weekly windows retained after merging");
        reader=new UsageReader(root,cache);rows=reader.Scan();
        Confirm(reader.CacheHits==3&&rows.Sum(x=>x.Input)==13,"encrypted cache reload");
        Confirm(Directory.GetFiles(cache,"*.bin").All(f=>!Encoding.UTF8.GetString(File.ReadAllBytes(f)).Contains("fake-account-for-cache-review")),"no plaintext account in cache");
        File.AppendAllText(log,Raw("appended",5)+Count(15,5,5));
        rows=reader.Scan();
        Confirm(rows.Sum(x=>x.Input)==18&&reader.CacheHits==2,"append after cache retains prior counters");
        foreach(var f in Directory.GetFiles(cache,"*.bin")) File.WriteAllBytes(f,new byte[]{1,2,3});
        reader=new UsageReader(root,cache);rows=reader.Scan();
        Confirm(reader.Errors==0&&reader.CacheHits==0&&rows.Sum(x=>x.Input)==18,"bad cache falls back to source");
    }
    static void Main(){
        var home="readtest_inputs"; Directory.CreateDirectory(home+"\\sessions");
        var p=home+"\\sessions\\rollout-x.jsonl";
        string meta=Row("session_meta","\"id\":\"child\",\"parent_thread_id\":\"root\",\"creator_account_id\":\"acct\",\"subagent_history_start_ordinal\":3");
        string m=meta+Row("session_meta","\"id\":\"parent\"")+Count(21,21,8);
        m+=Row("event_msg","\"type\":\"thread_settings_applied\",\"thread_settings\":{\"service_tier\":\"priority\"}");
        m+=Row("turn_context","\"model\":\"gpt-6.3-astra\",\"effort\":\"high\",\"turn_id\":\"a\",\"root_turn_id\":\"b\"");
        m+=Row("response_item","\"data\":\""+new String('a',3145728)+"\"");
        m+=Count(28,7,9)+Count(28,7,9);
        string half=Count(33,5,10);
        File.WriteAllText(p,m+half.Substring(0,200));
        File.WriteAllText(home+"\\session_index.jsonl","{\"id\":\"child\",\"thread_name\":\"cw\"}\n");
        var r=new UsageReader(home,null);
        var v=r.Scan();
        Confirm(r.Errors==0&&r.Titles["child"]=="cw", "titles");
        Confirm(v.Count==2&&v[0].Input==7&&v[0].Output==7&&v[1].Input==0&&v[1].Output==0,"dedupe, fork, large irrelevant lines");
        Confirm(v.All(x=>x.FileId=="child"&&x.ParentId=="root"&&x.Account=="acct"&&x.Turn=="b"&&x.Tier=="priority"&&x.Used==9),"metadata, tier, secondary window");
        Confirm(r.Scan().Count==2,"no double count on refresh");
        File.AppendAllText(p,half.Substring(200));
        v=r.Scan();Confirm(v.Count==3&&v.Last().Input==5&&v.Last().Used==10,"resume partial line");
        File.AppendAllText(p,Count(40,7,50,"other")+Count(46,6,11));
        v=r.Scan();Confirm(v.Count==4&&v.Last().Input==6&&v.Last().Used==11,"skip separate bucket");
        File.AppendAllText(p,Row("turn_context","\"model\":\"codex-auto-review\"")+Count(50,4,12));
        v=r.Scan();Confirm(v.Count==5&&v.Last().Input==0&&v.Last().Output==0&&v.Last().Used==12,"auto-review");
        File.AppendAllText(p,Row("event_msg","\"type\":\"thread_settings_applied\",\"thread_settings\":{\"model\":\"codex-auto-review\",\"reasoning_effort\":\"low\"}"));
        v=r.Scan();Confirm(r.LatestSettings.Single().Model=="gpt-6.3-astra"&&r.LatestSettings.Single().Effort=="high","auto review leaves main settings intact");
        File.AppendAllText(p,Row("event_msg","\"type\":\"thread_settings_applied\",\"thread_settings\":{\"model\":\"gpt-6.2-sol\",\"reasoning_effort\":\"ultra\"}"));
        v=r.Scan();Confirm(v[0].Effort=="high"&&r.LatestSettings.Single().Effort=="ultra"&&r.LatestSettings.Single().Model=="gpt-6.2-sol","current configuration separate from previous samples");
        File.AppendAllText(p,Row("event_msg","\"type\":\"thread_settings_applied\",\"thread_settings\":{\"service_tier\":\"default\"}"));
        v=r.Scan();Confirm(v.Count==5&&r.LatestSettings.Single().Tier=="default"&&v[0].Tier=="priority","settings only event preserves earlier speeds");
        Confirm(r.LatestSettings.Single().Effort=="ultra","partial speed change retains reasoning effort");
        File.WriteAllText(p,meta+Count(4,4,1));
        v=r.Scan();Confirm(r.LatestSettings.Count==0,"dropped settings from replaced log");
        Confirm(v.Count==1&&v.Last().Input==4&&v.Last().Used==1,"log replacement");
        File.AppendAllText(p,Count(10,6,2).Replace("\"cached_input_tokens\":5","\"cached_input_tokens\":5,\"cache_write_input_tokens\":2"));
        Confirm(r.Scan().Last().CacheWrite==2,"read cache write tokens separately");
        File.AppendAllText(p,Raw("extra",11));
        Confirm(!r.Scan().Any(x=>x.Compaction),"raw responses alone never inflate usage");
        string marker=Row("compacted","\"message\":\""+new String('c',1200000)+"\",\"compaction_response_id\":\"extra\"");
        File.AppendAllText(p,marker+Count(10,6,2));
        v=r.Scan();
        Confirm(v.Where(x=>x.Compaction).Single().Input==11&&v.Where(x=>!x.Compaction).Sum(x=>x.Input)==10,"large compaction marker and unchanged snapshot");
        File.AppendAllText(p,Raw("unrelated",111)+marker);
        Confirm(r.Scan().Count(x=>x.Compaction)==1,"mismatched id after megabyte payload is excluded");
        File.AppendAllText(p,Raw("unrelated",222)+Row("compacted","\"compaction_response_id\": \"another\""));
        Confirm(r.Scan().Count(x=>x.Compaction)==1,"small marker response id must match");
        File.AppendAllText(p,Raw("extra",11)+Row("compacted","\"message\":\"\""));
        Confirm(r.Scan().Count(x=>x.Compaction)==1&&r.DuplicateCount==1,"duplicate compaction response id");
        File.AppendAllText(p,Raw("included",7)+Row("compacted","\"message\":\"\"")+Count(17,7,3));
        v=r.Scan();
        Confirm(v.Count(x=>x.Compaction)==1&&v.Where(x=>!x.Compaction).Sum(x=>x.Input)==17,"counted compression excluded from extras");
        int before=v.Count;
        File.AppendAllText(p,Row("event_msg","\"type\":\"token_count\",\"rate_limits\":{\"secondary\":{\"window_minutes\":60,\"used_percent\":32.5,\"resets_at\":1700000000}}"));
        Confirm(r.Scan().Count==before,"unrelated quota-only snapshots ignored");
        File.AppendAllText(p,Row("event_msg","\"type\":\"token_count\",\"info\":{\"last_token_usage\":{\"input_tokens\":21,\"output_tokens\":9}}"));
        v=r.Scan();Confirm(v.Count==before+1&&v.Last().Used<0&&v.Last().Input+v.Last().Output==30,"local tokens without quota snapshot");
        File.AppendAllText(p,Row("event_msg","\"type\":\"token_count\",\"rate_limits\":{\"primary\":{\"window_minutes\":10080,\"used_percent\":32.5,\"resets_at\":1700000000}}"));
        v=r.Scan();Confirm(v.Last().Used==32.5&&v.Last().Reset==1700000000,"weekly primary snapshot");
        ArchiveTests();
    }
}
