using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;

internal sealed class Reading
{
    internal UsageRow Row;
    internal string Chat, Label, Turn;
    internal int TurnNumber;
    internal DateTime At { get {return Row.Time;} }
    internal long Tokens { get {return Row.Input + Row.Output;} }
    internal double Value;
}

internal sealed class Band
{
    internal DateTime At, Until;
    internal double Value;
    internal long Tokens,Cached;
    internal int Level;
}

internal sealed class History
{
    internal readonly List<Band> Complete = new List<Band>();
    internal readonly List<Band> Drops = new List<Band>();
    internal DateTime Since;
    internal double Current;
    long tokens,cached;
    internal int Level = -1;
    internal bool IsFirst = true;
    internal bool Mixed;
    public void Push(UsageRow row, double value, bool useSnapshot=true)
    {
        Current+=value;
        tokens+=row.Input+row.Output;
        cached+=row.Cached;
        if(value==0 && row.Input+row.Output>0) Mixed=true;
        if(!useSnapshot || row.Used<0 || row.Used>100 || row.Used%1!=0)return;
        int v=(int)row.Used;
        if(v<=Level)return;
        if(Level>=0 && v==Level+1)
        {
            var step=new Band{At=Since,Until=row.Time,Level=v,Value=Current,Tokens=tokens,Cached=cached};
            Drops.Add(step);
            if(!IsFirst && !Mixed && Current>0 && v<100)Complete.Add(step);
        }
        bool initialZero=Level<0 && v==0;
        IsFirst=Level<0;
        Level=v; Since=row.Time; Current=initialZero?value:0; Mixed=initialZero&&value==0&&row.Input+row.Output>0;tokens=0;cached=0;
    }
}

internal sealed class Cycle
{
    internal long Stamp,Tokens;
    internal DateTime First,Last;
    internal int FirstUsed;
    internal DateTime LastSnapshot;
    internal double LastUsed;
    internal History Track=new History();
    internal List<Band> Accepted=new List<Band>();
    internal double Scale;
    internal long Capacity;
    internal bool Reliable { get { return Accepted.Count>=3; } }
    internal void Add(UsageRow r,double w,bool useSnapshot=true)
    {
        Last=r.Time;
        Tokens+=r.Input+r.Output;
        Track.Push(r,w,useSnapshot);
    }
    internal void Finish(double previousScale)
    {
        var bands=Track.Complete;
        if(bands.Count==0)return;
        var sorted=bands.Select(t=>t.Value).OrderBy(t=>t).ToArray();
        int n=sorted.Length;
        double typical=n<3 && previousScale>0?previousScale:(sorted[(n-1)/2]+sorted[n/2])/2;
        Accepted=bands.Where(t=>t.Tokens>0 && t.Value>=typical*.5 && t.Value<=typical*1.8).ToList();
        if(Accepted.Count==0)return;
        Scale=Accepted.Average(t=>t.Value);
        Capacity=(long)Math.Round(100*Accepted.Average(t=>(double)t.Tokens));
    }
}
internal sealed class Daily
{
    internal long Tokens;
    internal int Count;
    internal double Weighted;
    internal bool Mixed;
    internal void Add(UsageRow r,double w)
    {
        if(r.Input+r.Output<=0)return;
        Tokens+=r.Input+r.Output;Weighted+=w;Count++;
        if(w<=0)Mixed=true;
    }
    internal double Average(double hours){return Count>0&&hours>=1.0/60?Tokens/hours:Double.NaN;}
    internal double Rate(double hours,double scale){
        return Count>0&&!Mixed&&hours>=1.0/60&&scale>0?Weighted/scale/hours:Double.NaN;
    }
}

