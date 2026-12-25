using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Pulse
{
    public static class EvidenceTag
    {
        public const string LogProof = "[日志实证]";
        public const string ProbeProof = "[探针实证]";
        public const string Statistical = "[统计推断]";
    }

    public sealed class StepWarning
    {
        public string Code = "";
        public string Label = "";
        public string Detail = "";
        public string Evidence = EvidenceTag.Statistical;
        public int Severity = 1;
    }

    public sealed class StepProtocolInfo
    {
        public string StepKey = "", ThreadId = "", TurnId = "", ResponseId = "", Status = "completed", Provider = "";
        public bool CustomProvider, ModelMismatch, RecentProbeVerified, ContextCompacted, NonResponsesId;
        public string PlanType = "", RequestedModel = "", ResponseModel = "", RequestedEffort = "";
        public string ClientTier = "", EffectiveTier = "", ReportedTier = "";
        public string Verdict = "unknown", VerdictLabel = "本机记录", Health = "未判定", SubKind = "", EvidenceKind = "";
        public int Level; // 0 = Healthy/Unscored, 1 = Anomaly, 2 = Crippled, 3 = HardDegraded
        public int Bucket; // 0 = 未判定, 1 = 满血, 2 = 单步异动, 3 = 残血, 4 = 硬降智

        public int InputTokens, CachedTokens, OutputTokens, ReasoningTokens, EncryptedReasoningBytes;
        public long TurnReasoningTokens;
        public int TurnEncryptedBytes;
        public long InputDeltaFromPrev;
        public bool HasPrevStep, SameTurnAsPrev, IdleGapExpired, SlowText, SlowReasoning;
        public int RecentAbnormalSteps, RecentWindowSteps;

        public double? LocalFirstRespMs, LocalFirstBaselineMs, FirstMessageMs;
        public double? StreamTokPerSec, ReasoningTokPerSec, StreamP10;
        public double? PrimaryUsedPct, CacheHitPct, PrevCacheHitPct;
        public long? ThinkingMs, StreamSpanMs;
        public int? StreamTokenCount;
        public StepWarning[] Warnings = new StepWarning[0];

        public bool HasAlert
        {
            get { return Level >= 1; }
        }

        public string WindowRatio
        {
            get
            {
                return RecentWindowSteps >= 2 && RecentAbnormalSteps > 0 && RecentAbnormalSteps <= RecentWindowSteps
                    ? " " + RecentAbnormalSteps + "/" + RecentWindowSteps
                    : "";
            }
        }

        public string ColorHex
        {
            get
            {
                if (Level == 3) return "#FF6375";
                if (Level == 2) return "#FF903F";
                if (Level == 1) return "#F9BF51";
                if (Bucket == 1 || Verdict == "healthy") return "#1DC270";
                return Status == "failed" ? "#FF647C" : "#A5A9B5";
            }
        }

        public string TierBadge
        {
            get
            {
                string req = NormalizeTierShort(ClientTier);
                string eff = NormalizeTierShort(!String.IsNullOrEmpty(ReportedTier) ? ReportedTier : EffectiveTier);
                if ((req == "Fast" || req == "Ultrafast") && eff == "Std") return req + "→Std";
                if (!String.IsNullOrEmpty(eff)) return eff;
                return req;
            }
        }

        static string NormalizeTierShort(string raw)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case "priority":
                case "fast": return "Fast";
                case "ultrafast": return "Ultrafast";
                case "default":
                case "standard": return "Std";
                case "flex":
                case "batch": return "Flex";
                default: return "";
            }
        }

        public string CapsuleText
        {
            get
            {
                if (Status == "failed") return "调用失败";
                if (Status == "incomplete" || Status == "cancelled") return "未完整返回";
                if (Level == 3)
                {
                    if (!String.IsNullOrEmpty(SubKind))
                        return SubKind.StartsWith("硬降智", StringComparison.Ordinal) ? SubKind : ("硬降智 · " + SubKind);
                    return "硬降智";
                }
                if (Level == 2)
                {
                    if (SubKind == "记忆残血") return "记忆残血";
                    if (SubKind == "缓存失锁") return "缓存失锁";
                    if (SubKind == "思考缩水") return "思考缩水";
                    return "算力残血" + WindowRatio;
                }
                if (Level == 1)
                {
                    if (!String.IsNullOrEmpty(SubKind)) return SubKind;
                    return Warnings != null && Warnings.Length > 0 ? Warnings[0].Label : "单步异动";
                }
                if (Bucket == 1 || Verdict == "healthy")
                    return RecentProbeVerified ? "满血 · 已验真" : "满血";
                return "本机记录";
            }
        }

        public string BadgeShort
        {
            get { return CapsuleText; }
        }

        public string ShortTag
        {
            get
            {
                if (!String.IsNullOrEmpty(EvidenceKind))
                    return EvidenceKind.Trim('[', ']');
                return "本机取证";
            }
        }

        public string FriendlyTierText
        {
            get
            {
                string req = NormalizeTierShort(ClientTier);
                string rep = NormalizeTierShort(!String.IsNullOrEmpty(ReportedTier) ? ReportedTier : EffectiveTier);
                string tierPart;
                if ((req == "Fast" || req == "Ultrafast") && rep == "Std")
                    tierPart = "请求 " + req + " → 实测 Std（探针核实）";
                else if (!String.IsNullOrEmpty(rep) && RecentProbeVerified)
                    tierPart = "实测 " + rep + "（探针核实）";
                else if (!String.IsNullOrEmpty(req))
                    tierPart = "请求 " + req;
                else
                    tierPart = "默认档";
                if (!String.IsNullOrEmpty(RequestedEffort))
                    tierPart += " · 思考强度 " + RequestedEffort;
                return tierPart;
            }
        }

        public string TableCellText
        {
            get
            {
                if (HasAlert) return CapsuleText;
                var tags = new List<string>();
                tags.Add(CapsuleText);
                if (!String.IsNullOrEmpty(PlanType)) tags.Add(PlanType.ToUpperInvariant());
                string tb = TierBadge;
                if (!String.IsNullOrEmpty(tb)) tags.Add(tb);
                if (!String.IsNullOrEmpty(RequestedEffort)) tags.Add(RequestedEffort);
                return String.Join(" · ", tags);
            }
        }

        public string ExplainHeadlineBadge
        {
            get
            {
                if (Status == "failed") return "调用失败";
                if (Level >= 1) return CapsuleText;
                if (Bucket == 1 || Verdict == "healthy")
                    return RecentProbeVerified ? "满血 · 探针已验真" : "满血正常";
                return "本机基础记录";
            }
        }

        public string ExplainHeadlineConclusion
        {
            get
            {
                if (Status == "failed")
                    return "本次请求未正常完成，无法评估模型健康状态。";
                if (Status != "completed")
                    return "本步尚未完整结束，暂不下定性结论。";
                if (Level == 3)
                {
                    if (SubKind == "模型失配" || ModelMismatch)
                        return "检测到请求模型与实际响应模型不一致，上游可能将请求路由到了低规格模型。";
                    if (SubKind == "伪造Responses")
                        return "响应 ID 非原生 /v1/responses (resp_) 且推理密文为 0 B，上游疑似通过无状态 ChatCompletions 转译并丢弃多步思考状态。";
                    if (SubKind == "密文剥离")
                        return "连续多步计费输出了思考 Token 但日志未见 encrypted_content 推理密文块，前文推理记忆无法跨步回传。";
                    if (SubKind == "验真未通过")
                        return "主动验真探针未通过，实测推理准确率、思考深度或协议回传不符合目标模型基线。";
                    return "连续多轮高强度请求全程 0 思考 Token、0 B 推理密文，推理能力疑似被静默降级或替换。";
                }
                if (Level == 2)
                {
                    if (SubKind == "记忆残血")
                        return "未执行本地上下文压缩 (/compact)，但输入上下文或加密推理连续性发生异常缩水，前文推理链疑似被上游截断或切号丢弃。";
                    if (SubKind == "缓存失锁")
                        return "6 分钟活跃窗口内连续多步前缀缓存命中率崩塌，上游疑似多账号轮询切号或未透传 prompt_cache_key。";
                    if (SubKind == "思考缩水")
                        return "主动盲测得分或思考 Token 低于当前思考强度预期，建议复测或执行协议验真。";
                    return "协议与密文结构正常（模型未硬降智），但近 " + Math.Max(2, RecentWindowSteps) + " 个可比步骤中有 " +
                        Math.Max(2, RecentAbnormalSteps) + " 步生成速率或首响排队持续劣化。";
                }
                if (Level == 1)
                {
                    if (SubKind == "上下文已压缩")
                        return "本步前检测到本机 Codex 主动上下文压缩 (/compact)，输入与缓存变化属客户端正常行为。";
                    if (SubKind == "Fast 档位被过滤")
                        return "协议探针实测上游将请求的 Fast (priority) 降为标准档 (default) 执行，模型本身未降智。";
                    return "单步指标波动（" + CapsuleText + "），尚未达到连续残血或硬降智阈值。";
                }
                if (Bucket == 1 || Verdict == "healthy")
                {
                    if (RecentProbeVerified)
                        return "本机日志取证与主动探针双重核验通过：模型家族、推理密文与分段吞吐均处于健康基线。";
                    return "本机日志取证正常；未执行探针时，服务档位与隐藏思考强度为客户端请求值。";
                }
                return "本步缺少分段计时与推理密文证据（如极短工具探测步），仅计入全部步骤，不作健康定性。";
            }
        }

        public List<KeyValuePair<string, string>> BuildFocusHighlights()
        {
            var list = new List<KeyValuePair<string, string>>();
            if (Warnings == null || Warnings.Length == 0) return list;
            foreach (var w in Warnings)
            {
                string tag = String.IsNullOrEmpty(w.Evidence) ? EvidenceTag.Statistical : w.Evidence;
                list.Add(new KeyValuePair<string, string>(tag + " " + w.Label, w.Detail));
            }
            return list;
        }

        public static string FormatBytesShort(int bytes)
        {
            if (bytes <= 0) return "0 B";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " kB";
            return bytes.ToString("N0", CultureInfo.InvariantCulture) + " B";
        }

        static string RateCell(double? value)
        {
            return value > 0 ? value.Value.ToString("0.0", CultureInfo.InvariantCulture) : "—";
        }

        public string FormatTooltip()
        {
            var lines = new List<string>();
            lines.Add((CustomProvider ? ("第三方反代 (" + Provider + ")") : "官方订阅直连") + " · " + ExplainHeadlineBadge);
            lines.Add(ExplainHeadlineConclusion);
            if (!String.IsNullOrEmpty(RequestedModel) && !String.IsNullOrEmpty(ResponseModel) &&
                !String.Equals(RequestedModel, ResponseModel, StringComparison.OrdinalIgnoreCase))
            {
                lines.Add("模型核对  " + RequestedModel + " → " + ResponseModel);
            }
            if (!String.IsNullOrEmpty(PlanType))
                lines.Add("订阅标记  " + PlanType.ToUpperInvariant() +
                    (PrimaryUsedPct.HasValue ? (" · 窗口额度已用 " + PrimaryUsedPct.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%") : ""));
            lines.Add("档位设置  " + FriendlyTierText);
            lines.Add("推理密文  思考 " + ReasoningTokens.ToString("N0", CultureInfo.InvariantCulture) + " tok · 密文 " + FormatBytesShort(EncryptedReasoningBytes));
            if (CacheHitPct.HasValue)
            {
                string cLine = "前缀缓存  " + CacheHitPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%";
                if (PrevCacheHitPct.HasValue)
                    cLine = "前缀缓存  " + PrevCacheHitPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "% → " + CacheHitPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%";
                lines.Add(cLine);
            }
            if (LocalFirstRespMs > 0)
                lines.Add("本机首响  " + (LocalFirstRespMs.Value / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " 秒");
            if (ReasoningTokPerSec > 0)
                lines.Add("思考速率  " + RateCell(ReasoningTokPerSec) + " tok/s");
            if (StreamTokPerSec > 0)
                lines.Add("正文流速  " + RateCell(StreamTokPerSec) + " tok/s");
            foreach (var item in BuildFocusHighlights())
                lines.Add("• " + item.Key + "：" + item.Value);
            return String.Join("\n", lines);
        }
    }
}
