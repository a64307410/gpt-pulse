# 更新日志

[返回项目首页](README.md) · [Windows 使用说明](windows/README.md) · [macOS 安装与使用](macos/GPTPulse/README.md)

## 1.3.7 · 开源首发版（Windows & macOS 双端对齐）

本版本为 GPT Pulse 面向公众开源的纯客户端跨平台版本，Windows（WPF / .NET Framework 4.8）与 macOS（原生 SwiftUI / macOS 13+）实现 100% 诊断规则与交互对齐，无需任何服务端改造即可同时服务官方直连订阅（ChatGPT Plus / Pro / Team）与第三方反代会话。

### 统一纯客户端防降智与健康诊断（Layer 1 + Layer 2）

- **统一五档健康筛选栏**：将所有会话的步骤状态统一收敛为 `全部` / `满血` / `单步异动` / `残血`（含 `记忆残血`、`缓存失锁`、`算力残血` 悬停细分） / `硬降智`（含 `模型失配`、`伪造Responses` / `密文剥离`、`零思考降级`、`验真未通过`），并在取证抽屉中为每项结论标注 `[日志实证]`、`[探针实证]` 或 `[统计推断]`。
- **第一层：零 Token 被动 `.jsonl` 日志取证**：
  - **加密思维链与伪造 Responses 识别**：校验 `response_id` 的 `resp_` 前缀与 `response_item:reasoning` 的 `encrypted_content` 密文字节数，零成本识别无状态 ChatCompletions 翻译伪装接口或中途剥离推理密文的行为。
  - **未压缩上下文守恒校验（`记忆残血`）**：基于同轮未压缩 `input_tokens` 单调不减不变量（结合前缀缓存命中率排除多智能体尾部折叠）以及跨轮大上下文输入与前缀缓存同步崩塌特征，精准捕捉上游静默截断历史消息或跨轮换号失忆。
  - **带 6 分钟空闲 TTL 保护的 `缓存失锁` 检测**：识别活跃调用间隔内连续丢失前缀缓存的无粘性轮询或 `prompt_cache_key` 失效，同时自动豁免超过 6 分钟空闲导致的服务端 KV 缓存自然过期。
  - **按轮次（Turn-Scoped）评估的 `零思考降级`**：结合 `turn_token_usage.reasoning_output_tokens` 与整轮累计密文在完整轮次边界判定思考缺失，彻底消除单轮内工具调用续接步（`reasoning == 0`）引发的误报。
  - **分档位与会话自适应 P10 分段测速（`算力残血`）**：按会话、服务商、模型族与请求档位（`Fast / Priority` vs `Standard`）建立独立测速基线与自适应 `P10 × 72%` 下限，并支持识别工具步中的单条说明文本流速与连续首响排队卡顿。
- **第二层：控制中心主动验真工具**：
  - **认知与思考盲测 v2**：内置 6 道确定性随机耦合状态追踪整数题，强制单行免工具输出，支持 `.jsonl` 自动监听匹配、工具代算作弊拦截、`reasoning_output_tokens` + `encrypted_content` 交叉核验及外部客户端手动粘贴评分。
  - **反代协议验真**：面向 `~/.codex/config.toml` 自定义 `https://` API-Key 反代的一键两轮流式 `/v1/responses` 协议探针（内置 1,152 Token 静态前缀缓存校准块，绝不读取 `auth.json` 或 Keychain，禁止重定向），一次核验 `resp_` ID、`response.model`、`Fast -> default` 静默切档、`encrypted_content` 往返兼容性与 Turn 2 `cached_tokens` 粘性。

### 窗口跟随、计量统计与工程卫生

- **精准窗口与会话跟随**：自动跟随前台 ChatGPT / Codex 窗口当前文档，切换窗口自动清理旧固定状态；支持检索运行中、已结束与归档会话，正确识别 `event_msg:thread_settings_applied` 中的会话中途服务商与档位切换，并自动过滤后台子代理与审查线程干扰。
- **全量统计、阶梯计价与导出**：内置 OpenAI API 模型阶梯单价表（支持 Fast 倍率、缓存折扣、272k 长上下文阶梯与自定义覆盖），提供「本机全部会话」独立快照、热力图、排行与 Excel / CSV / Markdown 导出。
- **零默认外联与净室交付**：移除全部专有网络轮询与本地遥测缓存；GitHub Releases 更新检查在未配置目标仓库前默认关闭（`off`）；新增 `scripts/export-github-clean.ps1` 一键净室导出与敏感词自检脚本。