internal sealed class Meter
{
    internal DateTime Now, Reset, Start, Snapshot;
    internal double Used=-1;
    internal string Remaining { get {return Valid ? (100-Used).ToString("0.##")+"%" : "—";} }
    internal bool Valid {get{return Used>=0 && Reset>Now;}}
    internal int Errors, Unknown;
    internal bool Calibrated {get{return Scale>0 && Valid;}}
    internal bool Prior;
    internal List<Cycle> Cycles=new List<Cycle>();
    internal Cycle Active,Reference;
    internal Daily Today=new Daily(),Yesterday=new Daily();
    internal double Hours {get{return Now.TimeOfDay.TotalHours;}}
    internal double HistoricalPart;
    internal string Basis {
        get{
            if(!Calibrated)return "暂无估算";
            if(Prior && Active.Accepted.Count==0)return "沿用历史用量";
            if(Prior)return "参考历史与本期";
            return Active.Reliable?"按本期用量":"初步估算";
        }
    }
    internal double Scale;
    internal List<Band> Sample=new List<Band>();
    internal History ThisWeek=new History();
    internal List<Reading> Events=new List<Reading>();
    internal List<Reading> All=new List<Reading>();
    internal List<Reading> Compactions=new List<Reading>();
    internal Forecast Outlook=new Forecast();
    internal int CompressedFiles=0,Duplicates=0,CacheHits=0;
    internal bool HasLocal {get{return All.Count>0||Compactions.Count>0;}}
    internal readonly Dictionary<string,UsageRow> Settings=new Dictionary<string,UsageRow>();
    internal long WeeklyTokens, FullTokens, SampleTokens;
    internal double CacheShare;
    internal string Account,Plan;
    internal bool Anchored {get{return Calibrated && ThisWeek.Level>=0 && Used%1==0 && !ThisWeek.Mixed;}}
    // Start with the last newly observed integer. Only real token events move the decimal.
    // Ignore transient increases in the reported balance within the same weekly window.
    internal double Estimate {
        get {
            if(!Valid)return Double.NaN;
            if(!Anchored)return 100-Used;
            return Math.Max(0,Math.Min(100,100-ThisWeek.Level-ThisWeek.Current/Scale));
        }
    }
    internal string Display {get{return !Valid?"—":Anchored?Estimate.ToString("F4")+"%":Remaining;}}
    internal static string Units(double tokens)
    {
        if(Double.IsNaN(tokens)||Double.IsInfinity(tokens)||tokens<0)return "—";
        if(tokens==0)return "0.00M";
        if(tokens>=1e9)return (tokens/1e9).ToString("F3")+"B";
        if(tokens<1000)return "<0.001M";
        return (tokens/1e6).ToString(tokens<1e6?"F3":"F2")+"M";
    }
    static readonly DateTime Epoch = new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
    internal static DateTime Local(long t) {return Epoch.AddSeconds(t).ToLocalTime();}
    internal static long Unix(DateTime t) {return (long)(t.ToUniversalTime()-Epoch).TotalSeconds;}

