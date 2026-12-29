# Codex 周额度 · Codex Usage Meter

适用于 Windows 的离线 Codex 用量监控工具。打开一个小窗就能看周额度、短期额度、各对话的即时消耗、模型设置和人民币参考费用。

An unofficial Windows desktop monitor for Codex quotas, local token usage and estimated API costs. No login, API key or network access required at runtime.

[下载 Windows 单文件版](https://github.com/sun8150360/codex-usage-meter/releases/latest/download/CodexMeter.exe) · [版本与 SHA-256](https://github.com/sun8150360/codex-usage-meter/releases/latest)

![主窗口与双额度](docs/preview.png)

## 快速使用

在安装了 .NET Framework 4.8 的 Windows 电脑上运行 `CodexMeter.exe`。首次打开时扫描本机日志，此后约每 1.5 秒检查新记录。截图均由 [Demo.cs](Demo.cs) 的模拟数据生成。

- **常驻**　窗口可以缩放、置顶、切换小窗，记住大小和位置。最小化可收到托盘，左键托盘图标或再次打开快捷方式可恢复窗口。右键可打开费用、切换置顶、关闭低额提醒或退出。关闭窗口会退出程序，不会设置开机启动。
- **数字图标与提醒**　任务栏和托盘图标显示周剩余百分数，悬停托盘可看两档官方快照。最新读数进入 20%、10%、5%、0% 时提醒，同一额度周期内同级去重。允许系统通知后才能看到气泡。快照超过 60 分钟或有读取错误时暂停相关预测与提醒。
- **时段与对话**　图表可切换时段，支持从现在开始计量。下方列表独立显示近 60 秒 Token 用量和本机累计。点击右侧排序按钮切换最近活动、每分钟用量和累计量。1M 为 100 万，1B 为 10 亿。
- **明细**　按对话显示主对话最新设置，按提问显示该轮最后一条主对话用量记录。子任务单独列出，费用归入所属对话。历史按本机有用量的提问编号，相邻同日同配置的轮次合并，时间为首末用量记录。可筛选快速和极速。
- **数据状态**　点窗口底部查看扫描时间、官方记录时间、压缩文件数、读取异常、去重和缓存状态，以及单列的上下文压缩 Token。

![历史用量与模型](docs/history.png)

## 预测的含义

周额度来自本机日志快照。小数、满周可用 Token 和时长参照同账号、同套餐的历史变化校准。额度估算的权重与 API 价表分开，编辑汇率不会改变周额度。

| 读数 | 计算口径 |
| --- | --- |
| 按近 1 小时 | 以最近一小时的周额度消耗速度推算连续可用时长，包含空闲时间。新周期不足一小时用实际时长。切换图表不会改变这项预测。 |
| 日常习惯 | 统计之前 14 天同账号、同套餐的有效使用日，按本地每个钟点的平均消耗推演到重置。至少需 3 个有效日。整天无记录不计作休息日。 |
| 每天可用周额度 | 余量除以距重置的天数，不足一天时最多用完当前余量。 |
| 5 小时额度 | 使用日志中的 300 分钟快照。在同一周期近一小时内至少有 3 个不同时间点，跨度至少 10 分钟，才按实际额度变化推算。 |
| 预计先耗尽 | 比较两档预测与各自重置时间。缺少证据时不推断先后。 |

没有有效的 5 小时快照时，主页改为显示近 5 小时本机用量。没有有效周快照时，仍可查看本机对话、历史和费用，并将“本周”切换为滚动近 7 天。跨设备、延迟记账、日志缺失和使用习惯突变都会影响预测。

![连续使用、日常节奏和每日预算](docs/forecast.png)

## 费用和价表

点击“费用”查看今天、本周、本月或全部历史的 API 人民币估价和对话排行。今天和本月按本机日历计算，本周按额度周期计算。点击排行可打开整段对话。金额只估算模型 Token，不能视为实际订阅账单。

- 快速与极速加价按同模型、同用量切换到标准速度的价差计算。缓存净节省按同速度下缓存读取折扣减去写入溢价计算，可能是负值。
- 内置参考价表采用 2026-12-28 的[官方 API 价格](https://developers.openai.com/api/docs/pricing/)与[汇率中间价](https://www.chinamoney.com.cn/chinese/ccprnoticecontent/index.html?searchDate=2026-12-28)。默认每美元 6.7017 元。支持 GPT-6.3 Astra、[GPT-6.2 Astra](https://developers.openai.com/api/docs/models/gpt-6.2-astra)、GPT-6.2 Sol、[GPT-6.1 Sol](https://developers.openai.com/api/docs/models/gpt-6.1-sol)、GPT-6.1 Terra 和 GPT-6 Luna。内置极速优惠仅对应参考日。
- 普通输入、缓存读取、缓存写入、输出分别计价。按单条记录的输入长度应用长上下文费率。缓存写入按[默认 30 分钟](https://developers.openai.com/api/docs/guides/prompt-caching/)估算。输出包含推理。未计工具费、税费和其他折扣。缺价时单列未定价 Token，合计仅含可定价部分。
- 点击“编辑价表”打开本机 `prices.txt`，按模板修改单价、汇率和日期，保存为 UTF-8 后点击“重载价表”。本次运行若校验失败则保留上次有效值。删除自定义文件再重载可恢复默认。所有历史按当前价表统一估算，程序不会联网更新。

![人民币估价与排行](docs/fees.png)

## 数据、缓存与隐私

日志根目录默认为 `%USERPROFILE%\.codex`，设置了 `CODEX_HOME` 时优先使用该路径。程序只读 `sessions`、`archived_sessions` 和 `session_index.jsonl`，兼容 JSONL 及 Zstandard 压缩的 JSONL。活动与归档记录按事件去重，保留同一会话的不同片段。

文件压缩与模型上下文压缩分别处理。额外的上下文压缩响应在独立记录与压缩标记匹配、且未计入普通快照时单列，避免重复计量。不会把单列部分直接加入费用或周额度校准。

运行数据位于 `%LOCALAPPDATA%\CodexUsageMeter`，窗口状态和通知设置保存在 `desktop-v1.json`，自定义价格在 `prices.txt`。历史计数与必要的会话元数据使用 Windows DPAPI 绑定当前用户，保存在 `Cache` 目录，不缓存会话正文、标题或登录凭据。关闭程序后可以清除缓存，下次启动自动重建。反馈问题时请遮挡对话标题和个人路径，不要上传日志、账户配置或缓存文件。

## 从源码构建

在 Windows PowerShell 中进入仓库目录。首次构建会从 NuGet 下载锁定版本的 ZstdSharp.Port 和 .NET 依赖，并校验 SHA-256。后续可复用 `build\deps`。使用 .NET Framework 自带 C# 编译器。

```powershell
.\build.ps1
.\build.ps1 -Test -Preview
```

第一条命令生成单文件 `build\CodexMeter.exe`。第二条额外运行读取、统计、预测、定价、桌面和窗口交互测试并生成模拟截图。解码组件和许可随 EXE 嵌入，可在“数据状态”查看第三方许可。

## 许可

[MIT](LICENSE) · [第三方组件](THIRD-PARTY.txt) · 由社区独立开发，与 OpenAI 无隶属关系。
