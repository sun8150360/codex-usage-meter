# Codex 周额度 · Codex Usage Meter

适用于 Windows 的离线 Codex 用量监控工具。查看周额度、距重置时间和按所选时段推算的剩余时长。每个对话都显示即时消耗、模型设置和人民币参考费用。

An unofficial Windows desktop monitor for Codex quotas, local token usage and estimated API costs. No login, API key or network access required at runtime.

[下载 Windows 单文件版](https://github.com/sun8150360/codex-usage-meter/releases/latest/download/CodexMeter.exe) · [版本与 SHA-256](https://github.com/sun8150360/codex-usage-meter/releases/latest)

![周额度和按时段推算的剩余时长](docs/preview.png)

## 快速使用

在安装了 .NET Framework 4.8 的 Windows 电脑上运行 `CodexMeter.exe`。首次打开时扫描本机日志，此后约每 1.5 秒检查新记录。截图均由 [Demo.cs](Demo.cs) 的模拟数据生成。

- **常驻**　窗口可以缩放、置顶、切换小窗，记住大小和位置。最小化可收到托盘，左键托盘图标或再次打开快捷方式可恢复窗口。右键可打开费用、切换置顶、关闭低额提醒或退出。关闭窗口会退出程序，不会设置开机启动。
- **数字图标与提醒**　任务栏和托盘图标显示周剩余百分数，悬停托盘可查看官方周额度和重置时间。每个账号在同一周额度周期内，20%、10%、5%、0% 各档只提醒一次。一次跨过多档只提示当前档。关闭气泡、切换账号后返回、重启或日志暂缺套餐信息都不会重复触发。快照超过 60 分钟或有读取错误时暂停预测与提醒。
- **时段与对话**　图表可切换时段，支持从现在开始计量。下方列表独立显示近 60 秒 Token 用量和本机累计。点击右侧排序按钮切换最近活动、每分钟用量和累计量。1M 为 100 万，1B 为 10 亿。
- **明细**　按对话显示主对话最新设置，按提问显示该轮最后一条主对话用量记录。子任务单独列出，费用归入所属对话。历史按本机有用量的提问编号，相邻同日同配置的轮次合并，时间为首末用量记录。可筛选快速和极速。
- **数据状态**　点窗口底部查看扫描时间、官方记录时间、压缩文件数、读取异常、去重和缓存状态，以及单列的上下文压缩 Token。

![历史用量与模型](docs/history.png)

## 剩余时长与重置时间

- **预计下次刷新**　同一账号、同一套餐连续三天上午出现明显的提前清零时，首页、小窗和托盘优先显示下一次可能刷新的日期。估计来自本机最近的额度变化，首次观察到新额度的时刻只是上界。记录支持时显示粗略小时范围，不代表官方承诺。过了预计时段仍无新快照会显示待确认，若新快照明确仍在原周期，就恢复常规倒计时。程序不会提前修改实际余额。
- **距周重置**　常规时间取自本机周额度快照，始终可点击首页右上方的时间或“数据状态”查看。切换图表不会改变重置时间。
- **预计还能用**根据当前选中的时段估算。预计周剩余百分比除以该时段平均每小时消耗的周额度百分比，即为预计剩余小时数。时段内的空闲时间会影响平均值。
- 若先到重置时间，界面注明“理论时长·先重置”。选择“全部”时跨越多个周期，只看用量，不推算时长。记录太旧、计量时间不足、消耗为零或校准不足时不推算。
- 周额度来自本机日志快照。小数、满周可用 Token 和时长参照同账号、同套餐的历史变化校准。额度估算的权重与 API 价表分开，编辑汇率不会改变周额度。
- 没有有效周快照时，仍可查看本机对话、历史和费用，并将“本周”切换为滚动近 7 天。跨设备、延迟记账和日志缺失可能影响预测。


![模拟的连续提前刷新情形](docs/early.png)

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

在有交互桌面的 Windows 环境可以另运行 `.\build.ps1 -TrayTest`。测试使用临时窗口，检查系统最小化、托盘恢复、重复唤醒、屏幕外坐标和最大化状态。不会覆盖现有窗口设置。

## 许可

[MIT](LICENSE) · [第三方组件](THIRD-PARTY.txt) · 由社区独立开发，与 OpenAI 无隶属关系。