    // Standard token rates serve only as relative weights. Historical steps define the scale.
    internal static double Weight(UsageRow r)
    {
        string model=(r.Model??"").ToLowerInvariant(), tier=(r.Tier??"").ToLowerInvariant();
        double i,c,o;
        switch(model){
            case "gpt-6.3-astra": case "gpt-6.2-astra": i=200;c=10;o=1000;break;
            case "gpt-6-astra": i=250;c=25;o=1250;break;
            case "gpt-6.2-sol": case "gpt-6.1-sol": case "gpt-6.2-sol-work": i=50;c=2.5;o=250;break;
            case "gpt-6-sol": i=50;c=5;o=250;break;
            case "gpt-6-luna": i=2.5;c=.25;o=12.5;break;
            case "gpt-5.6-sol": i=125;c=12.5;o=750;break;
            case "gpt-5.6-luna": i=5;c=.5;o=30;break;
            default: return 0;
        }
        double speed=1;
        if(tier=="priority"||tier=="fast")speed=model=="gpt-6-luna"?2.5:2;
        else if(tier=="ultrafast"||tier=="ultra_fast")speed=model.StartsWith("gpt-6.2-")?6:8;
        else if(tier!="" && tier!="default" && tier!="standard" && tier!="auto")return 0;
        double cached=Math.Max(0,Math.Min(r.Input,r.Cached));
        return (Math.Max(0,r.Input-cached)*i+cached*c+Math.Max(0,r.Output)*o)*speed/1e6;
    }
    internal static string Mode(UsageRow r)
    {
        var s=(r.Tier??"").ToLowerInvariant();
        return s=="priority"||s=="fast"?"快速":s=="ultrafast"||s=="ultra_fast"?"极速":s=="default"||s=="standard"?"标准":"未标速度";
    }
    internal static string ModelName(UsageRow r)
    {
        string model=r==null?"":(r.Model??"").Trim();
        if(model.Length==0)return "模型未记录";
        if(!model.StartsWith("gpt-",StringComparison.OrdinalIgnoreCase))return model;
        string[] parts=model.Split('-');
        string name="GPT-"+parts[1];
        for(int i=2;i<parts.Length;i++){
            string s=parts[i];
            if(s.Length>0)name+=" "+Char.ToUpperInvariant(s[0])+s.Substring(1);
        }
        return name;
    }
    internal static string EffortName(UsageRow r)
    {
        string e=r==null?"":(r.Effort??"").Trim();
        switch(e.ToLowerInvariant()){
            case "":return "未记录";
            case "none":return "关闭";
            case "minimal":return "最低";
            case "low":return "低";
            case "medium":return "中";
            case "high":return "高";
            case "xhigh":return "极高";
            case "max":return "Max";
            case "ultra":return "Ultra";
            case "persistent":return "Persistent";
            default:return e;
        }
    }

