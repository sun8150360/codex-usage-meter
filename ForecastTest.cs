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
    static void Main()
    {
        CheckRanges(); CheckEvidence();
        Console.WriteLine("TOTAL " + count);
    }
}
