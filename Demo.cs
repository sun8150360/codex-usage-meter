using System;
using System.Collections.Generic;

// Synthetic data for screenshots. No Codex installation or usage logs required.
internal static class Demo
{
    internal static Meter Create(bool early=false)
    {
        var now = new DateTime(2026, 6, 18, 15, 30, 0, DateTimeKind.Local);
        var rows = new List<UsageRow>();
        var names = new Dictionary<string, string> {
            {"0", "整理项目文档"}, {"1", "绘制传感器数据曲线"},
            {"2", "补充单元测试"}, {"3", "设计监控面板"}
        };
        var rng = new Random(17);
        if(early){
            for(int n=3;n>0;n--){
                DateTime day=now.Date.AddDays(-n);
                var reset=Meter.Unix(day.AddDays(7).AddHours(9));
                foreach(int hr in new[]{9,21,32}){
                    rows.Add(new UsageRow{FileId="3",Turn="demo-"+n,Account="demo",Plan="pro",
                        Model="gpt-6.3-astra",Tier="default",Effort="high",Time=day.AddHours(hr),
                        Reset=reset,Used=hr==9?0:20,Input=100000,Cached=90000,Output=300});
                }
            }
            rows.Add(new UsageRow{FileId="3",Turn="demo-0",Account="demo",Plan="pro",
                Model="gpt-6.3-astra",Tier="default",Effort="high",Time=now.Date.AddHours(9),
                Reset=Meter.Unix(now.Date.AddDays(7).AddHours(9)),Used=0,Input=100000,Cached=90000,Output=300});
        }
        else
        for(int k=3;k>0;k--){
            for(int j=0;j<300;j++){
                rows.Add(new UsageRow{FileId="3",Turn="day"+k+"-"+j/60,Account="demo",Plan="pro",
                    Model="gpt-6.3-astra",Tier="default",Effort="high",Time=now.AddDays(-k).AddMinutes(j-240),
                    Reset=Meter.Unix(now.AddDays(3)),Used=(3-k)*5+j/60,Input=104000,Cached=94000,Output=400});
            }
        }
        for (int i = 0; i <= 720; i++) {
            int id = i % (i > 695 ? 3 : 4);
            int input = (int)((110000 + 49000 * Math.Sin(i / 8.0)) * (0.42 + rng.NextDouble()));
            rows.Add(new UsageRow {
                FileId = id.ToString(), Turn = id + "-" + i / 60, Account = "demo",
                Plan = "pro", Model = id==2 || (id==0 && i/60==9) ? "gpt-6.2-sol" : "gpt-6.3-astra",
                Effort = id==1?"ultra":id==2?"medium":id==3?"xhigh":new[]{"high","medium","ultra","max"}[i/120%4],
                Tier = (id == 1 || (id == 0 && (i < 240 || i/60==10 || i/60==11 || i/60==7))) ? "priority" : "default",
                Time = now.AddSeconds((i - 720) * 10 - 1), Reset = Meter.Unix(early?now.Date.AddDays(7).AddHours(9):now.AddDays(3)),
                Used = 15+i / 57, Input = input, Cached = input * 9 / 10, Output = rng.Next(80, 500)
            });
        }
        rows.Add(new UsageRow{Compaction=true,Time=now.AddMinutes(-20),Account="demo",FileId="0",Input=120000,Output=2100});
        return Meter.Build(rows, names, now, 0);
    }
}