    static bool HasWeek(UsageRow r)
    {
        return r.Used>=0 && r.Used<=100 && r.Reset>1500000000 && r.Reset<4102444800;
    }
    // A delayed, unlabeled snapshot can shift its deadline by the request latency.
    // Its inferred week cannot have started before the previous verified reading.
    static bool Delayed(UsageRow r,long previous,DateTime observed)
    {
        return String.IsNullOrWhiteSpace(r.Plan)&&HasWeek(r)&&r.Reset>previous+90&&
            Unix(r.Time)<previous&&r.Reset-604800<Unix(observed)-90;
    }
    // Replay all local periods. Early resets may be separated by hours, not days.
    // The raw counts stay in their own periods. Only the rate estimate carries forward.
    void Calibrate()
    {
        Cycle reliable=null,any=null;
        foreach(var c in Cycles){
            c.Finish(reliable==null?0:reliable.Scale);
            if(c==Active)break;
            if(c.Reliable)reliable=c;
            if(c.Capacity>0)any=c;
        }
        if(!String.IsNullOrEmpty(Account)&&!String.IsNullOrEmpty(Plan))
            Reference=reliable??any;
        int n=Active.Accepted.Count;
        if(Reference!=null){
            int target=Math.Min(7,Reference.Accepted.Count);
            HistoricalPart=Math.Max(0,1-n/(double)target);
        }
        Prior=HistoricalPart>0;
        if(n==0&&!Prior)return;
        // Replace one seventh of a strong prior with each new, independently observed drop.
        double currentPart=1-HistoricalPart;
        Scale=Active.Scale*currentPart;
        double projected=Active.Capacity*currentPart;
        if(Prior){
            Scale+=Reference.Scale*HistoricalPart;
            projected+=Reference.Capacity*HistoricalPart;
            Sample.AddRange(Reference.Accepted);
        }
        Sample.AddRange(Active.Accepted);
        FullTokens=(long)Math.Round(projected);
        SampleTokens=Sample.Sum(t=>t.Tokens);
        if(SampleTokens>0)CacheShare=Sample.Sum(t=>t.Cached)/(double)SampleTokens;
    }
    internal Meter Advance(DateTime now)
    {
        var copy=(Meter)MemberwiseClone();
        copy.Now=now;
        copy.Outlook=Forecast.Build(copy);
        return copy;
    }
    internal static Meter Build(List<UsageRow> source,Dictionary<string,string> names,DateTime now,int errors,
                                IEnumerable<UsageRow> settings=null)
    {
        Meter m=new Meter{Now=now,Errors=errors};
        var rows=source.Where(x=>x.Time<=now).OrderBy(x=>x.Time).ToList();
        // A new account can have local activity before its first weekly snapshot.
        // Do not borrow a snapshot, history, or calibration from the previous account.
        UsageRow newest=rows.LastOrDefault(x=>!x.Compaction)??rows.LastOrDefault();
        if(newest==null)return m;
        m.Account=newest.Account;
        var related=rows.Where(r=>String.Equals(m.Account,r.Account,StringComparison.Ordinal)).ToList();
        UsageRow last=related.LastOrDefault(HasWeek)??newest;
        m.Plan=String.IsNullOrEmpty(newest.Plan)?last.Plan:newest.Plan;
        // Some quota snapshots omit plan_type. Only borrow an explicit label
        // from this account and this weekly window, never from an older cycle.
        if(String.IsNullOrWhiteSpace(m.Plan)&&HasWeek(last)){
            var known=related.LastOrDefault(r=>HasWeek(r)&&!r.Compaction&&
                !String.IsNullOrWhiteSpace(r.Plan)&&(Math.Abs(r.Reset-last.Reset)<=90||Delayed(last,r.Reset,r.Time)));
            if(known!=null)m.Plan=known.Plan;
        }
        m.Start=now.AddDays(-7);
        if(settings!=null)foreach(var s in settings){
            if(s.Time>now||s.Account!=m.Account||String.IsNullOrEmpty(s.FileId)||!String.IsNullOrEmpty(s.ParentId))continue;
            UsageRow old;
            if(!m.Settings.TryGetValue(s.FileId,out old)||s.Time>=old.Time)m.Settings[s.FileId]=s;
        }
        var parents=new Dictionary<string,string>();
        foreach(var r in related)
            if(!String.IsNullOrEmpty(r.FileId)&&!String.IsNullOrEmpty(r.ParentId)&&r.ParentId!=r.FileId)parents[r.FileId]=r.ParentId;
        DateTime midnight=now.Date,dayBefore=midnight.AddDays(-1),yesterdayEnd=now.AddDays(-1);
        Cycle current=null;
        var numbers=new Dictionary<string,Dictionary<string,int>>();
        // Only the first observation of a newer reset switches buckets. Late replies
        // carrying the previous reset cannot switch the estimate back to that bucket.
        foreach(var r in related)
        {
            double w=Weight(r);
            bool unlabeled=String.IsNullOrWhiteSpace(r.Plan);
            bool delayed=current!=null&&Delayed(r,current.Stamp,current.LastSnapshot);
            bool inWindow=HasWeek(r)&&(Math.Abs(r.Reset-last.Reset)<=90||
                (current!=null&&Math.Abs(r.Reset-current.Stamp)<=90));
            bool same=!r.Compaction&&(r.Plan==m.Plan||
                (unlabeled&&(delayed||inWindow||(r.Reset==0&&current!=null))));
            bool belongs=false;
            if(same&&delayed)belongs=true;
            else if(same&&HasWeek(r)&&r.Time>=Local(r.Reset-604890)&&r.Time<Local(r.Reset))
            {
                if(current==null||r.Reset>current.Stamp+90)
                {
                    current=new Cycle{Stamp=r.Reset,First=r.Time,FirstUsed=(int)r.Used};
                    m.Cycles.Add(current);
                    m.Events.Clear();m.WeeklyTokens=0;m.Unknown=0;
                }
                if(Math.Abs(current.Stamp-r.Reset)<=90){
                    belongs=true;
                    current.LastSnapshot=r.Time;current.LastUsed=r.Used;
                    m.Snapshot=r.Time;m.Used=r.Used;
                    m.Reset=Local(r.Reset);m.Start=Local(r.Reset-604800);
                }
            }
            else if(same&&current!=null&&r.Reset==0&&r.Time<m.Reset)belongs=true;
            if(belongs)current.Add(r,w,!delayed);
            if(r.Input+r.Output<=0)continue;
            if(same&&(belongs||r.Reset==0)){
                if(r.Time>=midnight)m.Today.Add(r,w);
                else if(r.Time>=dayBefore&&r.Time<=yesterdayEnd)m.Yesterday.Add(r,w);
            }
            string chat=r.FileId??"",parent;
            for(int k=0;k<12&&parents.TryGetValue(chat,out parent);k++)chat=parent;
            string title;
            if(!names.TryGetValue(chat,out title)||String.IsNullOrWhiteSpace(title))
                title="会话 "+chat.Substring(Math.Max(0,chat.Length-5));
            title=title.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ').Trim();
            var item=new Reading{Row=r,Chat=chat,Label=title,Turn=chat+"|"+(r.Turn??""),Value=w};
            if(r.Compaction){m.Compactions.Add(item);continue;}
            if(!String.IsNullOrEmpty(r.Turn)){
                Dictionary<string,int> turns;
                if(!numbers.TryGetValue(chat,out turns))numbers[chat]=turns=new Dictionary<string,int>();
                if(!turns.ContainsKey(r.Turn))turns[r.Turn]=turns.Count+1;
                item.TurnNumber=turns[r.Turn];
            }
            m.All.Add(item);
            if(belongs){m.Events.Add(item);m.WeeklyTokens+=item.Tokens;if(w<=0)m.Unknown++;}
        }
        if(current==null)return m;
        m.Active=current;m.ThisWeek=current.Track;
        if(m.Events.Count>0&&m.Events[0].At<m.Start)m.Start=m.Events[0].At;
        m.Calibrate();
        m.Cycles.Reverse();
        m.Outlook=Forecast.Build(m);
        return m;
    }
}


