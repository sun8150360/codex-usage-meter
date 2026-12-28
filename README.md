# Codex 周额度 · Codex Usage Meter

Windows 桌面小工具，查看 Codex 每个对话的实时 Token 用量、周额度剩余和预计可用时长。支持置顶、小窗和历史对比。

An unofficial, local-only Windows monitor for Codex token usage and weekly quota estimates.

[下载 Windows 版](https://github.com/sun8150360/codex-usage-meter/releases/latest/download/CodexMeter.exe) · [查看版本和校验值](https://github.com/sun8150360/codex-usage-meter/releases/latest)

![模拟数据生成的主窗口](docs/preview.png)

## 使用

在装有 .NET Framework 4.8 的 Windows 电脑上运行 `CodexMeter.exe`。无需安装或填写 API 密钥。首次打开会扫描本机日志，此后约每 1.5 秒检查一次新记录。关闭窗口即可退出。

- **上方图表**可切换最近 5 分钟、30 分钟、1 小时、本周和全部。点击“从现在计量”可单独观察一项任务，选择预设时段即可结束计量。
- **下方列表**独立于图表。绿色数字统计最近 60 秒的 Token，空闲一分钟后归零。下方小字保留本机可读记录中的累计量。1M 等于 100 万，1B 等于 10 亿。
- **按对话 / 按每次提问**可切换统计粒度。点击右侧排序按钮，在最近活动、每分钟用量和累计量之间切换。点击任意一行可查看明细。
- **当前速度**显示本机日志里主对话最新记录的模式，例如“当前：标准”或“当前：快速”。子任务只贡献用量，不改变主对话的速度标签。切换模式后，等 Codex 写入设置记录，列表就会刷新。若日志没有提供可识别的模式，显示“速度未记录”。
- **本轮速度**取该次提问最后一条主对话用量记录的速度。点击列表项，可在详情里查看曾用的模型和速度。
- **预计还能用**按预计周剩余百分比除以每小时消耗的周额度百分比计算。比如剩余 60%，每小时用掉周额度的 5%，预计还能用 12 小时。若先到重置时间，界面会注明“理论值·先重置”。

## 读数与局限

日志中的周额度快照提供官方读数。小数部分、满周可用 Token 和剩余时长是本机估算，不能作为官方计费依据。

程序根据同账号、同套餐的历史额度变化校准用量。模型、缓存输入、输出和速度档位的相对权重见 [Meter.cs](Meter.cs) 中的 `Weight`。总 Token 数为输入加输出，缓存输入已包含在输入中。每小时预测以所选时段的平均消耗为准，包含空闲时间。

记录不足、时段过短、速度为零、权重未知或选择“全部”时，部分预测可能显示为“—”。跨设备使用、日志缺失和延迟记账都会影响结果。Codex 日志格式变化也可能导致数据不完整。

## 数据与隐私

默认读取当前用户目录下的 `.codex`，设置了 `CODEX_HOME` 时优先使用该目录。程序从 `sessions`、`archived_sessions` 和 `session_index.jsonl` 读取用量、会话标题及相关元数据，在本机内存中计算。程序没有联网或上传功能，不修改 Codex 日志。

上图由 [Demo.cs](Demo.cs) 的模拟数据生成。反馈问题时请遮挡对话标题、账号和路径，避免提交原始会话日志。

## 从源码构建

在 Windows PowerShell 中进入仓库目录运行以下命令。脚本使用 .NET Framework 自带的 C# 编译器，无需 NuGet 包。

```powershell
.\build.ps1
.\build.ps1 -Test -Preview
```

第一条命令生成 `build\CodexMeter.exe`。第二条命令额外运行日志读取、统计逻辑和窗口交互测试，并在 `build` 目录生成模拟截图。测试只使用生成的样本数据。

## 许可

[MIT](LICENSE) · 本项目由社区独立开发，与 OpenAI 无隶属关系。
