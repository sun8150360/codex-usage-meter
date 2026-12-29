using System;
using System.Collections.Generic;
using System.Linq;

// No account or real history is needed for this test suite.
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
        return new Meter {
            Now = Now, Reset = Now.AddDays(2), Start = Now.AddDays(-5), Snapshot = Now,
            Used = used, Account = "sample", Plan = "test", Scale = 2,
            ThisWeek = new History { Level = used }
        };
    }
    static UsageRow Short(int minutes, double used, int resetMinutes = 120)
    {
        return new UsageRow {
            FileId = "sample", Account = "sample", Plan = "test", Time = Now.AddMinutes(minutes),
            ShortReset = Meter.Unix(Now.AddMinutes(resetMinutes)), ShortUsed = used
        };
    }
    static Forecast Run(Meter week, params UsageRow[] rows)
    {
        return Forecast.Build(week, rows.OrderBy(x => x.Time).ToList());
    }
    static Reading Item(DateTime t, double cost)
    {
        var r = new UsageRow { Time = t, FileId = "sample", Account = "sample", Plan = "test", Input = 100 };
        return new Reading { Row = r, Value = cost * 2 };
    }
    static void CheckWeekly()
    {
        var m = Week();
        var f = Run(m);
        Check(!f.ShortValid && !f.ShortStale && Double.IsNaN(f.ShortHours), "missing short window");
        Check(f.ActiveIdle && f.HourlyShare == 0 && Double.IsNaN(f.ActiveHours), "idle hour is not unlimited");
        Check(Near(f.DailyBudget, 12), "daily percentage budget uses fractional days");
        m.Events.Add(Item(Now.AddMinutes(-60), 99));
        m.Events.Add(Item(Now.AddMinutes(-40), 4));
        m.Events.Add(Item(Now.AddMinutes(-10), 2));
        var compact = Item(Now, 90);
        compact.Row.Compaction = true;
        m.Events.Add(compact);
        f = Run(m);
        Check(Near(f.HourlyShare, 6) && Near(f.ActiveHours, 4), "one-hour pace excludes boundary and compaction");
        m.Reset = Now.AddMinutes(35);
        f = Run(m);
        Check(f.ActiveResetsFirst && Near(f.DailyBudget, 24), "reset takes precedence and last day budget capped");
        m.Events.RemoveAt(0);
        m.Start = Now.AddMinutes(-45);
        Check(Near(Run(m).HourlyShare, 8), "new week uses available portion of hour");
        m.Start = Now.AddSeconds(-20);
        Check(Double.IsNaN(Run(m).HourlyShare), "under one minute does not project");
        m = Week();
        m.Snapshot = Now.AddMinutes(-60);
        f = Run(m, Short(-60, 20), Short(-30, 40), Short(0, 60));
        Check(f.WeekStale && !f.ActiveIdle && Double.IsNaN(f.ActiveHours) && Near(f.ShortHours, 1),
              "stale weekly snapshot does not suppress fresh short quota");
        m = Week();
        m.Scale = 0;
        f = Run(m);
        Check(!f.ActiveIdle && Double.IsNaN(f.HourlyShare) && Near(f.DailyBudget, 12), "uncalibrated budget only");
        m = Week();
        m.Events.Add(Item(Now, 0));
        Check(Double.IsNaN(Run(m).ActiveHours), "unknown usage weight suppresses pace");
        m = Week(100);
        Check(Run(m).ActiveHours == 0 && Run(m).DailyBudget == 0, "weekly depletion");
        m.Errors = 1;
        f = Run(m, Short(-60, 20), Short(-30, 40), Short(0, 60));
        Check(f.ShortValid && Double.IsNaN(f.ShortHours) && Double.IsNaN(f.ActiveHours), "read failure suppresses forecasts");
    }
    static void CheckShort()
    {
        var m = Week();
        UsageRow first = Short(-60, 20), middle = Short(-30, 40), latest = Short(0, 60);
        var f = Run(m, first, middle, latest);
        Check(f.ShortValid && Near(f.ShortHours, 1) && f.ShortRemaining == 40, "independent five-hour net pace");
        var foreign = Short(0, 98); foreign.Account = "other";
        var otherPlan = Short(0, 100); otherPlan.Plan = "other";
        var compact = Short(0, 97); compact.Compaction = true;
        f = Run(m, first, middle, latest, compact, foreign, otherPlan, Short(1, 91), Short(0, 82, 501));
        Check(f.ShortRemaining == 40 && Near(f.ShortHours, 1), "ignore unrelated, future, malformed and compaction data");
        f = Run(m, first, latest);
        Check(!f.ShortSampled && Double.IsNaN(f.ShortHours), "two short readings insufficient");
        f = Run(m, Short(-9, 0), Short(-4, 4), latest);
        Check(!f.ShortSampled, "short time span rejected");
        f = Run(m, first, first, latest);
        Check(!f.ShortSampled, "duplicate timestamps do not create evidence");
        f = Run(m, Short(-60, 2), Short(-30, 3), Short(0, 4));
        Check(f.ShortResetsFirst && Double.IsNaN(f.ShortHours), "short quota cannot run out before reset at this pace");
        f = Run(m, first, middle, Short(-2, 60), Short(-1, 100, 5));
        Check(f.ShortRemaining == 40 && f.ShortSnapshot == Now.AddMinutes(-2), "ignore late previous-window response");
        f = Run(m, Short(-60, 99, -10), Short(-32, 100, -10), latest);
        Check(!f.ShortSampled && f.ShortRemaining == 40, "no borrowing from previous reset");
        f = Run(m, Short(-68, 20));
        Check(f.ShortValid && f.ShortStale && Double.IsNaN(f.ShortHours), "stale but unexpired short reading");
        f = Run(m, Short(-30, 89, 0));
        Check(!f.ShortValid && f.ShortStale && Double.IsNaN(f.ShortRemaining), "expired short reading");
        f = Run(m, first, Short(-30, 20), Short(0, 20));
        Check(f.ShortIdle && Double.IsNaN(f.ShortHours), "flat idle short quota");
        first.Input = 20;
        f = Run(m, first, Short(-30, 20), Short(0, 20));
        Check(!f.ShortIdle && Double.IsNaN(f.ShortHours), "rounded flat quota with activity");
        Check(Run(m, Short(0, 100)).ShortHours == 0, "short exhaustion needs no pace");
    }
    static void CheckHabit()
    {
        var m = Week();
        for (int i = 6; i >= 1; i--)
        {
            DateTime day = Now.Date.AddDays(-i);
            m.All.Add(Item(day.AddHours(9), 4));
            m.All.Add(Item(day.AddHours(15), 3));
            if (i == 6) m.All.Add(Item(day.AddHours(16), 0));
            if (i == 5) m.All.Add(Item(day.AddHours(16), 0));
            if (i == 4) m.All.Add(Item(day.AddHours(16), 0));
        }
        var ignored = Item(Now.AddDays(-15), 90);
        m.All.Insert(0, ignored);
        ignored = Item(Now.AddDays(-1), 90); ignored.Row.Plan = "other";
        m.All.Add(ignored);
        ignored = Item(Now.AddHours(-1), 90); m.All.Add(ignored);
        var f = Run(m);
        Check(f.HabitReady && f.HabitDays == 3 && Near(f.ResetRemaining, 10) && Double.IsNaN(f.HabitHours),
              "three complete usage days, missing model days and current day excluded");
        m.Used = m.ThisWeek.Level = 95;
        f = Run(m);
        Check(f.HabitReady && Near(f.HabitHours, 6.5) && f.ResetRemaining == 0, "partial first hour and quiet hours");
        m.All.RemoveAll(e => e.At.Date == Now.AddDays(-1).Date);
        f = Run(m);
        Check(!f.HabitReady && f.HabitDays == 2 && Double.IsNaN(f.ResetRemaining), "missing day does not count as rest");
    }
    static void Main()
    {
        CheckWeekly(); CheckShort(); CheckHabit();
        Console.WriteLine("TOTAL " + count);
    }
}