// One interval per consecutive configuration in a turn, independently for each task.
internal sealed class ModeInterval
{
    internal Reading First,Last;
    internal string Speed,Model,Effort;
    internal bool Child {get{return First.Row.FileId!=First.Chat;}}
    internal bool Fast {get{return Speed=="快速"||Speed=="极速";}}
    internal string Rounds {
        get{
            int a=First.TurnNumber,b=Last.TurnNumber;
            if(a==0)return "—";
            return a==b?a.ToString():a+"–"+b;
        }
    }
    internal static List<ModeInterval> Compact(List<ModeInterval> history,bool children)
    {
        var result=new List<ModeInterval>();
        ModeInterval prev=null;
        foreach(var s in history.Where(s=>s.Child==children).Reverse()){
            if(prev!=null&&prev.Last.Row.FileId==s.First.Row.FileId&&prev.Last.TurnNumber>0
                &&s.First.TurnNumber==prev.Last.TurnNumber+1&&prev.First.At.Date==s.Last.At.Date
                &&prev.Speed==s.Speed&&prev.Model==s.Model&&prev.Effort==s.Effort){
                prev.Last=s.Last;
            }else{
                prev=(ModeInterval)s.MemberwiseClone();
                result.Add(prev);
            }
        }
        result.Reverse();
        return result;
    }
    internal static List<ModeInterval> Build(List<Reading> items)
    {
        var intervals=new List<ModeInterval>();
        var active=new Dictionary<string,ModeInterval>();
        foreach(var item in items){
            var r=item.Row;
            ModeInterval segment;
            string file=r.FileId??"";
            if(!active.TryGetValue(file,out segment)||segment.First.Turn!=item.Turn
                ||segment.First.Row.Tier!=r.Tier||segment.First.Row.Model!=r.Model
                ||segment.First.Row.Effort!=r.Effort||String.IsNullOrEmpty(r.Turn)){
                segment=new ModeInterval{First=item,Speed=Meter.Mode(r),Model=Meter.ModelName(r),Effort=Meter.EffortName(r)};
                active[file]=segment;
                intervals.Add(segment);
            }
            segment.Last=item;
        }
        intervals.Reverse();
        return intervals.OrderByDescending(i=>i.Last.At).ToList();
    }
}

