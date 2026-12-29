using System;
using System.Collections.Generic;

internal static class ForecastTest
{
    static readonly DateTime Now = new DateTime(2026, 6, 18, 9, 30, 0, DateTimeKind.Local);
    static int count;
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAILED " + label);
        Console.WriteLine("PASS " + label);
        count++;
    }
    static bool Near(double value, double expected) { return Math.Abs(value - expected) < 1e-7; }
    static Meter Week(int used = 76)
    {
        var m = new Meter {
            Now = Now, Reset = Now.AddDays(2).AddSeconds(30), Start = Now.AddDays(-5).AddSeconds(30),
            Snapshot = Now, Used = used, Account = "sample", Plan = "test", Scale = 2,
            ThisWeek = new History { Level = used }
        };
        m.Outlook = Forecast.Build(m);
        return m;
    }
    static void Add(Meter m, int minutes, double cost)
    {
        var row = new UsageRow { Time = Now.AddMinutes(minutes), Account = "sample", Plan = "test", Input = 100 };
        var item = new Reading { Row = row, Value = cost * m.Scale };
        m.Events.Add(item);
        m.All.Add(item);
    }
    static void CheckRanges()
    {
        var m = Week();
        Add(m, -40, 4);
        Add(m, -10, 2);
        Add(m, -2, 1);
        var five = new SpanData(m, 5, null);
        var thirty = new SpanData(m, 30, null);
        var hour = new SpanData(m, 60, null);
        var week = new SpanData(m, 0, null);
        Check(Near(five.HoursLeft, 2) && Near(thirty.HoursLeft, 4) && Near(hour.HoursLeft, 24d/7),
              "remaining hours follow the selected interval");
        Check(week.ResetsFirst && Near(week.HoursLeft, 24 * (Now-m.Start).TotalHours / 7),
              "weekly projection includes idle time and indicates earlier reset");
        Check(Near(new SpanData(m, 30, Now.AddMinutes(-3)).HoursLeft, 1.2), "manual measurement uses its own pace");
        Check(Double.IsNaN(new SpanData(m, 30, Now.AddSeconds(-45)).HoursLeft), "less than one minute");
        Check(Double.IsNaN(new SpanData(m, 30, Now.AddMinutes(-1)).HoursLeft), "zero consumption");
        var all = new SpanData(m, -1, null);
        Check(Double.IsNaN(all.HoursLeft) && Double.IsNaN(all.HourlyShare) && all.Tokens == 300, "all history is descriptive only");
        Check(Near(m.Outlook.ResetHours, 48 + 30d/3600), "precise reset countdown");
        var later = m.Advance(Now.AddSeconds(30));
        Check(Near(later.Outlook.ResetHours, 48) && !later.Outlook.WeekStale, "countdown advances without a new usage event");
        later = m.Advance(Now.AddHours(1));
        Check(later.Outlook.WeekStale && Double.IsNaN(new SpanData(later, 0, null).HoursLeft) &&
              Near(later.Outlook.ResetHours, 47 + 30d/3600), "stale readings retain known reset but do not forecast");
        later = m.Advance(m.Reset);
        Check(Double.IsNaN(later.Outlook.ResetHours) && Double.IsNaN(new SpanData(later, 0, null).HoursLeft),
              "expired weekly snapshot");
    }
    static void CheckEvidence()
    {
        var m = Week();
        Add(m, -1, 1);
        m.Errors = 1;
        Check(Double.IsNaN(new SpanData(m, 5, null).HoursLeft), "read failure suppresses forecasts");
        m.Errors = 0;
        m.Scale = 0;
        Check(Double.IsNaN(new SpanData(m, 5, null).HoursLeft), "unknown quota calibration");
        m = Week();
        Add(m, -1, 0);
        Check(Double.IsNaN(new SpanData(m, 5, null).HoursLeft), "unknown model weight");
        m = Week(100);
        Check(new SpanData(m, 5, null).HoursLeft == 0 && Double.IsNaN(new SpanData(m, -1, null).HoursLeft),
              "depleted weekly quota, no all-time projection");
        var events = new List<UsageRow> {
            new UsageRow { Time=Now.AddMinutes(-1), FileId="local", Account="sample", Input=100, Output=25 }
        };
        var local = Meter.Build(events, new Dictionary<string,string>(), Now, 0).Advance(Now.AddMinutes(1));
        var span = new SpanData(local, 30, null);
        Check(local.HasLocal && !local.Valid && span.Tokens == 125, "local usage survives missing weekly snapshot");
        Check(Double.IsNaN(local.Outlook.ResetHours) && Double.IsNaN(span.HoursLeft), "no fabricated countdown or forecast");
    }
    static UsageRow Sample(DateTime at,DateTime end,int used)
    {
        return new UsageRow{FileId="test",Account="account",Plan="demo",Time=at,Used=used,
            Reset=Meter.Unix(end),Model="gpt-6.3-astra",Tier="default",Input=100};
    }
    static void CheckEarly()
    {
        var day=Now.Date;
        var rows=new List<UsageRow>();
        var names=new Dictionary<string,string>();
        for(int i=-3;i<=0;i++){
            DateTime start=day.AddDays(i).AddHours(9).AddMinutes(15+i*7);
            rows.Add(Sample(start,start.AddDays(7),0));
            rows.Add(Sample(day.AddDays(i).AddHours(21),start.AddDays(7),30));
            if(i<0)rows.Add(Sample(day.AddDays(i+1).AddHours(8).AddMinutes(5),start.AddDays(7),32));
        }
        var tonight=day.AddHours(21.5);
        var app=Meter.Build(rows,names,tonight,0);
        Check(Desktop.Hint(app,app.Outlook).Contains("预计")&&Desktop.Hint(app,app.Outlook).Contains(day.AddDays(1).ToString("M/d")),
              "three consecutive early refreshes show the next morning as an estimate");
        Check(app.Outlook.EarlyDay=="明天上午"&&app.Outlook.EarlyRange.StartsWith("约 "),"estimate carries date and an approximate range");
        var tomorrow=day.AddDays(1);
        var morning=app.Advance(tomorrow.AddHours(8.5));
        Check(morning.Outlook.EarlyDay=="今天上午"&&morning.Outlook.EarlyRange=="待确认","midnight cannot roll an unconfirmed estimate forward");
        Check(morning.Reset==app.Reset&&morning.Used==30&&morning.WeeklyTokens==app.WeeklyTokens,"no speculative credits or new cycle");
        var late=app.Advance(tomorrow.AddHours(13));
        Check(late.Outlook.EarlyDay=="待确认"&&!late.Outlook.ResetNote(late).Contains("预计"),"after noon without data, wait for confirmation");
        Check(!app.Advance(tomorrow.AddDays(1)).Outlook.Early,"stale prediction expires");
        Check(!Meter.Build(rows,names,tonight,1).Outlook.Early,"incomplete logs suppress extra forecast");
        Check(!Meter.Build(rows.GetRange(3,rows.Count-3),names,tonight,0).Outlook.Early,"two early resets are not enough");
        rows.Add(Sample(tomorrow.AddHours(12.5),app.Reset,32));
        var missed=Meter.Build(rows,names,tomorrow.AddHours(13),0);
        Check(!missed.Outlook.Early&&missed.Reset==app.Reset&&missed.Used==32,"unchanged cycle after expected window restores regular deadline");
        rows.RemoveAt(rows.Count-1);
        var next=tomorrow.AddHours(9);
        rows.Add(Sample(next,next.AddDays(7),0));
        var renewed=Meter.Build(rows,names,next.AddMinutes(3),0);
        Check(renewed.Reset==next.AddDays(7)&&renewed.Used==0&&renewed.WeeklyTokens==100,"fresh evidence starts an actual new cycle");
        Check(renewed.Outlook.EarlyDate==tomorrow.AddDays(1),"new evidence permits a new projection");
        rows.RemoveAt(rows.Count-1);
        rows[rows.Count-2].Used=29;
        Check(!Meter.Build(rows,names,tonight,0).Outlook.Early,"later deadline without quota refill is not a reset");
        rows[rows.Count-2].Used=0;rows[3].Plan=rows[4].Plan=rows[5].Plan="other";
        Check(!Meter.Build(rows,names,tonight,0).Outlook.Early,"do not combine daily readings across plans");
    }
    static void Main()
    {
        CheckRanges(); CheckEvidence(); CheckEarly();
        Console.WriteLine("TOTAL " + count);
    }
}
