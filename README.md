# GPT Pulse

GPT Pulse 在 ChatGPT 或 Codex 桌面客户端窗口旁提供轻量悬浮监测胶囊与本机取证面板（支持 Windows WPF 与 macOS 原生 SwiftUI）。它自动跟随当前前台窗口选中的会话，实时展示上下文占用率、分段吐字/思考速率、首响/首字延迟与费用折算，并在**100% 纯客户端、无需改动任何服务端**的前提下，为**官方直连订阅用户（ChatGPT Plus / Pro / Team）**与**无法修改服务端的第三方反代用户**提供统一的防降智诊断与主动验真闭环。

**Windows / macOS 1.3.7** · [MIT License](LICENSE) · [更新日志](CHANGELOG.md) · [Windows 详细说明](windows/README.md) · [macOS 安装与使用](macos/GPTPulse/README.md) · [Codex 插件安装](#codex-插件安装) · [开源净室导出](#开源净室导出脚本)

---

## 核心特性

- **100% 纯本机零侵入架构**：直接只读解析本机 `~/.codex/sessions/**/*.jsonl` 日志与服务商声明，不修改 ChatGPT / Codex 客户端文件，不读取 `~/.codex/auth.json` 或系统钥匙串（Keychain），不挂载任何后台遥测轮询，也不上传任何对话正文。
- **双人群覆盖（官方订阅 + 第三方反代）**：
  - **官方直连订阅用户（Plus / Pro / Team）**：实时监测套餐与窗口额度百分比、缓存命中率、Fast / Standard 分段思考速率与正文流速、排队首响（TTFE）延迟，以及通过「认知与思考盲测 v2」验证模型推理质量与加密思维链（`encrypted_content`）是否完整。
  - **第三方反代用户（无需服务端配合）**：仅凭客户端落盘日志与可选一键「反代协议验真」，即可在本地揪出 **ChatCompletions 伪造 `/v1/responses` 接口**、**剥离 `encrypted_content` 推理密文**、**未压缩中途静默截断上下文**、**多号轮询导致前缀缓存失锁**、**静默吞掉 `Fast/Priority` 服务档位**以及**偷换低配/非推理模型**等典型反代降级行为。
- **统一五档健康筛选栏 + 诚实证据标签**：所有会话统一归入 `全部` / `满血` / `单步异动` / `残血` / `硬降智` 五个健康分桶；展开任意步骤时，每条诊断结论均明确标注 `[日志实证]`、`[探针实证]` 或 `[统计推断]`，严格区分确定性数学/协议铁证与多步统计推断。

---

## Windows 快速开始

1. 前往 [GitHub Releases](https://github.com/a64307410/gpt-pulse/releases/latest) 下载 `ChatGPTPulse.exe` 与 `PulseWatch.exe`（或按 [Windows 构建说明](windows/README.md#从源码构建和验证) 在本地运行 `windows\Pulse\build.ps1` 编译），将两个文件放在同一目录。若需从 Codex 插件一键唤起，请放入 `%LOCALAPPDATA%\ChatGPTPulse`。
2. 先打开 ChatGPT 或 Codex 桌面端。双击 `ChatGPTPulse.exe` 可直接展开主面板；若希望启动时仅吸附显示悬浮胶囊，可在该目录执行：
   ```powershell
   .\ChatGPTPulse.exe --follow
   ```
3. 在宿主窗口切换会话，打开面板中的「调用明细 → 按步查看」：鼠标悬停在速度单元格可查看思考与正文分段计时，点击任意行可展开取证抽屉查看判定依据；使用顶部搜索框可检索并固定任意历史或归档会话。

> **零默认外联说明**：未配置 GitHub 仓库地址或自定义更新清单时，版本更新检查默认处于关闭（`off`）状态，程序启动后不会发起任何自动网络请求。

---

## 看懂悬浮胶囊与五档健康诊断

以下截图均使用模拟会话数据生成。胶囊最左侧统计本机正在运行的主会话数，其余指标对应当前跟随或固定的会话。

| 场景 | 胶囊展示 |
| --- | --- |
| 常规满血步骤：上下文占用、含等待均速与延迟 | ![监测胶囊](docs/screenshots/capsule.png) |
| 分段持续掉速提醒（最近 3 个可比步骤中 2 步偏慢） | ![分段持续偏慢胶囊](docs/screenshots/personal-capsule.png) |
| 命中结构性协议/模型异常时的硬降智预警 | ![硬降智预警胶囊](docs/screenshots/signal-live.png) |
| 检测到未压缩上下文或推理记忆丢失时的记忆残血提醒 | ![记忆残血胶囊](docs/screenshots/signal-memory.png) |

### 统一五档健康状态栏

在「调用明细 → 按步查看」顶部，官方订阅与第三方反代会话共用同一套五档健康筛选栏：

| 档位 | 子状态 / 标签 | 判定边界与证据性质 |
| --- | --- | --- |
| **全部** | `本机记录` / `运行中` / `调用失败` / `未完整返回`（右侧提示 `未判定` 数） | 汇总所有调用步骤；耗时过短的纯工具心跳或未完成调用保持未判定，不混入健康/异常分母 |
| **● 满血** | `满血`（通过主动探针后显示 `满血 · 已验真`） | 无模型失配、预期推理与 `encrypted_content` 密文存在、同轮输入单调守恒、缓存与分段速率均高于基线 |
| **● 单步异动** | `思考偏慢` · `正文偏慢` · `Fast 思考掉速` · `Fast 吐字掉速` · `首响偏慢` · `单步缓存骤降` · `上下文已压缩` · `疑似思考截断` · `单步零思考` · `未见加密推理块` · `Fast 档位被过滤` | 单步偶发波动、本机主动执行 `/compact` 压缩，或连续升级规则的首步观察哨，尚未达到连续残血或硬降智阈值 |
| **● 残血** | **`记忆残血`** · **`缓存失锁`** · **`算力残血 k/w`**（悬停药丸可看三类细分计数） | 区分 `[日志实证]` 的未压缩上下文/历史推理截断，与 `[统计推断]` 的连续前缀缓存失效或持续算力限流 |
| **● 硬降智** | **`硬降智 · 模型失配`** · **`硬降智 · 伪造Responses`** / **`密文剥离`** · **`硬降智 · 零思考降级`** · **`硬降智 · 验真未通过`** | 仅保留给结构性协议造假、回包模型不一致、整轮连续剥离推理能力或主动探针实锤失败，**绝不因单纯网速慢而误报硬降智** |

![五档调用明细与健康筛选栏](docs/screenshots/call-details.png)

---

## 纯客户端双层防降智与协议取证体系

### 第一层：零 Token 被动 `.jsonl` 日志取证（Layer 1）

GPT Pulse 在后台仅通过解析 Codex 本地生成的会话 `.jsonl` 事件流，运用五项经大样本实证校准的数学与协议不变量，实现零额外 Token 消耗的实时监测：

1. **`encrypted_content` 推理密文校验 vs 伪造 `/v1/responses` 反代（`[日志实证]`）**
   原生 OpenAI `/v1/responses` 响应 ID 恒以 `resp_` 开头，且在推理步骤的 `response_item:reasoning` 中携带加密思维链 `encrypted_content`（实测 `reasoning_output_tokens >= 64` 时密文密度中位数约 `41 B/tok`）。若反代用无状态 `/v1/chat/completions` 翻译伪装 `/v1/responses`（返回 `chatcmpl-` 等非 `resp_` ID 且无密文），或在具备实质推理输出（如 `>= 96` 思考 Token）的步骤连续剥离 `encrypted_content`（`0 B`），引擎将直接标记 **`硬降智 · 伪造Responses`** 或 **`硬降智 · 密文剥离`**。
2. **同轮输入 Token 单调守恒与跨轮换号失忆检测（`记忆残血`，`[日志实证]` / `[统计推断]`）**
   在原生 `/v1/responses` 多步工具链中，前序步骤的加密推理块会按完整思考 Token 数计入后续步骤的 `input_tokens`。在同一轮次（`turn_id` 相同）且本机未触发 `compacted` / `ContextCompaction` 时，`input_tokens` 必须单调非递减。若未压缩却出现显著输入回退（同时结合前缀缓存命中变化排除多智能体尾部临时消息折叠），即可实锤上游静默裁剪了历史消息或推理块（**`记忆残血`**）；跨轮次未压缩大上下文（`>= 30,000` Token）若发生输入缩水且前缀缓存从 `>= 70%` 瞬间跌至 `< 25%` 系统提示词底线，则精准捕获多号池跨轮换号导致的上下文失忆。
3. **带 6 分钟空闲 TTL 保护的前缀缓存失锁检测（`缓存失锁`，`[统计推断]`）**
   正常同轮连续调用的前缀缓存命中率中位数超过 `99%`。若活跃间隔（相邻两步 `<= 6 分钟`）内连续多步出现 `cached_input_tokens == 0` 或大上下文命中率跌破 `20%`，判定为反代未透传 `prompt_cache_key` 或无粘性轮询账号池导致的 **`缓存失锁`**；若两步间隔 `> 6 分钟`，则自动识别为服务端 KV 缓存自然过期，最多提示 `单步缓存骤降` 并重置计数，避免误报。
4. **按轮次（Turn-Scoped）聚合的零思考降级守卫（`零思考降级`，`[统计推断]`）**
   实证表明，在 `high` / `ultra` 满血推理会话中，单轮内约 `20%` 的工具调用续接步本身不再重复思考（`reasoning_output_tokens == 0`），但该轮首步早已完成深度思考。因此 GPT Pulse 严格按**完整轮次**（`turn_token_usage.reasoning_output_tokens` 与整轮累计密文）评估思考缺失：仅当高思考档位模型在完整有效轮次内整轮零思考、零密文时，首轮提示 `单步零思考`，连续 `>= 2` 轮升级为 **`硬降智 · 零思考降级`**，彻底消除工具续接步误报。
5. **分档位 + 会话自适应 P10 分段测速与排队卡顿识别（`算力残血`，`[统计推断]`）**
   按（会话、服务商、模型族、请求档位）独立建组：区分 `Fast / Priority` 基线（思考 `24 tok/s`、正文 `32 tok/s`）与 `Standard` 基线（思考 `15 tok/s`、正文 `16 tok/s`），并在积累 `>= 6` 个样本后启用 `max(固定基线, 历史 P10 × 72%)` 自适应正文下限。最近 3 个可比步骤中至少 2 步且当前步掉速（或连续 3 步遭遇严重首响排队阻塞）时标记 **`算力残血`**。

![速度悬浮卡拆解本步均速、正文流速、思考速率、首响与首字](docs/screenshots/speed-hover.png)

**为什么主表速度显示 56.8 tok/s，悬停却能看到 108.3 tok/s？** 示例步骤共输出 420 Token（160 思考 + 260 正文），含等待总耗时 7.40 秒，因此含等待均速为 `420 ÷ 7.40 ≈ 56.8 tok/s`；而正文流式吐字阶段仅耗时 2.40 秒，纯正文流速为 `260 ÷ 2.40 ≈ 108.3 tok/s`。主表速度列、排序与胶囊统一使用含等待均速，悬停即可查看分段实测。

| 官方直连订阅测速与额度快照 | 实时监控与分步取证抽屉 |
| --- | --- |
| [![个人订阅测速与套餐信息](docs/screenshots/personal-subscription.png)](docs/screenshots/personal-subscription.png) | [![直连实时监控](docs/screenshots/direct-subscription-realtime.png)](docs/screenshots/direct-subscription-realtime.png) |

[查看实时监控总览](docs/screenshots/realtime.png) · [查看硬降智协议取证](docs/screenshots/step-protocol.png) · [查看记忆残血取证](docs/screenshots/step-memory.png) · [查看算力残血取证](docs/screenshots/step-slowdown.png) · [查看工具调用步骤展示](docs/screenshots/tool-calls.png)

### 第二层：控制中心主动 / 半自动验真工具（Layer 2）

被动日志只能看到客户端侧记录的请求模型与请求档位。当怀疑上游静默替换模型、限制隐藏思维链深度或吞掉 `Fast` 档位时，可在「控制中心」（或实时监控页快捷入口）启用两项客户端主动验真工具：

1. **认知与思考盲测 v2（官方订阅与第三方反代通用）**
   - 本地确定性随机生成 **6 道强耦合整数状态追踪题**（12 步双寄存器分支取模机、带双障碍条件对角网格 DP、8 步双端队列条件推弹模拟、数位和与双余数耦合区间计数、9 步数据依赖循环置换哈希、9 节点禁等长连跳最短路）。
   - 提示词契约强制要求模型**禁用任何工具调用、禁止输出演算过程，仅输出唯一一行 `<6位校验码> a1 a2 a3 a4 a5 a6`**，迫使模型将全部工作记忆压入内部隐藏思维链（CoT）。
   - **自动日志核验 + 工具作弊拦截 + 手动粘贴兜底**：在当前监控的 Codex 会话中发送题目后，GPT Pulse 自动从 `.jsonl` 提取纯数字校验行（不保存任何对话文本），自动拦截调用过代码/命令行工具代算的无效测试（标记 `工具代算 · 盲测无效`），并将**答题得分 + `reasoning_output_tokens` 消耗量 + `encrypted_content` 密文字节数**交叉比对，给出 `满血 · 已验真`、`思考缩水` 或 `硬降智 · 验真未通过`（`[探针实证]`）。若在 ChatGPT 网页端或其他外部客户端测试，也可直接粘贴单行答案手动评分。
2. **反代协议验真（仅针对 `~/.codex/config.toml` 自定义 `https://` API-Key 反代）**
   - 仅当当前会话使用自定义第三方反代（`provider != "openai"` 且 `requires_openai_auth != true`，配置了 `https://` `base_url`）时开放，由用户手动一键触发；**绝不读取 `~/.codex/auth.json` 个人订阅凭据，且禁止 HTTP 重定向（`AllowAutoRedirect = false`）**。
   - 发送一轮两步极低成本（合计输出约 120–180 Token，成本 `< $0.005`）的流式 `/v1/responses` 协议探针，内置 **1,152 Token 静态校准前缀**（跨过 OpenAI `1,024` Token 前缀缓存激活门槛）与 `prompt_cache_key`：
     - **Turn 1** 核验：真实回包 ID 是否为原生 `resp_`、线上 `response.model` 是否与请求模型一致、`response.service_tier` 是否将 `Fast / Priority` 静默降级为 `default`、是否返回 `encrypted_content` 推理密文。
     - **Turn 2** 核验：将 Turn 1 的 `encrypted_content` 原样回传，检测反代是否完整支持多步加密推理块往返（不报 HTTP 400 或剥离报错），并检查 `cached_tokens` 是否命中前缀缓存粘性。
   - 验真确认的实际服务档位会自动同步至当前会话的费用折算模型。

---

## 用量统计、费用折算与控制中心

支持按轮、按步或会话汇总查看 Token 用量，可按健康档位、模型或关键字筛选排序，并一键导出 Excel、CSV 或复制 Markdown。「本机全部会话」提供跨项目历史快照、日/月趋势图、90 天以上按日热力图以及模型/项目/会话排行。

费用默认按内置 OpenAI 官方 API 阶梯单价表本地估算（区分未缓存输入、缓存命中输入、总输出、模型专属 Fast 倍率及 272k 长上下文阶梯），亦可在控制中心为任意模型设置自定义单价覆盖。官方订阅会话展示的是同等 Token 用量的 API 等值估算，实际扣费以订阅账单为准。

| 当前会话与全局用量统计 | 控制中心（胶囊、盲测验真、计价与更新） |
| --- | --- |
| [![用量统计](docs/screenshots/usage.png)](docs/screenshots/usage.png) | [![控制中心](docs/screenshots/settings.png)](docs/screenshots/settings.png) |

Windows 版胶囊与明细视觉布局致敬 [Antigravity Usage Monitor](https://github.com/yuhuan-dev/antigravity-usage-monitor)。[查看 Windows 完整指标与构建验证说明](windows/README.md)

---

## macOS 版本

macOS 版 **1.3.7** 采用原生 SwiftUI 构建，与 Windows 版保持 100% 诊断规则对齐：完整支持窗口辅助功能跟随、五档健康筛选栏、第一层被动 `.jsonl` 取证、第二层「认知与思考盲测 v2」与「反代协议验真」、分段测速悬浮拆解、全量历史趋势排行与导出。[查看 macOS 详细安装与实机核验指南](macos/GPTPulse/README.md)

### 环境要求与源码安装

- macOS 13 或更高版本，Xcode 15 或更高版本
- 已安装 ChatGPT 或 Codex 桌面客户端

```bash
git clone https://github.com/a64307410/gpt-pulse.git
cd gpt-pulse
bash macos/GPTPulse/scripts/verify.sh && bash macos/GPTPulse/scripts/install.sh
```

上述命令会先执行离线单元测试与 `dist/GPTPulse.app` 构建校验，再安装至 `~/Applications/GPT Pulse.app`、注册登录启动项并启动应用。请在 `系统设置 → 隐私与安全性 → 辅助功能` 中开启 `GPT Pulse` 权限，使胶囊能够跟随宿主窗口移动与切换会话。

卸载命令：

```bash
bash macos/GPTPulse/scripts/uninstall.sh
```

---

## Codex 插件安装

本仓库内置 Codex 插件市场定义，可在支持插件市场的 Codex 客户端中安装，用于从对话中直接唤起本机已安装的 GPT Pulse 面板：

```bash
codex plugin marketplace add https://github.com/a64307410/gpt-pulse.git
codex plugin add chatgpt-pulse@gpt-pulse
```

请先按对应操作系统安装桌面端程序（Windows 默认查找 `%LOCALAPPDATA%\ChatGPTPulse\ChatGPTPulse.exe`，macOS 默认查找 `~/Applications/GPT Pulse.app`）。插件仅负责在本地拉起桌面程序，不读取或转发任何会话内容。

---

## 开源净室导出脚本

若你 Fork 本仓库或需要生成一份**零历史提交包袱、自动替换仓库地址并通过敏感词扫描**的干净 Git 仓库以推送到 GitHub，可在 Windows PowerShell 5.1+ 中运行内置导出脚本：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\export-github-clean.ps1 `
  -OutDir "C:\dev\gpt-pulse-github" `
  -GitHubRepo "<owner>/<repo>"
```

该脚本会自动完成以下步骤：
1. 将干净的源码、文档、15 张脱敏演示截图与构建脚本复制到仓库外的 `-OutDir`（自动排除 `.git/`、本地编译产物与临时截图；如需附带刚编译好的 `ChatGPTPulse.exe` 与 `PulseWatch.exe`，可额外加 `-IncludeBinaries`）。
2. 当传入 `-GitHubRepo "<owner>/<repo>"` 时，一步将 Markdown 文档、`release-manifest.json`、Windows `Updater.cs` 与 macOS `UpdateFormat.swift` 中的 `a64307410/gpt-pulse` 占位符及默认 `GitHubRepo` 配置写入目标仓库名。
3. 对导出目录执行全量敏感词与内部特征扫描，一旦命中任何残留立即报错中止。
4. 在 `-OutDir` 初始化全新的 `main` 分支单提交 Git 仓库（`git init -b main`），确保不包含任何历史提交记录或旧标签。

---

## 日志读取范围与隐私承诺

GPT Pulse 仅在本地只读访问以下数据：

- `~/.codex/sessions/**/*.jsonl`、`~/.codex/archived_sessions/**/*.jsonl` 与 `session_index.jsonl`（提取 `session_meta`、`turn_context`、`response_item` 元数据与 `encrypted_content` 字节长度、`token_usage_record`、`event_msg` 计时/额度快照及 `compacted` 标记；盲测监听仅正则提取单行纯数字校验码与整数答案，**绝不存储自然语言提问或回答正文**）。
- `~/.codex/config.toml` 中的 `[model_providers.<id>]` 服务商段落（仅用于判断官方直连 vs 第三方反代；仅在用户主动点击「反代协议验真」时于内存中解析该自定义反代的 `https://` `base_url` 与请求头/环境变量鉴权，不落盘、不外传）。
- **绝不读取** `~/.codex/auth.json` 或 macOS Keychain 中的个人账号 OAuth 凭据。
- **绝不后台上传**会话日志、对话内容或遥测信息；GitHub 版本更新检查未配置仓库或手动关闭时完全静默。