internal sealed class Group
{
    internal string Id,Title;
    internal List<Reading> Items;
    internal DateTime First,Last;
    internal long Recent,Total;
    internal string Speed,Model,Effort;
    internal decimal? Yuan;
    internal CostBreakdown Cost;
    List<ModeInterval> history;
    internal List<ModeInterval> History {get{return history??(history=ModeInterval.Build(Items));}}
    Group(string id,List<Reading> data,Meter m,bool turns)
    {
        DateTime now=m.Now;
        Id=id;Items=data;Title=data[0].Label;First=data[0].At;Last=data[data.Count-1].At;
        // Child tasks count towards usage but cannot select the parent conversation's speed.
        string root=data[0].Chat;
        var latest=data.LastOrDefault(i=>i.Row.FileId==root);
        UsageRow speed=latest==null?null:latest.Row,setting;
        if(!turns&&m.Settings.TryGetValue(root,out setting)&&(speed==null||setting.Time>=speed.Time))
            speed=setting;
        Speed=speed==null?"未标速度":Meter.Mode(speed);
        Model=Meter.ModelName(speed);
        Effort=Meter.EffortName(speed);
        Total=data.Sum(i=>i.Tokens);
        Cost=CostBreakdown.Sum(data);
        Yuan=Cost.MissingCount>0?(decimal?)null:Cost.Yuan;
        DateTime cutoff=now.AddSeconds(-60);
        Recent=data.Where(i=>i.At>cutoff && i.At<=now).Sum(i=>i.Tokens);
    }
    internal void UpdateSpeed(DateTime now)
    {
        Recent=0;
        var start=now.AddSeconds(-60);
        for(int i=Items.Count-1;i>=0&&Items[i].At>start;i--)
            if(Items[i].At<=now)Recent+=Items[i].Tokens;
    }
    internal static List<Group> ByCost(Meter m,List<Reading> items)
    {
        return items.GroupBy(i=>i.Chat).Select(g=>new Group(g.Key,g.ToList(),m,false))
            .OrderByDescending(g=>g.Cost.PricedCount>0).ThenByDescending(g=>g.Cost.Yuan).ThenByDescending(g=>g.Last).ToList();
    }
    // The list always covers local history, independently of the chart range.
    internal static List<Group> Build(Meter m,bool turns,int sort)
    {
        var rows=m.All.GroupBy(i=>turns?i.Turn:i.Chat)
            .Select(g=>new Group(g.Key,g.ToList(),m,turns));
        if(sort==1)return rows.OrderByDescending(g=>g.Recent).ThenByDescending(g=>g.Last).ToList();
        if(sort==2)return rows.OrderByDescending(g=>g.Total).ThenByDescending(g=>g.Last).ToList();
        return rows.OrderByDescending(g=>g.Last).ToList();
    }
}

