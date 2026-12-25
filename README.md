<div align="center">

<img src="docs/screenshots/signal-live.png" alt="GPT Pulse 悬浮监测胶囊" width="420" />

# GPT Pulse

ChatGPT 与 Codex 桌面端的本地实时测速、上下文用量、配额追踪与纯客户端「防降智 / 残血」取证伴侣（Windows WPF & macOS 原生 SwiftUI，零外部运行时依赖）。

[![Release](https://img.shields.io/github/v/release/a64307410/gpt-pulse?style=flat-square&color=2A5E76&label=release)](https://github.com/a64307410/gpt-pulse/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/a64307410/gpt-pulse/total?style=flat-square&color=0ea5e9)](https://github.com/a64307410/gpt-pulse/releases)
[![Stars](https://img.shields.io/github/stars/a64307410/gpt-pulse?style=flat-square&color=f59e0b)](https://github.com/a64307410/gpt-pulse/stargazers)
[![License](https://img.shields.io/github/license/a64307410/gpt-pulse?style=flat-square&color=3b82f6)](LICENSE)
[![Pure Local](https://img.shields.io/badge/privacy-100%25%20%E7%BA%AF%E6%9C%AC%E6%9C%BA%20%C2%B7%200%20%E9%81%A5%E6%B5%8B-10b981?style=flat-square)](#数据边界与隐私承诺)
[![Platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20macOS-6366f1?style=flat-square)](#支持环境)
[![Inspired By](https://img.shields.io/badge/inspired%20by-Antigravity%20Usage%20Monitor-8b5cf6?style=flat-square)](https://github.com/yuhuan-dev/antigravity-usage-monitor)

[开发初衷与实测现场](#开发初衷与实测现场) · [功能](#功能) · [截图](#截图) · [支持环境](#支持环境) · [安装](#安装) · [使用方式](#使用方式) · [取证与计算口径](#取证与计算口径) · [本地开发](#本地开发) · [致谢](#致谢)

[Windows 详细指南](windows/README.md) · [macOS 安装与核验](macos/GPTPulse/README.md) · [Codex 插件安装](#codex-插件安装) · [更新日志 (v1.3.7)](CHANGELOG.md)

<br />

<img src="docs/screenshots/call-details.png" alt="GPT Pulse 五档健康筛选栏与分步调用明细预览" width="100%" />

<br />

[下载最新版本 (Releases v1.3.7)](https://github.com/a64307410/gpt-pulse/releases/latest) · [直链下载 `ChatGPTPulse.exe`](https://github.com/a64307410/gpt-pulse/releases/download/v1.3.7/ChatGPTPulse.exe) · [直链下载 `PulseWatch.exe`](https://github.com/a64307410/gpt-pulse/releases/download/v1.3.7/PulseWatch.exe)

</div>

---

## 开发初衷与实测现场

我自己是 [@yuhuan-dev](https://github.com/yuhuan-dev) 开源的 **[Antigravity Usage Monitor](https://github.com/yuhuan-dev/antigravity-usage-monitor)** 的忠实重度用户。用过它的朋友一定懂那种顺手的感觉——一个安静吸附在窗口边上的轻量悬浮胶囊，配上点开即看的四标签明细面板，当前上下文吃到了多少、思考和吐字掉没掉速、首字卡了多久、缓存有没有命中，抬眼一扫就清清楚楚。

但在日常主力使用 **ChatGPT / Codex** 写代码时，我翻遍了 GitHub 和社区，却一直找不到一款类似的监控工具。更让人头疼的是，高强度写代码时 GPT 经常会在毫无提示的情况下悄悄进入 **「残血」** 甚至 **「降智（硬降智）」** 状态——无论是**官方 Plus / Pro / Team 直连订阅**高峰期隐性算力限流掉速、思考深度缩水，还是**无法改动服务端的第三方反代**用无状态接口伪装原生 `/v1/responses`、中途剥离 `encrypted_content` 推理密文、未压缩偷偷裁剪上下文记忆、多号轮询导致前缀缓存失锁。很多时候只觉得模型突然「变笨了、失忆了、慢得离谱」，却拿不出任何客观证据来确认到底发生了什么。

下面这组我自己日常编码时的**真实实测现场**，就是做这个项目最直接的原因：

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/real-case-inspiration.jpg" alt="日常使用 Antigravity Usage Monitor 实拍：一眼看穿长上下文掉速与首字延迟飙升" />
      <br />
      <b>① 灵感之源：日常重度使用 <a href="https://github.com/yuhuan-dev/antigravity-usage-monitor">Antigravity Usage Monitor</a> 实拍</b>
      <br />
      <sub>会话推到 <code>254k–268.8k</code> 时，吐字骤跌至 <code>3.1 tok/s</code>、首字飙到 <code>81.7s–91.0s</code>，一眼就能看清性能崩塌</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/real-case-pelican.jpg" alt="Codex 实测绘制鹈鹕骑自行车 SVG 动画，遭遇隐性掉速耗时 4 分 57 秒" />
      <br />
      <b>② 切肤之痛：Codex 跑个「鹈鹕骑自行车」SVG 竟卡了 4 分 57 秒</b>
      <br />
      <sub>切回 ChatGPT / Codex 写 <code>pelican_bicycle.html</code> 时突然慢如蜗牛、体感疑似残血降智，却苦于没有任何面板能查证</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="docs/screenshots/real-case-pulse.png" alt="GPT Pulse 实测 87 步长上下文会话，精准抓出 Fast 思考掉速与算力残血 2/3" width="92%" />
      <br />
      <b>③ 自己动手：用 GPT Pulse 实测 87 步（<code>169.7k–189.6k</code>）<code>gpt-6.3-astra</code> 长会话，一眼揪出「算力残血」</b>
      <br />
      <sub>缓存命中率仍保持 <code>98.2%–99.9%</code>（排除失忆与协议造假），但 <code>#77</code>、<code>#78</code>（红框 <code>● 算力残血 2/3</code>，跌至 <code>18.4 tok/s</code>）、<code>#82</code>、<code>#85</code> 被精准捕获连续 <code>Fast 思考掉速</code>——到底是算力限流、记忆被裁还是伪造接口硬降智，从此有据可查</sub>
    </td>
  </tr>
</table>

找了很久实在没有现成方案后，我决定自己动手造一个——这便是 **GPT Pulse**。它的**悬浮监测胶囊与四标签面板交互 UI 直接致敬并复刻自 [Antigravity Usage Monitor](https://github.com/yuhuan-dev/antigravity-usage-monitor)**，把同样轻量、跟手、克制的监控体验带到 ChatGPT 与 Codex 桌面端；同时针对 GPT / Codex 的协议特性，从零构建了一套 **100% 纯客户端、无需任何服务端配合** 的「**残血 / 硬降智**」被动日志取证引擎与主动盲测验真工具。

衷心感谢 [@yuhuan-dev](https://github.com/yuhuan-dev) 与 **[Antigravity Usage Monitor](https://github.com/yuhuan-dev/antigravity-usage-monitor)** 珠玉在前的设计灵感！如果你平时也在使用 Google Antigravity，强烈推荐去给原项目点一颗 Star。

---

## 功能

### 悬浮胶囊与实时监控

- **窗口跟随胶囊与自由槽位编排**：自动跟随前台激活的 ChatGPT / Codex 桌面窗口与当前选中会话；胶囊最左侧实时显示本机运行中的主会话数（点击可快捷切换），右侧可按点击顺序自由组合 1–5 项核心指标（上下文占用环、本步均速、首响/首字延迟、缓存命中率、会话均速、本步耗时、本步费用、会话总用量），并在命中异常时自动弹出 **残血 / 硬降智预警药丸**（满血正常时自动收起保持清爽）。
- **分段测速与耗时悬停拆解**：不仅统计包含排队等待的「本步均速（`tok/s`）」，还通过本地事件流精确拆解 **纯思考速率（`Reasoning tok/s`）**、**纯正文流速（`Streaming tok/s`）**、**本机首响（`TTFE`，已扣除前序本地工具耗时）** 与 **本机首字（`TTFT`）**；鼠标悬停速度列即可一秒看穿慢在排队、慢在思考还是慢在吐字。
- **官方订阅与第三方反代双人群统一覆盖**：纯本地自动识别会话归属——**官方直连订阅（Plus / Pro / Team）** 实时展示套餐与窗口已用额度百分比、请求档位、缓存命中率与分段流速；**第三方自定义反代** 无需服务端做任何改动，即可在客户端侧透视协议真伪、密文连续性与多号池粘性。

### 纯客户端双层防降智与残血取证

- **统一五档健康筛选栏 + 诚实证据分级**：「调用明细 → 按步查看」顶部将所有步骤收敛为 **`全部`** / **`● 满血`** / **`● 单步异动`** / **`● 残血`**（悬停药丸细分 `记忆残血` · `缓存失锁` · `算力残血`） / **`● 硬降智`**（`模型失配` · `伪造Responses` · `密文剥离` · `零思考降级` · `验真未通过`）。展开任意步骤取证抽屉，每条诊断结论均诚实标注 **`[日志实证]`**、**`[探针实证]`** 或 **`[统计推断]`**，**绝不因单纯网速慢而误报硬降智**。
- **Layer 1：零 Token 被动 `.jsonl` 日志取证**：后台零额外配额消耗，直接验证 5 项协议与数学不变量——① 原生 `resp_` 响应前缀与 `encrypted_content` 加密推理密文字节完整性；② 同轮未压缩 `input_tokens` 单调守恒与跨轮大上下文换号失忆识别；③ 带 **6 分钟空闲 TTL 豁免保护** 的前缀缓存失锁检测；④ 按**完整轮次（Turn-Scoped）**聚合的零思考降级守卫（彻底消除单轮工具调用续接步 `0` 思考误报）；⑤ 区分 `Fast` / `Standard` 档位与会话自适应 `P10 × 72%` 下限的分段算力掉速识别。
- **Layer 2：控制中心主动盲测与反代协议验真**：
  - **认知与思考盲测 v2（官方直连与反代通用）**：本地确定性生成 6 道无法靠公式跳步的强耦合整数状态追踪题，契约强制免工具单行回复 `<6位校验码> a1 a2 a3 a4 a5 a6`；自动监听 `.jsonl` 纯数字答案、自动拦截偷偷调用代码/命令行代算的作弊行为（标记 `工具代算 · 盲测无效`），并将得分、`reasoning_output_tokens` 与 `encrypted_content` 密文字节数交叉核验（亦支持粘贴网页端答案手动评分）。
  - **反代协议验真（仅限自定义 `https://` API-Key 反代）**：手动一键发送 2 轮极低成本（合计输出百余 Token，成本 `< $0.005`）流式 `/v1/responses` 探针（内置 `1,152` Token 静态缓存校准前缀与 `prompt_cache_key`），一站式实测原生 `resp_` ID、真实线上 `response.model`、`Fast -> default` 静默切档、`encrypted_content` 第 2 轮往返兼容性与 `cached_tokens` 缓存粘性。

### 用量统计、阶梯计价与导出

- **当前会话与本机全量历史账本**：支持「当前会话」与「本机全部会话」独立快照（自动去重并过滤子代理与内部审查噪音），支持今天、1 天、7 天、14 天、30 天、全部及自定义时间窗，提供平滑趋势曲线、**跨度 `>90` 天自动日历热力图**、按月堆叠视图，以及 **模型 / 项目工作区 / 会话** 多维排行。
- **官方 API 阶梯费用折算与单价覆盖**：内置主流 OpenAI / Codex 模型官方 API 阶梯单价表（区分未缓存输入、缓存命中输入、总输出、模型专属 Fast 倍率及 `>272k` 长上下文阶梯；若反代协议验真测出真实档位则自动联动修正），支持在控制中心为任意模型设置自定义单价覆盖。
- **多格式一键导出**：支持按步、按轮及总汇总视图一键导出 **Excel**、**CSV** 或复制 **Markdown** 诊断与用量报表。

### 双端原生架构与隐私边界

- **Windows & macOS 原生轻量实现**：Windows 版基于系统自带 .NET Framework 4.8 WPF（`csc.exe` 零外部 NuGet 依赖，核心主程序体积约 300 KB）；macOS 版基于原生 SwiftUI 构建，双端保持 **100% 诊断规则与口径对齐**，并配套 Codex 插件支持在对话中一键拉起。
- **只读零侵入与零凭据访问**：绝不修改宿主客户端文件，**绝不读取 `~/.codex/auth.json` 或 macOS Keychain 个人 OAuth 凭据**，绝不存储或上传任何自然语言对话正文，未配置更新源时开箱 100% 零后台网络请求。

---

## 截图

*以下功能演示截图均基于标准脱敏模拟会话生成，覆盖官方直连订阅与第三方反代两类场景的完整取证视图。*

### 多状态悬浮监测胶囊

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/capsule.png" alt="常规满血监测胶囊" />
      <br />
      <b>常规满血状态（上下文环 · 含等待均速 · 延迟）</b>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/personal-capsule.png" alt="算力残血预警胶囊" />
      <br />
      <b>分段持续掉速预警（<code>算力残血 2/3</code>）</b>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/signal-memory.png" alt="记忆残血预警胶囊" />
      <br />
      <b>未压缩上下文 / 推理密文丢失（<code>记忆残血</code>）</b>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/signal-live.png" alt="硬降智预警胶囊" />
      <br />
      <b>结构性协议 / 模型异常预警（<code>硬降智 · 伪造Responses</code>）</b>
    </td>
  </tr>
</table>

### 四标签主面板

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/realtime.png" alt="实时监控标签页" />
      <br />
      <b>实时监控（取证摘要 · 上下文构成 · 速率走势）</b>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/call-details.png" alt="调用明细与五档健康筛选栏" />
      <br />
      <b>调用明细（统一五档健康筛选栏 · 按步追踪）</b>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/usage.png" alt="用量统计与模型排行" />
      <br />
      <b>用量统计（Token 拆分 · 缓存命中 · 趋势排行）</b>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/settings.png" alt="控制中心与主动验真" />
      <br />
      <b>控制中心（胶囊编排 · 认知盲测 v2 · 反代协议验真）</b>
    </td>
  </tr>
</table>

### 分步取证抽屉、官方订阅与分段测速拆解

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/personal-subscription.png" alt="官方直连订阅满血取证与分段计时" />
      <br />
      <b>官方直连订阅（套餐额度快照 · 满血分段计时）</b>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/direct-subscription-realtime.png" alt="官方直连实时监控算力掉速提醒" />
      <br />
      <b>官方直连实时监控（Fast 思考掉速 · 算力残血识别）</b>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/step-protocol.png" alt="硬降智伪造 Responses 协议取证抽屉" />
      <br />
      <b>硬降智取证抽屉（<code>[日志实证]</code> 非原生 <code>resp_</code> 且零密文）</b>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/step-memory.png" alt="记忆残血同轮输入缩水取证抽屉" />
      <br />
      <b>记忆残血取证抽屉（<code>[日志实证]</code> 未压缩同轮输入缩水）</b>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/step-slowdown.png" alt="算力残血分段掉速取证抽屉" />
      <br />
      <b>算力残血取证抽屉（<code>[统计推断]</code> 思考速率低于 Fast 基线）</b>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/tool-calls.png" alt="长会话多步工具调用高缓存追踪" />
      <br />
      <b>长会话工具链（107 步连续工具调用与 99%+ 缓存追踪）</b>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="docs/screenshots/speed-hover.png" alt="速度列悬停拆解本步均速、正文流速、思考速率、首响与首字" width="440" />
      <br />
      <b>速度单元格悬停卡（同一步拆解含等待均速 <code>56.8 tok/s</code> vs 纯正文流速 <code>108.3 tok/s</code> vs 思考速率 <code>40 tok/s</code>）</b>
    </td>
  </tr>
</table>

---

## 支持环境

| 运行环境 / 会话类型 | 窗口跟随悬浮胶囊 | Layer 1 被动日志取证 | Layer 2 主动验真工具 | 用量账本与报表导出 |
| :--- | :---: | :---: | :---: | :---: |
| **Windows 10 / 11（WPF 原生）** | 前台宿主窗口自动吸附 | 完整 5 档健康 + 分段测速 | 认知盲测 v2 + 反代协议验真 | 热力图 / Excel / CSV / MD |
| **macOS 13+（SwiftUI 原生）** | 辅助功能窗口跟随 + 登录项 | 100% 跨端规则对齐 | 认知盲测 v2 + 反代协议验真 | 热力图 / Excel / CSV / MD |
| **官方直连订阅（Plus / Pro / Team）** | 套餐额度 + 流速 + 预警药丸 | 缓存 / 算力掉速 / 思考完整性 | 认知与思考盲测 v2 | API 等值阶梯折算参考 |
| **第三方反代（`~/.codex/config.toml`）** | 实时协议/记忆/算力异常药丸 | 伪造接口 / 密文剥离 / 换号失忆 / 失锁 | 认知盲测 v2 + 2 轮反代协议探针 | 联动实测有效档位折算 |
| **Codex 插件市场集成** | 对话内一键唤起本机胶囊/面板 | 复用桌面端本地引擎 | 复用桌面端本地引擎 | 零会话内容读取或转发 |

> [!NOTE]
> - **零宿主侵入**：Windows 与 macOS 双端均不修改 ChatGPT 或 Codex 客户端二进制、`app.asar` 或安装包，仅在本地只读监听 `~/.codex/sessions/**/*.jsonl` 日志增量与窗口焦点变化。
> - **零个人凭据读取**：程序**绝不访问** `~/.codex/auth.json` 或 macOS Keychain 中的个人订阅 OAuth 令牌；「反代协议验真」仅针对用户在 `config.toml` 中显式配置的第三方 `https://` API-Key 反代开放，且严禁 HTTP 重定向（`AllowAutoRedirect = false`）。
> - **开箱零默认外联**：未显式配置更新仓库或手动关闭更新时，应用启动后不会发起任何自动网络请求。

---

## 安装

### Windows（推荐下载 Release 预编译版 `v1.3.7`）

前往 [GitHub Releases (`v1.3.7`)](https://github.com/a64307410/gpt-pulse/releases/latest) 下载 [`ChatGPTPulse.exe`](https://github.com/a64307410/gpt-pulse/releases/download/v1.3.7/ChatGPTPulse.exe) 与 [`PulseWatch.exe`](https://github.com/a64307410/gpt-pulse/releases/download/v1.3.7/PulseWatch.exe)，将两个文件放在**同一目录**即可运行（若希望配合下方 Codex 插件一键唤起，建议放入 `%LOCALAPPDATA%\ChatGPTPulse`）。详细功能说明见 [Windows 使用与取证指南](windows/README.md)。

<details>
<summary>Windows PowerShell 一键下载并部署到 <code>%LOCALAPPDATA%\ChatGPTPulse</code></summary>

```powershell
$installDir = Join-Path $env:LOCALAPPDATA "ChatGPTPulse"
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Invoke-WebRequest -Uri "https://github.com/a64307410/gpt-pulse/releases/download/v1.3.7/ChatGPTPulse.exe" -OutFile (Join-Path $installDir "ChatGPTPulse.exe")
Invoke-WebRequest -Uri "https://github.com/a64307410/gpt-pulse/releases/download/v1.3.7/PulseWatch.exe" -OutFile (Join-Path $installDir "PulseWatch.exe")
Start-Process -FilePath (Join-Path $installDir "ChatGPTPulse.exe")
```

</details>

### macOS（原生 SwiftUI 源码校验与安装）

环境要求：**macOS 13+**、**Xcode 15+**，并已安装 ChatGPT 或 Codex 桌面客户端。完整实机核验步骤见 [macOS 安装与使用指南](macos/GPTPulse/README.md)。

```bash
git clone https://github.com/a64307410/gpt-pulse.git
cd gpt-pulse
bash macos/GPTPulse/scripts/verify.sh && bash macos/GPTPulse/scripts/install.sh
```

上述脚本会先在隔离临时目录运行全部离线单元测试并构建签名校验 `dist/GPTPulse.app`，随后安装至 `~/Applications/GPT Pulse.app`、注册登录启动项并启动程序。首次启动请在 **`系统设置 → 隐私与安全性 → 辅助功能`** 中开启 `GPT Pulse` 权限，使悬浮胶囊能够自动跟随宿主窗口。

卸载命令：

```bash
bash macos/GPTPulse/scripts/uninstall.sh
```

### Codex 插件安装

本仓库内置了 Codex 插件市场定义，可在支持插件市场的 Codex 客户端中安装，用于从对话内直接唤起本机已安装的 GPT Pulse 胶囊与面板：

```bash
codex plugin marketplace add https://github.com/a64307410/gpt-pulse.git
codex plugin add chatgpt-pulse@gpt-pulse
```

安装插件前请先按对应系统部署桌面端（Windows 默认查找 `%LOCALAPPDATA%\ChatGPTPulse\ChatGPTPulse.exe`，macOS 默认查找 `~/Applications/GPT Pulse.app`）。插件仅负责在本地唤起桌面程序，不读取或转发任何对话内容。

---

## 使用方式

1. **启动面板或静默吸附胶囊**：
   - **Windows**：先打开 ChatGPT 或 Codex 桌面窗口。直接双击 `ChatGPTPulse.exe` 打开主面板；若希望日常启动时仅吸附显示悬浮胶囊，可在程序目录执行：
     ```powershell
     .\ChatGPTPulse.exe --follow
     ```
   - **macOS**：安装后登录自启默认仅显示悬浮胶囊；从访达、菜单栏或 Codex 插件启动时直接展开主面板。单击胶囊即可展开/收起面板，按 `Esc` 快速收起。
2. **自动跟随与历史会话检索**：
   - 在宿主客户端切换会话时，GPT Pulse 默认按 `1 秒` 刷新周期自动同步对应的 `.jsonl` 日志；也可通过面板顶部搜索框按标题、项目、日期或 Thread ID 检索并固定任意运行中、已结束或 `archived_sessions` 归档会话。
3. **五档健康筛选与分步取证**：
   - 打开 **「调用明细 → 按步查看」**：鼠标悬停速度数字可查看分段耗时，点击表头可排序，点击任意步骤行展开取证抽屉，通过顶部五档药丸一键过滤异常：

| 健康档位 | 包含子状态 / 标签 | 判定边界与证据等级 |
| :--- | :--- | :--- |
| **全部** | `本机记录` / `运行中` / `调用失败` / `未完整返回`（右侧单独标注 `未判定` 数） | 汇总全部调用；极短纯工具心跳或未完成请求保持未判定，不污染健康分母 |
| **● 满血** | `满血`（近期通过主动探针核验后升级显示 `满血 · 已验真`） | 无模型失配、预期推理与 `encrypted_content` 密文完整、同轮输入守恒、缓存与分段流速达标 |
| **● 单步异动** | `思考偏慢` · `正文偏慢` · `Fast 思考掉速` · `Fast 吐字掉速` · `首响偏慢` · `单步缓存骤降` · `上下文已压缩` · `疑似思考截断` · `单步零思考` · `未见加密推理块` · `Fast 档位被过滤` | 单步偶发波动、`>6 分钟` 空闲后服务端 KV 缓存自然过期、本机主动 `/compact` 压缩，或连续升级规则的首步观察哨 |
| **● 残血** | **`记忆残血`** · **`缓存失锁`** · **`算力残血 k/w`**（悬停药丸可查看三类精确计数） | 区分 `[日志实证]` 的未压缩上下文/历史密文丢失，与 `[统计推断]` 的活跃期内连续缓存失锁或滑动窗口持续算力限流 |
| **● 硬降智** | **`硬降智 · 模型失配`** · **`硬降智 · 伪造Responses`** / **`密文剥离`** · **`硬降智 · 零思考降级`** · **`硬降智 · 验真未通过`** | 严格保留给协议造假、回包模型篡改、整轮连续剥离思考能力或主动探针实锤失败，**绝不因单纯网速慢误报** |

4. **主动盲测与反代协议验真**：
   - 当怀疑上游表面返回正常字段、实则暗中削减隐藏思维链深度、偷换同协议低配模型或过滤 `Fast` 档位时，切换至 **「控制中心」**（或点击「实时监控」页快捷入口）：
     - 点击 **「认知与思考盲测 v2 → 新题组并复制」**，将生成的 6 道状态追踪题直接发给当前 Codex 会话，等待模型单行回复后自动完成日志匹配、工具作弊校验与密文核验；
     - 若当前为 `config.toml` 自定义 `https://` 反代会话，点击 **「一键执行 2 轮协议验真」**，数秒内即可获取线上真实协议、模型 ID、档位透传、密文往返与缓存粘性实证报告。

---

## 取证与计算口径

<details>
<summary>第一层（Layer 1）：五项零 Token 被动 <code>.jsonl</code> 日志取证不变量详解</summary>

1. **`encrypted_content` 推理密文校验 vs 伪造 `/v1/responses` 反代（`[日志实证]`）**
   原生 OpenAI `/v1/responses` 响应 ID 恒以 `resp_` 开头，且在推理步骤的 `response_item:reasoning` 中携带加密思维链 `encrypted_content`（大样本实测 `reasoning_output_tokens >= 64` 时密文密度中位数约 `41 B/tok`）。若反代用无状态 `/v1/chat/completions` 翻译伪装 `/v1/responses`（返回 `chatcmpl-` 等非 `resp_` ID 且密文为 `0 B`），单步直接标记 **`硬降智 · 伪造Responses`**；若虽为 `resp_` ID 但在实质推理步（如思考 `>= 96` Token）连续剥离 `encrypted_content`（`0 B`），则升级标记 **`硬降智 · 密文剥离`**。
2. **同轮输入 Token 单调守恒与跨轮换号失忆检测（`记忆残血`，`[日志实证]` / `[统计推断]`）**
   在原生 `/v1/responses` 多步工具链中，前序步骤的加密推理块会按完整思考 Token 数计入后续步骤的 `input_tokens`。同一轮次（`turn_id` 相同）且本机未触发 `compacted` / `ContextCompaction` 时，`input_tokens` 必须单调非递减；若未压缩却出现显著输入缩水（并结合前缀缓存命中下滑排除多智能体尾部临时状态折叠），即可实锤上游静默裁剪了历史消息或推理块（**`记忆残血`**）。跨轮次未压缩大上下文（`>= 30,000` Token）若发生输入回退且缓存命中率从 `>= 70%` 骤跌至 `< 25%` 系统提示词底线，则精准捕获多号池跨轮换号导致的上下文失忆。
3. **带 6 分钟空闲 TTL 保护的前缀缓存失锁检测（`缓存失锁`，`[统计推断]`）**
   正常同轮连续调用的前缀缓存命中率中位数超过 `99%`。若 `<= 6 分钟` 活跃间隔内连续多步出现 `cached_input_tokens == 0` 或大上下文命中率跌破 `20%`，判定为反代未透传 `prompt_cache_key` 或无粘性随机轮询号池导致的 **`缓存失锁`**；若相邻两步间隔 **`> 6 分钟`**，引擎自动识别为服务端 KV 缓存自然过期，最多提示 `单步缓存骤降` 并重置连续计数，避免误报。
4. **按完整轮次（Turn-Scoped）聚合的零思考降级守卫（`零思考降级`，`[统计推断]`）**
   实证表明，在 `high` / `ultra` 满血推理会话中，单轮内约 `20%` 的工具调用续接步本身不再重复思考（`reasoning_output_tokens == 0`），因为该轮首步已完成深度规划。GPT Pulse 严格在**完整轮次终点**（结合 `turn_token_usage.reasoning_output_tokens` 与整轮累计密文）评估思考缺失：仅当高思考强度推理模型在完整有效轮次（输入 `>= 1,500`、输出 `>= 96`）整轮累计 `0` 思考且 `0` 密文时，首轮记为 `单步零思考`，连续 `>= 2` 轮升级为 **`硬降智 · 零思考降级`**。
5. **分档位 + 会话自适应 P10 分段测速与排队阻塞识别（`算力残血`，`[统计推断]`）**
   按（会话、服务商、模型族、有效档位）独立建组：区分 `Fast / Priority` 基线（思考 `24 tok/s`、正文 `32 tok/s`）与 `Standard` 基线（思考 `15 tok/s`、正文 `16 tok/s`），并在积累 `>= 6` 个样本后启用 `max(固定基线, 历史 P10 × 72%)` 自适应正文下限。最近 3 个可比步骤中至少 2 步且当前步掉速（或连续 3 步遭遇严重首响排队卡顿）时标记 **`算力残血`**。

</details>

<details>
<summary>第二层（Layer 2）：认知与思考盲测 v2 与反代协议验真机制详解</summary>

- **认知与思考盲测 v2（官方订阅与第三方反代通用，`[探针实证]`）**：
  - **题型设计**：本地确定性种子即时构造 **6 道强耦合整数状态追踪题**（12 步双寄存器分支取模机、带双障碍条件对角网格 DP、8 步双端队列条件推弹模拟、数位和与双余数耦合区间计数、9 步数据依赖循环置换哈希、9 节点禁等长连跳最短路）。
  - **免草稿纸高压契约**：强制模型**禁止调用任何工具、禁止输出任何中间演算过程，仅输出唯一一行 `<6位校验码> a1 a2 a3 a4 a5 a6`**，迫使模型将全部状态压入隐藏思维链（CoT）。满血旗舰推理模型在 `medium / high` 档位通常会消耗 `400–1,800` 思考 Token 并取得 `5/6–6/6`；被偷换为非推理模型或思考深度被暗中钳制为 `none / minimal` 时准确率通常会跌至 `<= 2/6`。
  - **防工具作弊与外部手动评分**：后台自动检测当前会话 `.jsonl` 中的校验码数字行（不保存任何自然语言文本）；若该轮调用过 Python / PowerShell 等本地工具代算，立即拦截并标记 **`工具代算 · 盲测无效`**。若在 ChatGPT 网页端测试，可直接将单行数字粘贴至手动评分框核验。
- **反代协议验真（仅限 `~/.codex/config.toml` 自定义 `https://` API-Key 反代，`[探针实证]`）**：
  - **触发边界**：仅当 `provider != "openai"` 且 `requires_openai_auth != true` 并配置了 `https://` `base_url` 时开放；仅在点击按钮时于内存解析该反代段落的鉴权头或环境变量，不落盘、不重定向（`AllowAutoRedirect = false`）。
  - **两轮 `< $0.005` 流式探针**：内置 **`1,152` Token 静态校准前缀**（跨过 OpenAI `1,024` Token 前缀缓存门槛）与 `prompt_cache_key`。**Turn 1** 核验 `resp_` 原生前缀、真实 `response.model`、`response.service_tier` 是否把 `Fast` 降为 `default` 及 `encrypted_content` 返回；**Turn 2**（间隔 `600ms`）将 Turn 1 的 `encrypted_content` 原样回传，实测多步加密推理块往返兼容性与 `cached_tokens` 前缀缓存粘性，并将实测有效档位同步至费用折算器。

</details>

<details>
<summary>分段测速拆解（为何主表显示 56.8 tok/s，悬停却显示 108.3 tok/s？）与费用折算说明</summary>

- **三种速度口径各司其职**：以 `docs/screenshots/speed-hover.png` 中的步骤为例，请求发出后 `0.95s` 收到首个响应事件（首响 `TTFE`），中间 `4.00s` 用于内部思考（产出 `160` 思考 Token），`4.95s` 开始流式输出可见正文（首字 `TTFT`），并在 `7.40s` 完成全部输出（产出 `260` 正文 Token，合计总输出 `420` Token）：
  - **本步均速（`420 ÷ 7.40 ≈ 56.8 tok/s`）**：包含排队等待、思考与正文全过程，统一用于悬浮胶囊速度槽、明细表主列及排序。
  - **思考速率（`160 ÷ 4.00 = 40.0 tok/s`）**：基于本机 `Reasoning` 事件起止跨度计算，单独衡量思考阶段算力。
  - **正文流速（`260 ÷ 2.40 ≈ 108.3 tok/s`）**：基于本机 `AgentMessage` 流式跨度计算，衡量纯吐字吞吐率。
- **首响（TTFE）与首字（TTFT）**：首响已自动扣除上一步本地工具执行耗时与子代理通信等待时间，不会把本地工具运行耗时误算进模型响应延迟；无可见正文的纯工具/纯思考步骤在明细中明确标注「工具」或「思考」。
- **去重计量与 API 等值费用口径**：Token 用量按 `response_id` 严格去重，优先采用 `token_usage_record` 并自动排除 Codex 内部 `raw_response_completed` 自动审查记录。美元金额基于内置 OpenAI 官方公开 API 阶梯单价估算（支持缓存折扣、Fast 倍率、`>272k` 长上下文阶梯与自定义覆盖）；官方订阅会话展示的是同等 Token 消耗的 API 等值参考，不代表订阅额度扣减比例。

</details>

---

## 数据边界与隐私承诺

GPT Pulse 严格遵循 **100% 本地只读、最小权限** 原则：

- **仅只读解析本机 Codex 会话元数据**：读取 `~/.codex/sessions/**/*.jsonl`、`~/.codex/archived_sessions/**/*.jsonl` 与 `session_index.jsonl`（支持 `CODEX_HOME` 重定位），仅提取 `session_meta`、`turn_context`、`response_item` 元数据与 `encrypted_content` 字节长度、`token_usage_record`、`event_msg` 计时/额度快照及 `compacted` 标记；盲测监听仅通过正则提取单行纯数字校验码与整数答案，**绝不存储任何自然语言提问或回答正文**。
- **仅只读识别服务商配置**：读取 `~/.codex/config.toml` 中的 `[model_providers.<id>]` 段落以区分官方直连与第三方反代；仅在用户主动点击「反代协议验真」时于内存中临时读取该自定义反代的 `https://` `base_url` 与关联鉴权配置，不落盘、不外传。
- **零个人账号凭据触碰**：**绝不读取** `~/.codex/auth.json` 或 macOS Keychain 中的个人账号 OAuth 凭据。
- **零遥测与全链路校验更新**：不包含任何后台遥测上报；可选的 GitHub Releases 版本更新检查在未配置目标仓库或手动关闭时完全静默，启用时强制执行 HTTPS、语义化版本、文件名白名单与 [`release-manifest.json`](release-manifest.json) / [`macos/GPTPulse/release.json`](macos/GPTPulse/release.json) 64 位 SHA-256 哈希核验。

---

## 本地开发

### Windows 从源码测试与编译

Windows 版直接调用系统内置 `.NET Framework 4.8` 的 `csc.exe` 编译，**零第三方 NuGet 包依赖**（详见 [Windows 从源码构建和验证](windows/README.md#从源码构建和验证)）：

```powershell
cd windows\Pulse

# 运行隔离环境离线单元测试（解析器、五档健康规则、盲测防作弊、反代探针 Mock 与跟随/更新器测试）
.\test.ps1

# 编译生成干净的 ChatGPTPulse.exe 与 PulseWatch.exe
.\build.ps1
```

### macOS 从源码测试与打包校验

macOS 版采用 Swift Package Manager 与原生 SwiftUI 构建（详见 [macOS 构建与安装说明](macos/GPTPulse/README.md)）：

```bash
# 运行离线 Swift 单元测试并构建签名校验 dist/GPTPulse.app（不修改本机登录项或真实配置）
bash macos/GPTPulse/scripts/verify.sh
```

### 开源净室导出脚本

若你 Fork 本仓库后希望生成一份**零历史提交包袱、自动替换仓库地址并通过全量敏感特征扫描**的干净单提交 Git 仓库，可在 Windows PowerShell 5.1+ 中运行内置的 [`scripts/export-github-clean.ps1`](scripts/export-github-clean.ps1)：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\export-github-clean.ps1 `
  -OutDir "C:\dev\gpt-pulse-clean" `
  -GitHubRepo "<owner>/<repo>"
```

脚本会自动复制干净源码与脱敏演示截图（附加 `-IncludeBinaries` 可同步重编译带目标仓库配置的发行二进制并刷新 `release-manifest.json` SHA-256 摘要）、将目标 `<owner>/<repo>` 写入文档与更新器默认配置、执行文本与二进制/PNG 元数据全量敏感特征扫描，并在输出目录初始化全新的 `main` 分支单提交仓库。

---

## 致谢

- **[Antigravity Usage Monitor](https://github.com/yuhuan-dev/antigravity-usage-monitor)**（作者：[@yuhuan-dev](https://github.com/yuhuan-dev)）：GPT Pulse 的诞生直接源于日常重度使用 Antigravity Usage Monitor 的美好体验，本项目的悬浮监测胶囊形态、四标签面板交互布局以及「纯本地、零冗余依赖」的工程理念均致敬自该项目。再次向 [@yuhuan-dev](https://github.com/yuhuan-dev) 致以诚挚感谢！

---

## 参与贡献与开源协议

欢迎提交 Issue 反馈问题、分享新型反代降级样本特征，或提交 Pull Request 改进代码。提交 PR 前请确保对应平台的离线回归测试（Windows `windows\Pulse\test.ps1` 或 macOS `bash macos/GPTPulse/scripts/verify.sh`）全部通过。

本项目基于 [MIT License](LICENSE) 开源 · 版本历史请参见 [更新日志 (CHANGELOG.md)](CHANGELOG.md)。

## Star 趋势

<a href="https://www.star-history.com/#a64307410/gpt-pulse&Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=a64307410/gpt-pulse&type=Date&theme=dark" />
    <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=a64307410/gpt-pulse&type=Date" />
    <img alt="Star History Chart" src="https://api.star-history.com/svg?repos=a64307410/gpt-pulse&type=Date" />
  </picture>
</a>
