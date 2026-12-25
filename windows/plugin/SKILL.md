---
name: chatgpt-pulse
description: 在 Windows 上打开或调出 GPT Pulse 性能监测悬浮窗。用于用户要打开 Pulse、显示 Codex 实时速度胶囊或查看本机 Codex 调用明细与防降智诊断面板时。
---

用 PowerShell 运行以下命令打开已安装的本机面板。已有实例会展开并回到前台。

```powershell
$panel = Join-Path $env:LOCALAPPDATA 'ChatGPTPulse\ChatGPTPulse.exe'
if (Test-Path -LiteralPath $panel) { Start-Process -FilePath $panel } else { throw '未找到本机 GPT Pulse 面板，请将 ChatGPTPulse.exe 与 PulseWatch.exe 放入 %LOCALAPPDATA%\ChatGPTPulse' }
```

默认跟随前台 ChatGPT 或 Codex 窗口中的当前会话（包括已结束与归档会话）。无法自动消歧时，可在面板顶部搜索并固定历史会话，点击“跟随当前窗口”恢复自动跟随。单击胶囊展开或收起，按 `Esc` 收起。可在控制中心调整胶囊指标、刷新间隔、自定义模型单价与 GitHub 更新方式。

胶囊左侧“运行中”统计本机正在运行的主会话总数，其余指标来自所选会话最近一步有效调用。费用默认按内置 OpenAI 官方 API 阶梯单价本地折算（个人订阅展示同等用量的 API 等值估算）。程序纯本机只读解析 `~/.codex/sessions/**/*.jsonl`，不上传日志，也不读取 `~/.codex/auth.json`。

在“调用明细 → 按步查看”中，官方直连订阅与第三方反代会话统一使用五档健康筛选栏（`全部 / 满血 / 单步异动 / 残血 / 硬降智`）：
- **速度与延迟**：“速度”列展示本步含等待均速，悬停可查看思考速率、正文流速、本机首响（TTFE）与首字（TTFT）拆解；“工具”和“思考”表示该步无可计时的可见正文。
- **被动日志取证与主动验真**：展开任意步骤可查看 `[日志实证]`、`[探针实证]` 或 `[统计推断]` 诊断依据，涵盖回包模型失配、非 `resp_` 伪造 Responses / `encrypted_content` 密文剥离、按完整轮次评估的零思考降级、未压缩输入缩水（`记忆残血`）、带 6 分钟空闲 TTL 保护的连续前缀缓存失效（`缓存失锁`）及分段持续掉速（`算力残血`）。控制中心另提供通用的“认知与思考盲测 v2”与针对自定义 `https://` 反代的“反代协议验真”。
