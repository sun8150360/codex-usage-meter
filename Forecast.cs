using System;

// An observed early refill never changes the official weekly clock or the quota balance.
internal sealed class Forecast
{
    internal bool WeekStale;
    internal double ResetHours = Double.NaN;
    internal DateTime EarlyDate;
    internal bool Early {get{return EarlyDate!=DateTime.MinValue;}}
    internal string EarlyDay,EarlyRange;
    internal string ResetNote(Meter m)
    {
        if(Early)return EarlyDate.ToString("M/d")+(EarlyDay=="待确认"?" 额外刷新待确认":" 上午预计刷新");
        return m.Valid?m.Reset.ToString("M/d HH:mm")+" 常规重置":"等待记录";
    }
    void DetectMorning(Meter m)
    {
        if(m.Cycles.Count<4||m.Errors!=0)return;
        // Only use low first readings after a material drop, before the preceding
        // deadline, on three consecutive mornings of this account and plan.
        // First activity is an upper bound, never the actual time of a reset.
        DateTime latest=m.Cycles[0].First.Date;
        double lower=0,upper=12;
        for(int i=0;i<3;i++){
            var current=m.Cycles[i];var prior=m.Cycles[i+1];
            DateTime day=latest.AddDays(-i);
            if(current.First.Date!=day||current.First.Hour>=12||current.First.Hour<5||
                current.FirstUsed>3||prior.LastUsed-current.FirstUsed<5||
                prior.LastSnapshot==DateTime.MinValue||prior.LastSnapshot>=current.First||
                current.First-prior.LastSnapshot>TimeSpan.FromHours(18)||
                Meter.Local(prior.Stamp)<=current.First.AddHours(12)||
                Math.Abs((Meter.Local(current.Stamp)-current.First).TotalHours-168)>2)return;
            lower=Math.Max(lower,(prior.LastSnapshot-day).TotalHours);
            upper=Math.Min(upper,current.First.TimeOfDay.TotalHours);
        }
        DateTime next=latest.AddDays(1);
        DateTime noon=next.AddHours(12);
        if(lower>=upper||noon>=m.Reset||m.Snapshot>=noon||m.Now>=next.AddDays(1))return;
        EarlyDate=next;
        EarlyDay=m.Now>=noon?"待确认":m.Now.Date<next?"明天上午":"今天上午";
        // Without a recent pre-reset observation, do not guess an hour of day.
        EarlyRange="时刻待定";
        if(m.Now>=noon){EarlyRange="等新记录";return;}
        if(lower<5)return;
        var start=next.AddHours(2*Math.Floor(lower/2));
        if(m.Now>=start){EarlyRange="待确认";return;}
        int lo=(int)Math.Round((start.ToUniversalTime()-m.Now.ToUniversalTime()).TotalHours);
        int hi=(int)Math.Round((noon.ToUniversalTime()-m.Now.ToUniversalTime()).TotalHours);
        if(lo>0)EarlyRange="约 "+lo+"–"+hi+" 小时";
    }

    internal static Forecast Build(Meter m)
    {
        var f = new Forecast();
        if (m.Snapshot == DateTime.MinValue) return f;
        DateTime now = m.Now.ToUniversalTime();
        f.WeekStale = !m.Valid || now - m.Snapshot.ToUniversalTime() >= TimeSpan.FromHours(1);
        if (m.Valid)
        {
            double hours = (m.Reset.ToUniversalTime() - now).TotalHours;
            if (hours > 0) f.ResetHours = hours;
            f.DetectMorning(m);
        }
        return f;
    }
}
