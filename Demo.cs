using System;
using System.Collections.Generic;

// Synthetic data for screenshots. No Codex installation or usage logs required.
internal static class Demo
{
    internal static Meter Create()
    {
        var now = new DateTime(2026, 6, 18, 15, 30, 0, DateTimeKind.Local);
        var rows = new List<UsageRow>();
        var names = new Dictionary<string, string> {
            {"0", "整理项目文档"}, {"1", "绘制传感器数据曲线"},
            {"2", "补充单元测试"}, {"3", "设计监控面板"}
        };
        var rng = new Random(17);
        for (int i = 0; i <= 720; i++) {
            int id = i % (i > 695 ? 3 : 4);
            int input = (int)((110000 + 49000 * Math.Sin(i / 8.0)) * (0.42 + rng.NextDouble()));
            rows.Add(new UsageRow {
                FileId = id.ToString(), Turn = id + "-" + i / 60, Account = "demo",
                Plan = "pro", Model = "gpt-6.3-astra",
                Tier = (id == 1 || (id == 0 && i < 240)) ? "priority" : "default",
                Time = now.AddSeconds((i - 720) * 10 - 1), Reset = Meter.Unix(now.AddDays(4)),
                Used = i / 57, Input = input, Cached = input * 9 / 10, Output = rng.Next(80, 500)
            });
        }
        return Meter.Build(rows, names, now, 0);
    }
}