internal sealed class SpanData
{
    internal DateTime Start;
    internal double Seconds,Value;
    internal double TokensPerMinute {get{return Seconds>=60?Tokens*60d/Seconds:Double.NaN;}}
    internal double HourlyTokens {get{return TokensPerMinute*60;}}
    internal double HourlyShare=Double.NaN;
    internal long Tokens;
    internal bool AllTime;
    internal bool Mixed;
    internal List<Reading> Items;
    internal double HoursLeft=Double.NaN;
    internal bool ResetsFirst;
    internal SpanData(Meter m,int minutes, DateTime? mark)
    {
        AllTime=minutes<0&&!mark.HasValue;
        Start=AllTime?(m.All.Count>0?m.All[0].At:m.Start):mark??(minutes==0?m.Start:m.Now.AddMinutes(-minutes));
        if(minutes==0&&!mark.HasValue&&!m.Valid)Start=m.Now.AddDays(-7);
        if(!AllTime&&m.Valid&&Start<m.Start)Start=m.Start;
        Seconds=Math.Max(1,(m.Now-Start).TotalSeconds);
        Items=AllTime?m.All:(m.Valid?m.Events:m.All).Where(i=>i.At>=Start).ToList();
        Tokens=Items.Sum(i=>i.Tokens);
        Value=Items.Sum(i=>i.Value);Mixed=Items.Any(i=>i.Value<=0);
        // Forecast the selected range only. Local token totals still work without a fresh quota.
        if(AllTime || !m.Valid || m.Outlook.WeekStale || Double.IsNaN(m.Outlook.ResetHours) || m.Errors!=0)return;
        if(Seconds>=60 && m.Calibrated && !Mixed)
            HourlyShare=3600*Value/Seconds/m.Scale;
        if(m.Estimate<=0)HoursLeft=0;
        else if((m.Anchored||m.Used%1!=0)&&HourlyShare>0){
            HoursLeft=m.Estimate/HourlyShare;
            ResetsFirst=HoursLeft>=m.Outlook.ResetHours;
        }
    }
}

// The same wall-clock intervals retain the same values on consecutive updates.
// A single rolling reading at the right end uses the same duration as a complete interval.
internal sealed class TrendSeries
{
    internal sealed class Sample {internal DateTime End; internal long Tokens;}
    internal List<Sample> Values=new List<Sample>();
    internal DateTime End;
    internal int Step;
    internal double Ceiling;
    internal string Interval{
        get{ return Step%86400==0?(Step/86400)+" 天":Step%3600==0?(Step/3600)+" 小时":Step%60==0?(Step/60)+" 分钟":Step+" 秒"; }
    }
    internal string Stamp(DateTime at){
        return at.ToString(Step>=86400?"M/d":Step>=1800?"M/d HH:mm":Step>=60&&at.Second==0?"HH:mm":"HH:mm:ss");
    }
    internal TrendSeries(SpanData d,DateTime now,int period)
    {
        Step=period==5?10:period==30?60:period==60?120:0;
        if(Step==0){
            foreach(int t in new[]{1,2,5,10,15,30,60,120,300,600,900,1800,3600,7200,10800,14400,21600,43200,86400,172800,604800}){
                Step=t;if(t*40>=d.Seconds)break;
            }
        }
        int snap=Math.Min(10,Math.Max(1,Step/5));
        End=now.AddTicks(-(now.Ticks%(TimeSpan.TicksPerSecond*snap)));
        DateTime first=d.Start.AddSeconds(Step);
        DateTime at=End.AddTicks(-(End.Ticks%(TimeSpan.TicksPerSecond*Step)));
        var ticks=new List<DateTime>();
        for(;at>=first&&ticks.Count<80;at=at.AddSeconds(-Step))ticks.Add(at);
        ticks.Reverse();
        if(End>=first && (ticks.Count==0||ticks[ticks.Count-1]<End))ticks.Add(End);
        int left=0,right=0;
        long sum=0,largest=0;
        foreach(DateTime end in ticks){
            var start=end.AddSeconds(-Step);
            while(right<d.Items.Count&&d.Items[right].At<=end)sum+=d.Items[right++].Tokens;
            while(left<right&&d.Items[left].At<=start)sum-=d.Items[left++].Tokens;
            Values.Add(new Sample{End=end,Tokens=sum});
            largest=Math.Max(largest,sum);
        }
        double unit=Math.Pow(10,Math.Floor(Math.Log10(Math.Max(1000,largest))));
        Ceiling=unit*new[]{1,1.5,2,2.5,3,4,5,6,8,10}.First(v=>unit*v>=largest);
    }
}
