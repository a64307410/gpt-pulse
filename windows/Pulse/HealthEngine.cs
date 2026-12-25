using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pulse
{
    public static class ModelCapabilities
    {
        static readonly Regex TrailingDateRegex = new Regex(@"-(?:20\d{6}|20\d{2}-\d{2}-\d{2}|20\d{2}-\d{2})$", RegexOptions.CultureInvariant);

        public static string CanonicalFamily(string rawModel)
        {
            if (String.IsNullOrWhiteSpace(rawModel)) return "";
            string m = rawModel.Trim().ToLowerInvariant();
            if (m == "未知") return "";
            int slash = m.LastIndexOf('/');
            if (slash >= 0) m = slash + 1 < m.Length ? m.Substring(slash + 1) : "";
            if (m.Length == 0 || m == "未知") return "";
            m = m.Replace('_', '-');
            m = TrailingDateRegex.Replace(m, "");
            return m;
        }

        public static bool IsReasoningCapable(string rawModel)
        {
            string f = CanonicalFamily(rawModel);
            if (String.IsNullOrEmpty(f)) return false;
            return f.StartsWith("gpt-6", StringComparison.Ordinal)
                || f.StartsWith("gpt-5", StringComparison.Ordinal)
                || f.StartsWith("codex", StringComparison.Ordinal)
                || f.StartsWith("o1", StringComparison.Ordinal)
                || f.StartsWith("o3", StringComparison.Ordinal)
                || f.StartsWith("o4", StringComparison.Ordinal);
        }

        public static bool IsMediumOrHigherEffort(string effort)
        {
            string e = (effort ?? "").Trim().ToLowerInvariant();
            return e == "medium" || e == "high" || e == "xhigh" || e == "ultra";
        }

        public static bool IsHighOrHigherEffort(string effort)
        {
            string e = (effort ?? "").Trim().ToLowerInvariant();
            return e == "high" || e == "xhigh" || e == "ultra";
        }

        public static bool IsFastTier(string tier)
        {
            string t = (tier ?? "").Trim().ToLowerInvariant();
            return t == "priority" || t == "fast" || t == "ultrafast";
        }

        public static bool IsStandardTier(string tier)
        {
            string t = (tier ?? "").Trim().ToLowerInvariant();
            return t == "default" || t == "standard";
        }
    }

    public sealed class ActiveProbeVerdict
    {
        public string Kind = ""; // "blind" | "wire"
        public string Provider = "";
        public string ModelFamily = "";
        public string ThreadId = "";
        public string ResponseId = "";
        public int Level; // 0 = Pass, 1 = Anomaly (tier_filtered), 2 = Crippled, 3 = HardDegraded
        public string SubKind = "";
        public string Label = "";
        public string Detail = "";
        public string VerifiedServiceTier = "";
        public bool ModelMismatch;
        public DateTime RecordedAtUtc = DateTime.UtcNow;
    }

    public sealed class HealthEngine
    {
        readonly object gate = new object();
        readonly Dictionary<string, ActiveProbeVerdict> blindByResponse = new Dictionary<string, ActiveProbeVerdict>(StringComparer.Ordinal);
        readonly Dictionary<string, ActiveProbeVerdict> blindByScope = new Dictionary<string, ActiveProbeVerdict>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, ActiveProbeVerdict> wireByProviderModel = new Dictionary<string, ActiveProbeVerdict>(StringComparer.OrdinalIgnoreCase);
        long versionCounter = 1;

        public long Version
        {
            get { lock (gate) return versionCounter; }
        }

        static string ScopeKey(string threadId, string provider, string modelFamily)
        {
            return (threadId ?? "") + "|" + (provider ?? "").Trim().ToLowerInvariant() + "|" + (modelFamily ?? "");
        }

        static string WireKey(string provider, string modelFamily)
        {
            return (provider ?? "").Trim().ToLowerInvariant() + "|" + (modelFamily ?? "");
        }

        public void RecordBlindProbeVerdict(ActiveProbeVerdict verdict)
        {
            if (verdict == null) return;
            verdict.Kind = "blind";
            string family = ModelCapabilities.CanonicalFamily(verdict.ModelFamily);
            verdict.ModelFamily = family;
            lock (gate)
            {
                if (!String.IsNullOrEmpty(verdict.ResponseId))
                    blindByResponse[verdict.ResponseId] = verdict;
                if (!String.IsNullOrEmpty(verdict.ThreadId))
                    blindByScope[ScopeKey(verdict.ThreadId, verdict.Provider, family)] = verdict;
                versionCounter++;
            }
        }

        public void RecordWireProbeVerdict(ActiveProbeVerdict verdict)
        {
            if (verdict == null) return;
            verdict.Kind = "wire";
            string family = ModelCapabilities.CanonicalFamily(verdict.ModelFamily);
            verdict.ModelFamily = family;
            lock (gate)
            {
                wireByProviderModel[WireKey(verdict.Provider, family)] = verdict;
                wireByProviderModel[WireKey(verdict.Provider, "*")] = verdict;
                versionCounter++;
            }
        }

        public void ClearVerdicts()
        {
            lock (gate)
            {
                blindByResponse.Clear();
                blindByScope.Clear();
                wireByProviderModel.Clear();
                versionCounter++;
            }
        }

        public string GetVerifiedWireTier(string provider, string rawModel)
        {
            if (String.IsNullOrWhiteSpace(provider)) return "";
            string family = ModelCapabilities.CanonicalFamily(rawModel);
            lock (gate)
            {
                ActiveProbeVerdict v;
                if (!String.IsNullOrEmpty(family) && wireByProviderModel.TryGetValue(WireKey(provider, family), out v) &&
                    !String.IsNullOrEmpty(v.VerifiedServiceTier))
                    return v.VerifiedServiceTier;
                if (wireByProviderModel.TryGetValue(WireKey(provider, "*"), out v) &&
                    !String.IsNullOrEmpty(v.VerifiedServiceTier))
                    return v.VerifiedServiceTier;
                return "";
            }
        }

        ActiveProbeVerdict LookupProbeForStep(Call c, string family)
        {
            if (c == null) return null;
            lock (gate)
            {
                ActiveProbeVerdict blind = null;
                if (!String.IsNullOrEmpty(c.ResponseId))
                    blindByResponse.TryGetValue(c.ResponseId, out blind);
                if (blind == null && !String.IsNullOrEmpty(c.ThreadId))
                    blindByScope.TryGetValue(ScopeKey(c.ThreadId, c.Provider, family), out blind);

                ActiveProbeVerdict wire = null;
                if (!String.IsNullOrEmpty(c.Provider))
                {
                    if (!String.IsNullOrEmpty(family))
                        wireByProviderModel.TryGetValue(WireKey(c.Provider, family), out wire);
                    if (wire == null)
                        wireByProviderModel.TryGetValue(WireKey(c.Provider, "*"), out wire);
                }

                if (blind != null && wire != null)
                    return blind.Level >= wire.Level ? blind : wire;
                return blind ?? wire;
            }
        }

        sealed class TurnRollup
        {
            public long MaxInput;
            public long TotalOutput;
            public long TotalReasoning;
            public int TotalEncryptedBytes;
            public int LastCallIndex = -1;
        }

        sealed class ScopeState
        {
            public Call PrevCall;
            public double? PrevCachePct;
            public double MaxCachePct;
            public int PriorEncryptedSteps;
            public int MissingEncryptedStreak;
            public int ZeroReasoningTurnStreak;
            public int SameTurnZeroCacheStreak;
            public int PostPeakLowCacheStreak;
            public int GeneralLowCacheStreak;
        }

        sealed class SpeedScopeState
        {
            public readonly List<double> StreamRates = new List<double>();
            public readonly List<double> FirstMs = new List<double>();
            public readonly List<bool> RecentSlow = new List<bool>();
            public int SevereStallStreak;

            public static void AddSorted(List<double> samples, double value)
            {
                int index = samples.BinarySearch(value);
                samples.Insert(index < 0 ? ~index : index, value);
            }
        }

        static long SaturatingAdd(long a, long b)
        {
            if (b <= 0) return a;
            return a > Int64.MaxValue - b ? Int64.MaxValue : a + b;
        }

        static int SaturatingAddInt(int a, int b)
        {
            if (b <= 0) return a;
            return a > Int32.MaxValue - b ? Int32.MaxValue : a + b;
        }

        public static StepProtocolInfo[] EvaluateCalls(Call[] calls)
        {
            return new HealthEngine().Evaluate(calls);
        }

        public StepProtocolInfo[] Evaluate(Call[] calls)
        {
            if (calls == null || calls.Length == 0) return new StepProtocolInfo[0];
            var results = new StepProtocolInfo[calls.Length];

            // Precompute per-turn rollups so turn-scoped H2 never false-positives on mid-turn tool steps.
            var turnRollups = new Dictionary<string, TurnRollup>(StringComparer.Ordinal);
            for (int i = 0; i < calls.Length; i++)
            {
                var c = calls[i];
                if (c == null) continue;
                string effRequestedModel = !String.IsNullOrEmpty(c.RequestedModel) ? c.RequestedModel : (c.Model ?? "");
                string reqFamily = ModelCapabilities.CanonicalFamily(effRequestedModel);
                string respFamily = ModelCapabilities.CanonicalFamily(c.ResponseModel);
                string primaryFamily = !String.IsNullOrEmpty(reqFamily) ? reqFamily : respFamily;
                string turnKey = String.IsNullOrEmpty(c.Turn)
                    ? ("single|" + i)
                    : (ScopeKey(c.ThreadId, c.Provider, primaryFamily) + "|turn|" + c.Turn);
                TurnRollup tr;
                if (!turnRollups.TryGetValue(turnKey, out tr))
                    turnRollups[turnKey] = tr = new TurnRollup();
                if (c.Input > tr.MaxInput) tr.MaxInput = c.Input;
                tr.TotalOutput = SaturatingAdd(tr.TotalOutput, Math.Max(0L, c.Output));
                tr.TotalReasoning = SaturatingAdd(tr.TotalReasoning, Math.Max(0L, c.Reasoning));
                if (c.TurnReasoningTokens > tr.TotalReasoning) tr.TotalReasoning = c.TurnReasoningTokens;
                tr.TotalEncryptedBytes = SaturatingAddInt(tr.TotalEncryptedBytes, Math.Max(0, c.EncryptedReasoningBytes));
                if (c.TurnEncryptedReasoningBytes > tr.TotalEncryptedBytes) tr.TotalEncryptedBytes = c.TurnEncryptedReasoningBytes;
                tr.LastCallIndex = i;
            }

            var scopes = new Dictionary<string, ScopeState>(StringComparer.OrdinalIgnoreCase);
            var speedScopes = new Dictionary<string, SpeedScopeState>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < calls.Length; i++)
            {
                var c = calls[i];
                if (c == null) continue;

                string effRequestedModel = !String.IsNullOrEmpty(c.RequestedModel) ? c.RequestedModel : (c.Model ?? "");
                string reqFamily = ModelCapabilities.CanonicalFamily(effRequestedModel);
                string respFamily = ModelCapabilities.CanonicalFamily(c.ResponseModel);
                string primaryFamily = !String.IsNullOrEmpty(reqFamily) ? reqFamily : respFamily;

                string scopeKey = ScopeKey(c.ThreadId, c.Provider, primaryFamily);
                ScopeState scope;
                if (!scopes.TryGetValue(scopeKey, out scope))
                    scopes[scopeKey] = scope = new ScopeState();

                string turnKey = String.IsNullOrEmpty(c.Turn)
                    ? ("single|" + i)
                    : (scopeKey + "|turn|" + c.Turn);
                TurnRollup turnRollup;
                if (!turnRollups.TryGetValue(turnKey, out turnRollup))
                {
                    turnRollup = new TurnRollup
                    {
                        MaxInput = c.Input,
                        TotalOutput = Math.Max(0L, c.Output),
                        TotalReasoning = Math.Max(Math.Max(0L, c.Reasoning), c.TurnReasoningTokens),
                        TotalEncryptedBytes = Math.Max(Math.Max(0, c.EncryptedReasoningBytes), c.TurnEncryptedReasoningBytes),
                        LastCallIndex = i
                    };
                }

                ActiveProbeVerdict probe = LookupProbeForStep(c, primaryFamily);
                string wireTier = GetVerifiedWireTier(c.Provider, !String.IsNullOrEmpty(reqFamily) ? effRequestedModel : c.ResponseModel);
                string clientTier = (c.ServiceTier ?? "").Trim().ToLowerInvariant();
                string reportedTier = !String.IsNullOrEmpty(c.ReportedServiceTier) ? c.ReportedServiceTier.Trim().ToLowerInvariant() : wireTier;
                bool requestedFast = ModelCapabilities.IsFastTier(clientTier);
                bool tierFilteredToStd = requestedFast && ModelCapabilities.IsStandardTier(reportedTier);
                bool effectiveFast = requestedFast && !tierFilteredToStd;
                string effectiveTierKey = effectiveFast ? "priority" : (String.IsNullOrEmpty(clientTier) ? "default" : (tierFilteredToStd ? "default" : clientTier));

                string speedKey = scopeKey + "|tier|" + effectiveTierKey;
                SpeedScopeState speedScope;
                if (!speedScopes.TryGetValue(speedKey, out speedScope))
                    speedScopes[speedKey] = speedScope = new SpeedScopeState();

                var warnings = new List<StepWarning>();
                bool reasoningCapable = ModelCapabilities.IsReasoningCapable(effRequestedModel) ||
                    (String.IsNullOrEmpty(reqFamily) && ModelCapabilities.IsReasoningCapable(c.ResponseModel));

                // --- H1: Response Model Mismatch ([日志实证]) ---
                bool h1Mismatch = !String.IsNullOrEmpty(reqFamily) && !String.IsNullOrEmpty(respFamily) && reqFamily != respFamily;
                if (h1Mismatch)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "model_mismatch",
                        Label = "模型失配",
                        Detail = "请求 " + c.RequestedModel + " → 响应 " + c.ResponseModel,
                        Evidence = EvidenceTag.LogProof,
                        Severity = 3
                    });
                }

                // --- H3: Fake / Stateless Responses Proxy & Stripped Ciphertext ([日志实证]) ---
                bool nonRespId = !String.IsNullOrWhiteSpace(c.ResponseId) &&
                    !c.ResponseId.StartsWith("resp_", StringComparison.OrdinalIgnoreCase);
                bool h3FakeResponses = nonRespId && reasoningCapable && c.EncryptedReasoningBytes == 0 &&
                    (c.Reasoning > 0 || ModelCapabilities.IsMediumOrHigherEffort(c.Effort));
                if (h3FakeResponses)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "stateless_proxy",
                        Label = "伪造Responses",
                        Detail = "响应 ID (" + ShortId(c.ResponseId) + ") 非原生 resp_ 前缀，且推理密文为 0 B",
                        Evidence = EvidenceTag.LogProof,
                        Severity = 3
                    });
                }

                bool h3MissingEncStep = !h3FakeResponses && c.SawResponseItems && reasoningCapable &&
                    String.IsNullOrEmpty(c.IncompleteReason) && c.EncryptedReasoningBytes == 0 &&
                    (c.Reasoning >= 96 || (c.Reasoning >= 64 && c.Output > c.Reasoning));
                bool h3EscalatedCipherStrip = false;
                bool m2CipherLoss = false;
                bool l1SingleMissingEnc = false;

                if (c.EncryptedReasoningBytes > 0)
                {
                    scope.MissingEncryptedStreak = 0;
                }
                else if (h3MissingEncStep)
                {
                    scope.MissingEncryptedStreak++;
                    if (scope.MissingEncryptedStreak >= 2)
                    {
                        h3EscalatedCipherStrip = true;
                        warnings.Add(new StepWarning
                        {
                            Code = "encrypted_stripped",
                            Label = "密文剥离",
                            Detail = "连续 " + scope.MissingEncryptedStreak + " 步输出思考 Token (" + c.Reasoning + " tok) 但 encrypted_content 为 0 B",
                            Evidence = EvidenceTag.LogProof,
                            Severity = 3
                        });
                    }
                    else if (scope.PriorEncryptedSteps > 0 && !c.ContextCompacted)
                    {
                        m2CipherLoss = true;
                        warnings.Add(new StepWarning
                        {
                            Code = "reasoning_continuity_broken",
                            Label = "密文连续性中断",
                            Detail = "会话前序步骤已有推理密文，本步思考 " + c.Reasoning + " tok 却丢失 encrypted_content (0 B)",
                            Evidence = EvidenceTag.LogProof,
                            Severity = 2
                        });
                    }
                    else
                    {
                        l1SingleMissingEnc = true;
                        warnings.Add(new StepWarning
                        {
                            Code = "single_missing_encrypted",
                            Label = "未见加密推理块",
                            Detail = "本步计费思考 " + c.Reasoning + " tok，但未见 encrypted_content 密文块（1/2 观察步）",
                            Evidence = EvidenceTag.LogProof,
                            Severity = 1
                        });
                    }
                }

                // --- H2: Turn-Scoped Zero-Reasoning Degradation ([统计推断]) ---
                bool isToolStep = c.SawToolCall || c.FirstResponseFromTool || c.FirstLabel == "工具";
                bool isTurnFinalNonTool = turnRollup.LastCallIndex == i && !isToolStep && String.IsNullOrEmpty(c.IncompleteReason);
                bool eligibleH2Turn = isTurnFinalNonTool && reasoningCapable &&
                    ModelCapabilities.IsMediumOrHigherEffort(c.Effort) &&
                    turnRollup.MaxInput >= 1500 && turnRollup.TotalOutput >= 96;

                bool h2ZeroReasoningL3 = false;
                bool l1SingleZeroReasoning = false;
                if (eligibleH2Turn)
                {
                    if (turnRollup.TotalReasoning == 0 && turnRollup.TotalEncryptedBytes == 0)
                    {
                        scope.ZeroReasoningTurnStreak++;
                        if (scope.ZeroReasoningTurnStreak >= 2)
                        {
                            h2ZeroReasoningL3 = true;
                            warnings.Add(new StepWarning
                            {
                                Code = "reasoning_stripped",
                                Label = "零思考降级",
                                Detail = "连续 " + scope.ZeroReasoningTurnStreak + " 轮 " + c.Effort + " 强度请求全程 0 思考 Token、0 B 密文（本轮输出 " + turnRollup.TotalOutput + " tok）",
                                Evidence = EvidenceTag.Statistical,
                                Severity = 3
                            });
                        }
                        else
                        {
                            l1SingleZeroReasoning = true;
                            warnings.Add(new StepWarning
                            {
                                Code = "single_zero_reasoning",
                                Label = "单步零思考",
                                Detail = "本轮 " + c.Effort + " 强度请求全程 0 思考 Token、0 B 密文（1/2 观察轮）",
                                Evidence = EvidenceTag.Statistical,
                                Severity = 1
                            });
                        }
                    }
                    else
                    {
                        scope.ZeroReasoningTurnStreak = 0;
                    }
                }
                else if (turnRollup.LastCallIndex == i && (turnRollup.TotalReasoning > 0 || turnRollup.TotalEncryptedBytes > 0))
                {
                    scope.ZeroReasoningTurnStreak = 0;
                }

                // --- H4: Linked Active Probe Verdict ([探针实证]) ---
                bool h4ProbeFailed = false;
                bool probeCrippled = false;
                string probeSubKind = "";
                bool recentProbePass = false;
                if (probe != null)
                {
                    if (probe.Level == 3)
                    {
                        h4ProbeFailed = true;
                        probeSubKind = probe.ModelMismatch ? "模型失配" : "验真未通过";
                        warnings.Add(new StepWarning
                        {
                            Code = "probe_failed",
                            Label = String.IsNullOrEmpty(probe.Label) ? probeSubKind : probe.Label,
                            Detail = probe.Detail,
                            Evidence = EvidenceTag.ProbeProof,
                            Severity = 3
                        });
                    }
                    else if (probe.Level == 2)
                    {
                        probeCrippled = true;
                        probeSubKind = String.IsNullOrEmpty(probe.SubKind) ? "思考缩水" : probe.SubKind;
                        warnings.Add(new StepWarning
                        {
                            Code = "probe_warn",
                            Label = String.IsNullOrEmpty(probe.Label) ? probeSubKind : probe.Label,
                            Detail = probe.Detail,
                            Evidence = EvidenceTag.ProbeProof,
                            Severity = 2
                        });
                    }
                    else if (probe.Level == 0)
                    {
                        recentProbePass = true;
                    }
                }

                // --- Context Conservation & Cache Rules (M1, M2, C1) ---
                Call prev = scope.PrevCall;
                double? curCachePct = c.Input > 0 ? (double?)Math.Round(100.0 * c.Cached / c.Input, 1) : null;
                double? prevCachePct = scope.PrevCachePct;
                bool sameTurn = prev != null && !String.IsNullOrEmpty(c.Turn) && c.Turn == prev.Turn;
                long inputDelta = prev != null ? (c.Input - prev.Input) : 0L;
                bool idleExpired = prev != null && c.Time != DateTime.MinValue && prev.Time != DateTime.MinValue &&
                    (c.Time - prev.Time) > TimeSpan.FromMinutes(6);

                bool m1InputDrop = false;
                if (prev != null && !c.ContextCompacted)
                {
                    long drop = prev.Input - c.Input;
                    bool benignSubAgentFold = c.SawSubAgentActivity && curCachePct.HasValue && curCachePct.Value >= 95.0;
                    if (sameTurn && !benignSubAgentFold && prev.Input >= 4000 && drop >= Math.Max(256L, (long)(prev.Input * 0.02)) &&
                        (c.Cached < prev.Cached - 1024 || (curCachePct.HasValue && curCachePct.Value < 95.0)))
                    {
                        m1InputDrop = true;
                        warnings.Add(new StepWarning
                        {
                            Code = "uncompacted_input_drop",
                            Label = "同轮输入缩水",
                            Detail = String.Format(CultureInfo.InvariantCulture,
                                "未执行压缩但同轮输入从 {0:N0} 降至 {1:N0} (-{2:N0} tok)，缓存 {3:0.0}%",
                                prev.Input, c.Input, drop, curCachePct ?? 0.0),
                            Evidence = EvidenceTag.LogProof,
                            Severity = 2
                        });
                    }
                    else if (!sameTurn && !idleExpired && !c.SawSubAgentActivity && prev.Input >= 30000 && drop >= 500 &&
                        prevCachePct.HasValue && prevCachePct.Value >= 70.0 &&
                        curCachePct.HasValue && curCachePct.Value < 25.0)
                    {
                        m1InputDrop = true;
                        warnings.Add(new StepWarning
                        {
                            Code = "cross_turn_context_strip",
                            Label = "跨轮上下文剥离",
                            Detail = String.Format(CultureInfo.InvariantCulture,
                                "跨轮输入缩水 -{0:N0} tok 且前缀缓存从 {1:0.0}% 崩塌至 {2:0.0}%（疑似切号丢弃历史密文）",
                                drop, prevCachePct.Value, curCachePct.Value),
                            Evidence = EvidenceTag.LogProof,
                            Severity = 2
                        });
                    }
                }

                if (!m1InputDrop && !m2CipherLoss && prev != null && !c.ContextCompacted &&
                    scope.PriorEncryptedSteps > 0 && sameTurn && c.Input >= 12000 &&
                    prevCachePct.HasValue && prevCachePct.Value >= 65.0 &&
                    curCachePct.HasValue && curCachePct.Value < 25.0 &&
                    c.EncryptedReasoningBytes == 0 && reasoningCapable)
                {
                    m2CipherLoss = true;
                    warnings.Add(new StepWarning
                    {
                        Code = "reasoning_continuity_broken",
                        Label = "加密记忆断链",
                        Detail = String.Format(CultureInfo.InvariantCulture,
                            "同轮前缀缓存从 {0:0.0}% 跌至 {1:0.0}% 且本步推理密文为 0 B",
                            prevCachePct.Value, curCachePct.Value),
                        Evidence = EvidenceTag.Statistical,
                        Severity = 2
                    });
                }

                // C1: Sustained Prefix Cache Unlock with 6-Minute KV Cache Idle-TTL Guard
                bool c1CacheUnlocked = false;
                if (c.ContextCompacted || prev == null)
                {
                    scope.SameTurnZeroCacheStreak = 0;
                    scope.PostPeakLowCacheStreak = 0;
                    scope.GeneralLowCacheStreak = 0;
                }
                else if (idleExpired)
                {
                    // Natural 5-10 min server KV cache TTL expiry: reset prior streak so this step is at most L1.
                    scope.SameTurnZeroCacheStreak = (sameTurn && c.Input >= 4096 && c.Cached == 0) ? 1 : 0;
                    scope.PostPeakLowCacheStreak = (c.Input >= 16000 && curCachePct.HasValue && curCachePct.Value < 20.0 && scope.MaxCachePct >= 70.0) ? 1 : 0;
                    scope.GeneralLowCacheStreak = (c.Input >= 12000 && prev.Input >= 8000 && curCachePct.HasValue && curCachePct.Value < 20.0) ? 1 : 0;
                }
                else
                {
                    if (sameTurn && c.Input >= 4096 && c.Cached == 0)
                        scope.SameTurnZeroCacheStreak++;
                    else
                        scope.SameTurnZeroCacheStreak = 0;

                    if (c.Input >= 16000 && curCachePct.HasValue && curCachePct.Value < 20.0 && scope.MaxCachePct >= 70.0)
                        scope.PostPeakLowCacheStreak++;
                    else
                        scope.PostPeakLowCacheStreak = 0;

                    if (c.Input >= 12000 && prev.Input >= 8000 && curCachePct.HasValue && curCachePct.Value < 20.0)
                        scope.GeneralLowCacheStreak++;
                    else
                        scope.GeneralLowCacheStreak = 0;

                    if (scope.SameTurnZeroCacheStreak >= 2 || scope.PostPeakLowCacheStreak >= 2 || scope.GeneralLowCacheStreak >= 3)
                    {
                        c1CacheUnlocked = true;
                        int streak = Math.Max(scope.SameTurnZeroCacheStreak, Math.Max(scope.PostPeakLowCacheStreak, scope.GeneralLowCacheStreak));
                        warnings.Add(new StepWarning
                        {
                            Code = "cache_unlocked",
                            Label = "缓存失锁",
                            Detail = String.Format(CultureInfo.InvariantCulture,
                                "6 分钟活跃间隔内连续 {0} 步前缀缓存命中率异常（当前 {1:0.0}%，会话峰值 {2:0.0}%）",
                                streak, curCachePct ?? 0.0, scope.MaxCachePct),
                            Evidence = EvidenceTag.Statistical,
                            Severity = 2
                        });
                    }
                }

                // --- P1 & P2: Compute / Decode Speed & Queue Stall ([统计推断]) ---
                double rsnFloor = effectiveFast ? 24.0 : 15.0;
                double streamFloor = effectiveFast ? 32.0 : 16.0;
                double? streamP10 = null;
                if (speedScope.StreamRates.Count >= 6)
                    streamP10 = speedScope.StreamRates[(int)Math.Ceiling(speedScope.StreamRates.Count * 0.10) - 1];
                double effStreamFloor = streamP10.HasValue ? Math.Max(streamFloor, streamP10.Value * 0.72) : streamFloor;

                double? medFirstMs = null;
                int firstCount = speedScope.FirstMs.Count;
                if (firstCount >= 3)
                    medFirstMs = (speedScope.FirstMs[(firstCount - 1) / 2] + speedScope.FirstMs[firstCount / 2]) / 2.0;

                bool canCheckRsn = c.LocalReasoningTokPerSec > 0 && c.Reasoning >= 96 &&
                    (!c.LocalThinkingMs.HasValue || c.LocalThinkingMs.Value >= 400);
                bool canCheckText = c.LocalStreamTokPerSec > 0 && c.LocalStreamTokens >= 80 &&
                    (!c.LocalStreamSpanMs.HasValue || c.LocalStreamSpanMs.Value >= 400);

                bool slowRsn = canCheckRsn && c.LocalReasoningTokPerSec.Value < rsnFloor;
                bool slowTxt = canCheckText && c.LocalStreamTokPerSec.Value < effStreamFloor;

                bool hasDecodeSample = canCheckRsn || canCheckText;
                if (hasDecodeSample)
                {
                    speedScope.RecentSlow.Add(slowRsn || slowTxt);
                    if (speedScope.RecentSlow.Count > 3) speedScope.RecentSlow.RemoveAt(0);
                }
                int winSteps = hasDecodeSample ? speedScope.RecentSlow.Count : 0;
                int abnSteps = hasDecodeSample ? speedScope.RecentSlow.Count(x => x) : 0;
                bool p1DecodeThrottled = (slowRsn || slowTxt) && winSteps >= 2 && abnSteps >= 2;

                double? localFirstMs = !c.FirstResponseFromTool && c.FirstResponseSeconds > 0
                    ? (double?)Math.Round(c.FirstResponseSeconds * 1000.0, 0) : null;
                double firstWarnLimit = medFirstMs.HasValue ? Math.Max(4500.0, medFirstMs.Value * 2.5) : 6500.0;
                double severeStallLimit = medFirstMs.HasValue ? Math.Max(8000.0, medFirstMs.Value * 3.0) : 9500.0;
                bool eligibleFirstCheck = !curCachePct.HasValue || curCachePct.Value >= 50.0 || c.Input < 30000;
                bool highFirst = localFirstMs.HasValue && localFirstMs.Value >= firstWarnLimit && eligibleFirstCheck;
                bool severeFirst = localFirstMs.HasValue && localFirstMs.Value >= severeStallLimit && eligibleFirstCheck;

                if (severeFirst)
                    speedScope.SevereStallStreak++;
                else if (localFirstMs.HasValue)
                    speedScope.SevereStallStreak = 0;

                bool p2QueueStall = severeFirst && speedScope.SevereStallStreak >= 3;
                bool p2TierFilteredSlow = tierFilteredToStd &&
                    ((canCheckText && c.LocalStreamTokPerSec.Value < 32.0) || (canCheckRsn && c.LocalReasoningTokPerSec.Value < 24.0));
                bool computeThrottled = p1DecodeThrottled || p2QueueStall || p2TierFilteredSlow;

                if (p2QueueStall && winSteps < 3)
                {
                    winSteps = 3;
                    abnSteps = 3;
                }
                else if (p2TierFilteredSlow && winSteps < 2)
                {
                    winSteps = 2;
                    abnSteps = 2;
                }

                if (slowRsn)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "slow_reasoning",
                        Label = effectiveFast ? "Fast 思考掉速" : "思考偏慢",
                        Detail = String.Format(CultureInfo.InvariantCulture,
                            "思考速率 {0:0.0} tok/s，低于{1}基线 {2:0} tok/s",
                            c.LocalReasoningTokPerSec.Value, effectiveFast ? " Fast " : "标准", rsnFloor),
                        Evidence = EvidenceTag.Statistical,
                        Severity = p1DecodeThrottled ? 2 : 1
                    });
                }
                if (slowTxt)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "slow_text",
                        Label = effectiveFast ? "Fast 吐字掉速" : "正文偏慢",
                        Detail = String.Format(CultureInfo.InvariantCulture,
                            "正文流速 {0:0.0} tok/s，低于参考底线 {1:0.#} tok/s",
                            c.LocalStreamTokPerSec.Value, effStreamFloor),
                        Evidence = EvidenceTag.Statistical,
                        Severity = p1DecodeThrottled ? 2 : 1
                    });
                }
                if (highFirst)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "local_high_ttfe",
                        Label = p2QueueStall ? "连续首响拥塞" : "首响偏慢",
                        Detail = String.Format(CultureInfo.InvariantCulture,
                            "本机首响 {0:0.00} 秒（提醒线 {1:0.##} 秒）",
                            localFirstMs.Value / 1000.0, (p2QueueStall ? severeStallLimit : firstWarnLimit) / 1000.0),
                        Evidence = EvidenceTag.Statistical,
                        Severity = p2QueueStall ? 2 : 1
                    });
                }

                if (tierFilteredToStd)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "tier_filtered",
                        Label = "Fast 档位被过滤",
                        Detail = "客户端请求 Fast (priority)，实测服务档位被降为标准档 (default)",
                        Evidence = !String.IsNullOrEmpty(c.ReportedServiceTier) ? EvidenceTag.LogProof : EvidenceTag.ProbeProof,
                        Severity = p2TierFilteredSlow ? 2 : 1
                    });
                }

                // --- Single-Step L1 Anomalies ---
                bool cacheCliff = !c1CacheUnlocked && !m1InputDrop && !c.ContextCompacted &&
                    c.Input >= 20000 && prevCachePct.HasValue && prevCachePct.Value >= 70.0 &&
                    curCachePct.HasValue && curCachePct.Value < 30.0;
                if (cacheCliff)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "cache_change",
                        Label = "单步缓存骤降",
                        Detail = String.Format(CultureInfo.InvariantCulture,
                            "缓存命中率从 {0:0.0}% 降至 {1:0.0}%{2}",
                            prevCachePct.Value, curCachePct.Value,
                            idleExpired ? "（距上步超过 6 分钟，可能属 KV 缓存自然过期）" : ""),
                        Evidence = EvidenceTag.Statistical,
                        Severity = 1
                    });
                }

                if (c.ContextCompacted)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "context_compacted",
                        Label = "上下文已压缩",
                        Detail = "本步前检测到本机 Codex 主动上下文压缩 (/compact)",
                        Evidence = EvidenceTag.LogProof,
                        Severity = 1
                    });
                }

                long visibleOut = Math.Max(0L, c.Output - c.Reasoning);
                bool suspiciousCap = !isToolStep &&
                    ((c.Reasoning >= 512 && c.Reasoning <= 524) ||
                     (c.Reasoning >= 1024 && c.Reasoning <= 1036) ||
                     (c.Reasoning >= 2048 && c.Reasoning <= 2060)) &&
                    visibleOut >= 1 && visibleOut <= 48;
                if (suspiciousCap)
                {
                    warnings.Add(new StepWarning
                    {
                        Code = "suspicious_reasoning_cap",
                        Label = "疑似思考截断",
                        Detail = "思考 Token (" + c.Reasoning + ") 贴近 2 的幂次上限且可见正文仅 " + visibleOut + " tok",
                        Evidence = EvidenceTag.Statistical,
                        Severity = 1
                    });
                }

                // --- Synthesize Canonical Level (L0..L3), Bucket (0..4), SubKind & EvidenceKind ---
                int level = 0;
                string subKind = "";
                string primaryEvidence = "";

                bool isHard = h1Mismatch || h3FakeResponses || h3EscalatedCipherStrip || h2ZeroReasoningL3 || h4ProbeFailed;
                bool isMemoryCrippled = m1InputDrop || m2CipherLoss;
                bool isCacheCrippled = c1CacheUnlocked || (probeCrippled && probeSubKind == "缓存失锁");
                bool isProbeWarnCrippled = probeCrippled && probeSubKind != "缓存失锁";

                if (isHard)
                {
                    level = 3;
                    if (h1Mismatch) { subKind = "模型失配"; primaryEvidence = EvidenceTag.LogProof; }
                    else if (h3FakeResponses) { subKind = "伪造Responses"; primaryEvidence = EvidenceTag.LogProof; }
                    else if (h3EscalatedCipherStrip) { subKind = "密文剥离"; primaryEvidence = EvidenceTag.LogProof; }
                    else if (h4ProbeFailed) { subKind = probeSubKind; primaryEvidence = EvidenceTag.ProbeProof; }
                    else { subKind = "零思考降级"; primaryEvidence = EvidenceTag.Statistical; }
                }
                else if (isMemoryCrippled || isCacheCrippled || isProbeWarnCrippled || computeThrottled)
                {
                    // Priority: 记忆残血 > 缓存失锁 > 算力残血
                    level = 2;
                    if (isMemoryCrippled)
                    {
                        subKind = "记忆残血";
                        primaryEvidence = m1InputDrop ? EvidenceTag.LogProof : EvidenceTag.Statistical;
                    }
                    else if (isCacheCrippled)
                    {
                        subKind = "缓存失锁";
                        primaryEvidence = probeCrippled ? EvidenceTag.ProbeProof : EvidenceTag.Statistical;
                    }
                    else if (isProbeWarnCrippled)
                    {
                        subKind = probeSubKind;
                        primaryEvidence = EvidenceTag.ProbeProof;
                    }
                    else
                    {
                        subKind = "算力残血";
                        primaryEvidence = EvidenceTag.Statistical;
                    }
                }
                else if (warnings.Count > 0)
                {
                    level = 1;
                    if (tierFilteredToStd) { subKind = "Fast 档位被过滤"; primaryEvidence = warnings.First(w => w.Code == "tier_filtered").Evidence; }
                    else if (l1SingleZeroReasoning) { subKind = "单步零思考"; primaryEvidence = EvidenceTag.Statistical; }
                    else if (l1SingleMissingEnc) { subKind = "未见加密推理块"; primaryEvidence = EvidenceTag.LogProof; }
                    else if (slowRsn) { subKind = effectiveFast ? "Fast 思考掉速" : "思考偏慢"; primaryEvidence = EvidenceTag.Statistical; }
                    else if (slowTxt) { subKind = effectiveFast ? "Fast 吐字掉速" : "正文偏慢"; primaryEvidence = EvidenceTag.Statistical; }
                    else if (highFirst) { subKind = "首响偏慢"; primaryEvidence = EvidenceTag.Statistical; }
                    else if (cacheCliff) { subKind = "单步缓存骤降"; primaryEvidence = EvidenceTag.Statistical; }
                    else if (suspiciousCap) { subKind = "疑似思考截断"; primaryEvidence = EvidenceTag.Statistical; }
                    else { subKind = warnings[0].Label; primaryEvidence = warnings[0].Evidence; }
                }

                string stepStatus = !String.IsNullOrEmpty(c.IncompleteReason) ? "incomplete" : "completed";
                bool hasPositiveHealthyEvidence = stepStatus == "completed" && (
                    hasDecodeSample ||
                    (localFirstMs.HasValue && localFirstMs.Value > 0) ||
                    (c.EncryptedReasoningBytes > 0 && c.Reasoning > 0) ||
                    recentProbePass ||
                    (!String.IsNullOrEmpty(c.ResponseId) && c.ResponseId.StartsWith("resp_", StringComparison.OrdinalIgnoreCase) &&
                     c.Input >= 4000 && c.Cached > 0 && c.Seconds > 0 &&
                     (c.Reasoning > 0 || turnRollup.TotalReasoning > 0 || !reasoningCapable))
                );

                int bucket;
                string healthName;
                string verdict;
                if (stepStatus != "completed" && level == 0)
                {
                    bucket = 0;
                    healthName = "未判定";
                    verdict = "unknown";
                }
                else if (level == 3)
                {
                    bucket = 4;
                    healthName = "硬降智";
                    verdict = "hard_degraded";
                }
                else if (level == 2)
                {
                    bucket = 3;
                    healthName = "残血";
                    verdict = "throttled";
                }
                else if (level == 1)
                {
                    bucket = 2;
                    healthName = "单步异动";
                    verdict = "warning";
                }
                else if (hasPositiveHealthyEvidence)
                {
                    bucket = 1;
                    healthName = "满血";
                    verdict = "healthy";
                    primaryEvidence = recentProbePass ? EvidenceTag.ProbeProof : EvidenceTag.LogProof;
                }
                else
                {
                    bucket = 0;
                    healthName = "未判定";
                    verdict = "unknown";
                }

                results[i] = new StepProtocolInfo
                {
                    StepKey = "step_" + (i + 1),
                    ThreadId = c.ThreadId ?? "",
                    TurnId = c.Turn ?? "",
                    ResponseId = c.ResponseId ?? "",
                    Provider = c.Provider ?? "",
                    CustomProvider = c.CustomProvider || Reader.IsCustomProvider(c.Provider),
                    Status = stepStatus,
                    ModelMismatch = h1Mismatch || (probe != null && probe.ModelMismatch),
                    NonResponsesId = nonRespId,
                    RecentProbeVerified = recentProbePass && level == 0,
                    ContextCompacted = c.ContextCompacted,
                    PlanType = c.PlanType ?? "",
                    PrimaryUsedPct = c.PrimaryUsedPct,
                    RequestedModel = effRequestedModel,
                    ResponseModel = c.ResponseModel ?? "",
                    RequestedEffort = c.Effort ?? "",
                    ClientTier = clientTier,
                    EffectiveTier = effectiveTierKey,
                    ReportedTier = reportedTier,
                    Level = level,
                    Bucket = bucket,
                    Health = healthName,
                    SubKind = subKind,
                    EvidenceKind = primaryEvidence,
                    Verdict = verdict,
                    InputTokens = (int)Math.Min(Int32.MaxValue, c.Input),
                    CachedTokens = (int)Math.Min(Int32.MaxValue, c.Cached),
                    OutputTokens = (int)Math.Min(Int32.MaxValue, c.Output),
                    ReasoningTokens = (int)Math.Min(Int32.MaxValue, c.Reasoning),
                    EncryptedReasoningBytes = c.EncryptedReasoningBytes,
                    TurnReasoningTokens = turnRollup.TotalReasoning,
                    TurnEncryptedBytes = turnRollup.TotalEncryptedBytes,
                    HasPrevStep = prev != null,
                    SameTurnAsPrev = sameTurn,
                    InputDeltaFromPrev = inputDelta,
                    IdleGapExpired = idleExpired,
                    CacheHitPct = curCachePct,
                    PrevCacheHitPct = prevCachePct,
                    LocalFirstRespMs = localFirstMs,
                    LocalFirstBaselineMs = medFirstMs,
                    FirstMessageMs = c.FirstMessageSeconds > 0 ? (double?)Math.Round(c.FirstMessageSeconds * 1000.0, 0) : null,
                    ThinkingMs = c.LocalThinkingMs,
                    ReasoningTokPerSec = c.LocalReasoningTokPerSec,
                    StreamSpanMs = c.LocalStreamSpanMs,
                    StreamTokenCount = c.LocalStreamTokens > 0 ? (int?)c.LocalStreamTokens : null,
                    StreamTokPerSec = c.LocalStreamTokPerSec,
                    StreamP10 = streamP10,
                    SlowReasoning = slowRsn,
                    SlowText = slowTxt,
                    RecentWindowSteps = winSteps,
                    RecentAbnormalSteps = abnSteps,
                    Warnings = warnings.OrderByDescending(w => w.Severity).ToArray()
                };
                results[i].VerdictLabel = results[i].CapsuleText;

                // Update scope states for subsequent steps
                if (c.EncryptedReasoningBytes > 0)
                    scope.PriorEncryptedSteps++;
                scope.PrevCall = c;
                if (curCachePct.HasValue)
                {
                    scope.PrevCachePct = curCachePct;
                    if (curCachePct.Value > scope.MaxCachePct)
                        scope.MaxCachePct = curCachePct.Value;
                }
                if (canCheckText && !slowTxt)
                    SpeedScopeState.AddSorted(speedScope.StreamRates, c.LocalStreamTokPerSec.Value);
                else if (canCheckText && speedScope.StreamRates.Count < 12)
                    SpeedScopeState.AddSorted(speedScope.StreamRates, c.LocalStreamTokPerSec.Value);
                if (localFirstMs.HasValue && localFirstMs.Value > 0 && localFirstMs.Value < 30000)
                    SpeedScopeState.AddSorted(speedScope.FirstMs, localFirstMs.Value);
            }

            return results;
        }

        static string ShortId(string id)
        {
            if (String.IsNullOrEmpty(id)) return "—";
            return id.Length <= 18 ? id : (id.Substring(0, 15) + "…");
        }
    }
}
