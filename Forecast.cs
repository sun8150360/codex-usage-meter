using System;
using System.Collections.Generic;

// These estimates depend on the latest account snapshot, never the chart range.
// Shares are percentage points of the corresponding quota, not token fractions.
internal sealed class Forecast
{
    internal const int FreshMinutes = 60, HistoryDays = 14, MinimumDays = 3;
    internal DateTime ShortReset, ShortSnapshot;
    internal bool ShortValid, ShortStale, ShortIdle, ShortSampled, ShortResetsFirst;
    internal bool WeekStale, ActiveIdle, ActiveResetsFirst, HabitReady;
    internal int HabitDays;
    internal double ShortRemaining = Double.NaN, ShortHours = Double.NaN;
    internal double DailyBudget = Double.NaN, HourlyShare = Double.NaN, ActiveHours = Double.NaN;
    internal double HabitHours = Double.NaN, ResetRemaining = Double.NaN;

    internal static Forecast Build(Meter m, List<UsageRow> rows)
    {
        var f = new Forecast();
        f.ReadShort(m, rows);
        f.WeekStale = m.Snapshot != DateTime.MinValue &&
                      (!m.Valid || m.Now - m.Snapshot >= TimeSpan.FromMinutes(FreshMinutes));
        if (!m.Valid || f.WeekStale || m.Errors != 0) return f;

        double left = m.Estimate;
        f.DailyBudget = left / Math.Max(1d, (m.Reset - m.Now).TotalDays);
        if (left <= 0) { f.ActiveHours = 0; f.HourlyShare = Double.NaN; return f; }
        if (!m.Calibrated || (!m.Anchored && m.Used % 1 == 0)) return f;
        f.Recent(m, left);
        f.Habit(m, left);
        return f;
    }

    // The last hour includes pauses. A newly reset week has a shorter history.
    void Recent(Meter m, double left)
    {
        DateTime cutoff = m.Now.AddHours(-1);
        TimeSpan span = m.Now - (m.Start > cutoff ? m.Start : cutoff);
        if (span.TotalMinutes < 1) return;
        double total = 0;
        for (int i = m.Events.Count - 1; i >= 0; i--)
        {
            Reading e = m.Events[i];
            if (e.At <= cutoff) break;
            if (e.Row.Compaction || e.At > m.Now) continue;
            if (e.Value <= 0 && e.Tokens > 0) return;
            total += e.Value;
        }
        HourlyShare = total / m.Scale / span.TotalHours;
        if (HourlyShare <= 0) { ActiveIdle = true; return; }
        ActiveHours = left / HourlyShare;
        ActiveResetsFirst = ActiveHours >= (m.Reset - m.Now).TotalHours;
    }

    // Do not assume the short window consumes a fixed multiple of weekly quota.
    // Only infer its pace from readings belonging to the same five-hour window.
    void ReadShort(Meter m, List<UsageRow> rows)
    {
        UsageRow latest = null;
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            UsageRow r = rows[i];
            if (!ShortSample(m, r)) continue;
            if (latest != null && r.Time < latest.Time.AddHours(-5)) break;
            // A late response can still carry the previous window's counters.
            if (latest == null || r.ShortReset > latest.ShortReset + 90) latest = r;
        }
        if (latest == null) return;
        ShortSnapshot = latest.Time;
        ShortReset = Meter.Local(latest.ShortReset);
        ShortValid = ShortReset > m.Now;
        ShortStale = !ShortValid || m.Now - ShortSnapshot >= TimeSpan.FromMinutes(FreshMinutes);
        if (!ShortValid) return;
        ShortRemaining = 100 - latest.ShortUsed;
        if (ShortStale || m.Errors != 0) return;
        if (ShortRemaining <= 0) { ShortHours = 0; return; }

        DateTime earliest = latest.Time;
        double first = latest.ShortUsed;
        int distinct = 1;
        bool hasUsage = false;
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            UsageRow r = rows[i];
            if (r.Time < m.Now.AddHours(-1)) break;
            if (!ShortSample(m, r) || Math.Abs(r.ShortReset - latest.ShortReset) > 90) continue;
            if (r.Time < earliest)
            {
                earliest = r.Time;
                first = r.ShortUsed;
                distinct++;
            }
            if (r.Input > 0 || r.Output > 0) hasUsage = true;
        }
        TimeSpan observed = latest.Time - earliest;
        if (distinct < 3 || observed.TotalMinutes < 10) return;
        ShortSampled = true;
        double used = latest.ShortUsed - first;
        if (used <= 0)
        {
            // A flat rounded counter despite new usage is not evidence of idleness.
            ShortIdle = used == 0 && !hasUsage;
            return;
        }
        double hours = ShortRemaining * observed.TotalHours / used;
        ShortResetsFirst = hours >= (ShortReset - m.Now).TotalHours;
        if (!ShortResetsFirst) ShortHours = hours;
    }

    static bool ShortSample(Meter m, UsageRow r)
    {
        if (r.Account != m.Account || r.Plan != m.Plan || r.Time > m.Now || r.Compaction ||
            !(r.ShortUsed >= 0 && r.ShortUsed <= 100) ||
            r.ShortReset < 1500000000 || r.ShortReset > 4102444800) return false;
        long remaining = r.ShortReset - Meter.Unix(r.Time);
        return remaining > 0 && remaining <= 18090;
    }

    // Estimate a local clock-hour profile using only days with known usage.
    // A whole missing day is not an observed day off. Today's partial day does
    // not depress the average for its later hours. This is a conditional model
    // of another typical usage day, not an account-wide activity calendar.
    void Habit(Meter m, double left)
    {
        DateTime today = m.Now.Date, start = today.AddDays(-HistoryDays);
        var days = new double[HistoryDays][];
        var mixed = new bool[HistoryDays];
        for (int i = m.All.Count - 1; i >= 0; i--)
        {
            Reading e = m.All[i];
            if (e.At < start) break;
            if (e.At >= today || e.Row.Compaction || e.Tokens <= 0 ||
                e.Row.Account != m.Account || e.Row.Plan != m.Plan) continue;
            int day = (e.At.Date - start).Days;
            if (e.Value <= 0) { mixed[day] = true; continue; }
            if (days[day] == null) days[day] = new double[24];
            days[day][e.At.Hour] += e.Value / m.Scale;
        }
        var profile = new double[24];
        for (int day = 0; day < days.Length; day++)
        {
            if (days[day] == null || mixed[day]) continue;
            HabitDays++;
            for (int h = 0; h < 24; h++) profile[h] += days[day][h];
        }
        if (HabitDays < MinimumDays) return;
        HabitReady = true;
        for (DateTime t = m.Now; t < m.Reset;)
        {
            DateTime end = t.Date.AddHours(t.Hour + 1);
            if (end > m.Reset) end = m.Reset;
            double rate = profile[t.Hour] / HabitDays;
            double spend = rate * (end - t).TotalHours;
            if (rate > 0 && spend >= left)
            {
                double hours = (t - m.Now).TotalHours + left / rate;
                if (hours < (m.Reset - m.Now).TotalHours) HabitHours = hours;
                ResetRemaining = 0;
                return;
            }
            left -= spend;
            t = end;
        }
        ResetRemaining = Math.Max(0, left);
    }
}
