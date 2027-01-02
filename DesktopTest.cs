using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

// Exercise thresholds, local settings, geometry and icon creation without
// registering a shell icon, displaying a window or posting any notification.
internal static class DesktopTest
{
    static int count;
    static void Check(bool ok, string label)
    {
        if(!ok){Console.WriteLine("FAILED "+label);Environment.Exit(1);}
        Console.WriteLine("PASS "+label);
        count++;
    }
    static void CheckPlanChanges(DateTime now)
    {
        var cfg=new Desktop.Settings();
        var rows=new List<UsageRow>();
        var titles=new Dictionary<string,string>();
        int messages=0;
        bool stable=true;
        long reset=Meter.Unix(now.AddDays(3));
        for(int i=0;i<32;i++){
            rows.Add(new UsageRow{Time=now.AddSeconds(i),Account="synthetic",FileId="sample",
                Plan=i%2==0?"prolite":"",Input=100,Used=i==0?80:82,Reset=reset+(i%2)*21});
            var data=Meter.Build(rows,titles,now.AddSeconds(i),0);
            if(cfg.Message(data,data.Outlook)!="")messages++;
            stable&=data.Plan=="prolite"&&data.WeeklyTokens==(i+1)*100&&data.Snapshot==rows[i].Time;
        }
        Check(messages==1,"20 to 18 percent, alternating plan metadata triggers once, got "+messages);
        Check(stable,"missing plan preserves this account's current snapshot and all tokens");
        var m=Meter.Build(rows,titles,now.AddSeconds(31),0);
        m.Plan="changed";
        Check(cfg.Message(m,m.Outlook)=="","plan label alone cannot rearm alerts");
        m.Used=90;
        Check(cfg.Message(m,m.Outlook).Contains("10%"),"next threshold still fires");
        m.Account="another";
        Check(cfg.Message(m,m.Outlook).Contains("10%"),"new account gets independent alerts");
        m.Account="synthetic";
        Check(cfg.Message(m,m.Outlook)=="","switching back cannot replay the same warning");
        var current=m.Reset;
        m.Snapshot=now.AddDays(1);m.Reset=now.AddDays(8);m.Used=81;
        Check(cfg.Message(m,m.Outlook).Contains("19%"),"newly observed reset permits fresh warnings");
        m.Reset=current;m.Used=96;
        Check(cfg.Message(m,m.Outlook)=="","late previous-cycle snapshot is ignored");
        m.Reset=now.AddDays(8);m.Used=82;
        Check(cfg.Message(m,m.Outlook)=="","late snapshot cannot rearm the current 20 percent alert");
        m.Reset=current;m.Snapshot=now;
        foreach(string plan in new[]{"prolite",""}){
            var old=new Desktop.Settings();
            using(var sha=SHA256.Create())
                old.Scope=Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes("synthetic\n"+plan)));
            old.Weekly.Reset=reset;old.Weekly.Stage=1;
            m.Plan="prolite";m.Used=82;
            Check(old.Message(m,m.Outlook)=="","upgrade keeps a previous warning, including a blank plan");
            m.Used=95;
            Check(old.Message(m,m.Outlook).Contains("5%"),"lower warning remains armed after upgrade");
        }
    }
    static void CheckDelayedSnapshots(DateTime now)
    {
        var s=new Desktop.Settings();
        var data=new List<UsageRow>();
        var names=new Dictionary<string,string>();
        long reset=Meter.Unix(now.AddDays(5));
        int alerts=0;
        bool stable=true;
        for(int i=0;i<18;i++){
            data.Add(new UsageRow{Account="demo",Plan=i%2==0?"test":"",FileId="one",
                Time=now.AddSeconds(i),Used=i%2==0?90:86,Input=20,Reset=reset+(i%2)*149});
            var m=Meter.Build(data,names,now.AddSeconds(i),0);
            if(s.Message(m,m.Outlook)!="")alerts++;
            stable&=m.Plan=="test"&&m.WeeklyTokens==20*(i+1)&&Meter.Unix(m.Reset)==reset&&m.Used==90;
        }
        Check(alerts==1,"out-of-order reset estimates cannot retrigger notifications, got "+alerts);
        Check(stable,"delayed snapshots count tokens but keep the verified weekly clock and reading");
        var old=new Desktop.Threshold{Reset=reset+149,Stage=1};
        Check(!old.Cross(9,Meter.Local(reset),now)&&old.Cross(5,Meter.Local(reset),now.AddMinutes(1)),
            "late saved clock from an older build is repaired without a duplicate notification");
        var latest=Meter.Build(data,names,now.AddMinutes(1),0);
        latest.Used=95;
        Check(s.Message(latest,latest.Outlook).Contains("5%"),"next lower alert still works after a delayed timestamp");
    }
    static void CheckSingleInstance(DateTime now)
    {
        string sid="test-"+Guid.NewGuid().ToString("N");
        string file=Path.Combine(Path.GetTempPath(),sid+".json");
        string[] names={@"Local\CodexUsageMeter-"+sid,@"Local\CodexUsageMeter-v12-"+sid,
                        @"Local\CodexUsageMeter-v13-"+sid};
        var m=new Meter{Account="test",Now=now,Snapshot=now,Reset=now.AddDays(3),Used=90};
        var f=new Forecast();
        var stale=Desktop.Settings.Read(file);
        var owner=Desktop.Settings.Read(file);
        Check(owner.Message(m,f)!="","owner crosses 10 percent");
        owner.Pinned=true;owner.Alerts=false;
        try{
            owner.Write(file);
            foreach(string name in names){
                bool first,entered=false;
                using(var old=new EventWaitHandle(false,EventResetMode.AutoReset,name,out first)){
                    Desktop.RunSingle(sid,delegate{entered=true;stale.Write(file);});
                    Check(first&&!entered&&old.WaitOne(0),"existing owner woken, no stale save "+name);
                }
            }
            int starts=0;
            Desktop.RunSingle(sid,wake=>{
                starts++;
                Desktop.RunSingle(sid,delegate{starts++;});
                Check(starts==1&&wake()&&!wake(),"second launch wakes once");
                foreach(string name in names){
                    var probe=new System.Diagnostics.ProcessStartInfo(
                        System.Reflection.Assembly.GetExecutingAssembly().Location,"--probe "+name);
                    probe.UseShellExecute=false;
                    using(var child=System.Diagnostics.Process.Start(probe))
                        Check(child.WaitForExit(10000)&&child.ExitCode==0&&wake()&&!wake(),
                            "owner handles cross-process wake "+name);
                }
            });
            Desktop.RunSingle(sid,delegate{starts++;});
            Check(starts==2,"exit releases every name for restart");
            var saved=Desktop.Settings.Read(file);
            Check(saved.Pinned&&!saved.Alerts,"second launch preserves preferences");
            saved.Alerts=true;
            Check(saved.AlertHistory.Count==1&&
                new List<Desktop.Threshold>(saved.AlertHistory.Values)[0].LastAlert==Meter.Unix(now)&&
                saved.Message(m,f)=="","restart retains alert clock and suppresses replay");
        }finally{if(File.Exists(file))File.Delete(file);}
    }
    static void Main(string[] args)
    {
        // Reproduce the released launcher's create-or-wake in a separate process.
        if(args.Length==2&&args[0]=="--probe"){
            bool first;
            using(var other=new EventWaitHandle(false,EventResetMode.AutoReset,args[1],out first)){
                if(first||!other.Set())Environment.ExitCode=1;
            }
            return;
        }
        var now=new DateTime(2026,6,18,15,0,0,DateTimeKind.Local);
        CheckPlanChanges(now);
        CheckDelayedSnapshots(now);
        CheckSingleInstance(now);
        var m=new Meter{Account="synthetic-user",Plan="test",Now=now,Reset=now.AddDays(3),Snapshot=now,Used=79};
        var f=new Forecast();
        var s=new Desktop.Settings();
        Check(s.Alerts && s.Message(m,f)=="","alerts default on without premature notification");
        m.Used=80;
        Check(s.Message(m,f).Contains("20%")&&s.Message(m,f)=="","weekly 20% alert once");
        m.Used=83;
        m.Reset=m.Reset.AddSeconds(1);
        Check(s.Message(m,f)=="","ignore timestamp jitter");
        m.Used=90;
        Check(s.Message(m,f).Contains("10%")&&s.Message(m,f)=="","weekly 10 percent once");
        m.Used=98;m.Errors=1;
        Check(s.Message(m,f)=="","read failure suppresses alerts");
        m.Errors=0;f.WeekStale=true;
        Check(s.Message(m,f)=="","stale weekly reading suppressed");
        f.WeekStale=false;s.Alerts=false;
        Check(s.Message(m,f)=="","disabled warnings silent");
        s.Alerts=true;
        Check(s.Message(m,f).Contains("2%")&&s.Message(m,f)=="","crossing several points emits one current reading");
        m.Used=95;
        Check(s.Message(m,f)=="","rebound suppressed");
        m.Used=100;
        Check(s.Message(m,f).Contains("0%")&&s.Message(m,f)=="","exhaustion once");
        m.Reset=m.Reset.AddDays(7);m.Used=81;
        Check(s.Message(m,f).Contains("19%"),"weekly reset re-arms warnings");
        m.Account="other-synthetic-user";
        Check(s.Message(m,f).Contains("19%"),"different account tracks separate thresholds");
        m.Errors=1;f.WeekStale=true;
        string hint=Desktop.Hint(m,f);
        Check(hint.Contains("19%")&&hint.Contains("重置")&&hint.Contains("旧")&&hint.Contains("异常")&&hint.Length<=63,
              "tooltip includes weekly quota, reset and freshness");
        m.Errors=0;f.WeekStale=false;

        var box=Desktop.Placement.From(new Rectangle(-3000,3400,700,600),96);
        var normal=new Rectangle(0,0,1920,1080);
        Check(box.Fit(normal,Size.Empty,144)==new Rectangle(0,180,1050,900),"rescale at 150% and return unplugged screen");
        var left=new Rectangle(-1280,0,1280,960);
        Check(box.Fit(left,Size.Empty,192)==left,"clamp oversize on negative monitor");
        box=Desktop.Placement.From(new Rectangle(10,20,100,110),96);
        Check(box.Fit(normal,new Size(500,600),96)==new Rectangle(10,20,500,600),"host minimum size");
        s.Pinned=true;s.Compact=true;s.Small=box;
        string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"desktop","synthetic-settings-"+Guid.NewGuid().ToString("N")+".json");
        try{
            s.Write(file);
            var saved=Desktop.Settings.Read(file);
            Check(saved.Pinned&&saved.Compact&&saved.Small.Height==110&&saved.Message(m,f)=="","restart preserves geometry and warning deduplication");
            m.Account="synthetic-user";m.Plan=null;
            Check(saved.Message(m,f)=="","restart with missing plan retains both accounts' thresholds");
            m.Account="other-synthetic-user";m.Plan="test";
            Check(!File.ReadAllText(file).Contains("synthetic-user"),"settings omit raw account IDs");
            saved.Alerts=false;saved.Write(file);
            Check(!Desktop.Settings.Read(file).Alerts,"alert switch persisted");
            File.WriteAllText(file,"<broken>");
            Check(Desktop.Settings.Read(file).Alerts,"corrupt preference fallback");
        }finally{if(File.Exists(file))File.Delete(file);}
        foreach(int n in new[]{-1,0,1,20,99,100})
            using(var icon=Desktop.MakeIcon(n,n==-1))
            using(var b=icon.ToBitmap())
                Check(icon.Width==64&&b.Width==64,"independently owned tray icon "+n);
        Console.WriteLine("TOTAL "+count);
    }
}
