---
name: chatgpt-pulse
description: 打开本机 GPT Pulse 性能监测胶囊或取证面板。适用于用户想查看 Codex 的分段速度、缓存命中率、上下文占用、首响/首字延迟、防降智健康诊断或调用明细时。
---

根据操作系统打开已经安装的本机 GPT Pulse。该插件只负责在本地唤起桌面程序，不读取或上传任何会话正文，也不访问账号凭据。

在 Windows 上运行：

```powershell
$panel = Join-Path $env:LOCALAPPDATA 'ChatGPTPulse\ChatGPTPulse.exe'
if (Test-Path -LiteralPath $panel) { Start-Process -FilePath $panel } else { throw '未找到 GPT Pulse，请先将编译或下载的程序放入 %LOCALAPPDATA%\ChatGPTPulse' }
```

在 macOS 上运行：

```bash
open "$HOME/Applications/GPT Pulse.app"
```

如果程序尚未安装，请提示用户按照仓库 `README.md` 中对应系统的安装或构建步骤操作。所有被动监测数值均在本地只读解析 `~/.codex/sessions/**/*.jsonl` 日志（费用默认按内置 OpenAI 官方 API 阶梯单价折算，可在控制中心自定义覆盖）。

GPT Pulse 默认跟随前台 ChatGPT 或 Codex 窗口内选中的会话，切换到已结束或归档会话也能查看历史；顶部搜索框可检索并固定任意会话，点击“跟随当前窗口”恢复自动跟随。单击胶囊展开面板，在“用量统计 → 本机全部会话”中可查看跨项目历史快照、趋势图与排行，并支持导出 Excel、CSV 或复制 Markdown。

在“调用明细 → 按步查看”中，官方直连订阅与第三方反代会话共用统一的五档健康筛选栏：`全部 / 满血 / 单步异动 / 残血 / 硬降智`（再次点击可取消筛选；未完成、失败或缺少样本的步骤归入未判定并仅计入“全部”）：
- **速度与延迟**：“速度”列展示本步含等待均速，悬停可分别查看思考速率、正文流速、本机首响（TTFE）与首字（TTFT）拆解；“工具”和“思考”表示该步没有可计时的可见正文。
- **第一层被动日志取证**：零额外 Token 消耗识别回包模型失配、非 `resp_` 伪造 Responses 接口或 `encrypted_content` 推理密文剥离、按完整轮次评估的零思考降级（避免单轮内工具续接步误报）、未压缩同轮/跨轮上下文缩水（`记忆残血`）、带 6 分钟空闲 TTL 保护的连续前缀缓存失效（`缓存失锁`）以及分档位滑动窗口持续掉速（`算力残血`）。展开步骤可查看 `[日志实证]`、`[探针实证]` 或 `[统计推断]` 依据。
- **第二层控制中心主动验真**：支持通用的“认知与思考盲测 v2”（6 道耦合状态追踪整数题，自动监听 `.jsonl` 纯数字回复、拦截工具代算并交叉核对思考 Token 与密文字节）以及仅针对 `~/.codex/config.toml` 自定义 `https://` API-Key 反代的“反代协议验真”（两轮流式 `/v1/responses` 探针核验线上真实模型、`Fast` 档位过滤、密文往返与前缀缓存粘性）。
