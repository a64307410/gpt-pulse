using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pulse
{
    sealed class MockWireTransport : IWireProbeTransport
    {
        readonly Func<int, string, WireHttpResponse> responder;
        public int CallCount;
        public readonly List<string> SentBodies = new List<string>();
        public readonly List<string> SentUrls = new List<string>();

        public MockWireTransport(Func<int, string, WireHttpResponse> responder)
        {
            this.responder = responder;
        }

        public WireHttpResponse PostJson(string url, IDictionary<string, string> headers, string jsonBody, int timeoutMs)
        {
            CallCount++;
            SentUrls.Add(url);
            SentBodies.Add(jsonBody);
            return responder(CallCount, jsonBody);
        }
    }

    internal partial class PanelApp
    {
        static bool WriteDocsScreenshots;

        static void Check(bool ok, string what)
        {
            if (!ok) throw new Exception("FAIL: " + what);
            Console.WriteLine("OK " + what);
        }

        static string DocsScreenshotPath(string name)
        {
            string dir = WriteDocsScreenshots
                ? Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\docs\screenshots"))
                : Path.Combine(PulseUpdater.OverrideDataDir ?? Path.GetTempPath(), "screenshots");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, name + ".png");
        }

        void SaveElementPng(FrameworkElement el, double width, double height, double dpi, string outputPath)
        {
            var size = new Size(width, height);
            el.Measure(size);
            el.Arrange(new Rect(size));
            el.UpdateLayout();
            int pxW = Math.Max(1, (int)Math.Round(width * dpi / 96.0));
            int pxH = Math.Max(1, (int)Math.Round(height * dpi / 96.0));
            var bmp = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
            bmp.Render(el);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var target = File.Create(outputPath))
                encoder.Save(target);
        }

        void SavePanelScreenshot(string docName)
        {
            var el = (FrameworkElement)w.Content;
            SaveElementPng(el, w.Width, w.Height, 96.0, DocsScreenshotPath(docName));
        }

        void SaveCapsuleScreenshot(string docName, double width = 473.0)
        {
            var inner = new Viewbox
            {
                Child = CreateCapsule(false),
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var signalPic = new Border
            {
                Child = inner,
                Background = B("#111114"),
                CornerRadius = new CornerRadius(10),
                Width = width,
                Height = 34
            };
            Meter();
            SaveElementPng(signalPic, width, 34.0, 192.0, DocsScreenshotPath(docName));
        }

        void SaveSpeedHoverScreenshot(Call call, string docName)
        {
            var tipContent = StepSpeedTip(call);
            var shell = new Border
            {
                Background = B("#1B1D24"),
                BorderBrush = B("#3B404D"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 11, 14, 12),
                Child = tipContent
            };
            shell.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
            Size desired = shell.DesiredSize;
            SaveElementPng(shell, Math.Ceiling(desired.Width), Math.Ceiling(desired.Height), 192.0, DocsScreenshotPath(docName));
        }

        static string TipText(DependencyObject root)
        {
            if (root == null) return "";
            var label = root as TextBlock;
            return label != null
                ? new System.Windows.Documents.TextRange(label.ContentStart, label.ContentEnd).Text
                : String.Join(" ", LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().Select(TipText));
        }

        void CheckHealthEngineRules()
        {
            // 1. H1: Model Mismatch ([日志实证])
            var h1Calls = new[]
            {
                new Call
                {
                    ThreadId = "t-h1", Provider = "custom_proxy", CustomProvider = true, Turn = "turn-1",
                    ResponseId = "resp_h1", Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", ResponseModel = "gpt-4o-mini",
                    Input = 12000, Cached = 10000, Output = 220, Reasoning = 0, Seconds = 2.5, Effort = "high"
                }
            };
            var h1Diag = HealthEngine.EvaluateCalls(h1Calls);
            Check(h1Diag[0].Level == 3 && h1Diag[0].Bucket == 4 && h1Diag[0].SubKind == "模型失配" &&
                  h1Diag[0].CapsuleText == "硬降智 · 模型失配" && h1Diag[0].EvidenceKind == EvidenceTag.LogProof,
                  "H1 model mismatch immediate L3");

            // 2. H2: Turn-Scoped Zero-Reasoning Degradation & Zero-FP on Mid-Turn Tool Steps!
            var multiStepHealthyTurn = new[]
            {
                new Call
                {
                    ThreadId = "t-h2-ok", Provider = "openai", Turn = "turn-tool", ResponseId = "resp_t1",
                    Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", Effort = "ultra",
                    Input = 18000, Cached = 17000, Output = 340, Reasoning = 220, EncryptedReasoningBytes = 4096,
                    SawResponseItems = true, SawToolCall = true, FirstLabel = "工具", Seconds = 5.0
                },
                new Call
                {
                    ThreadId = "t-h2-ok", Provider = "openai", Turn = "turn-tool", ResponseId = "resp_t2",
                    Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", Effort = "ultra",
                    Input = 19000, Cached = 18500, Output = 150, Reasoning = 0, EncryptedReasoningBytes = 0,
                    SawResponseItems = true, SawToolCall = true, FirstLabel = "工具", Seconds = 2.0
                },
                new Call
                {
                    ThreadId = "t-h2-ok", Provider = "openai", Turn = "turn-tool", ResponseId = "resp_t3",
                    Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", Effort = "ultra",
                    Input = 20000, Cached = 19500, Output = 180, Reasoning = 0, EncryptedReasoningBytes = 0,
                    SawResponseItems = true, SawToolCall = false, Seconds = 2.4, FirstResponseSeconds = 0.8
                }
            };
            var okTurnDiag = HealthEngine.EvaluateCalls(multiStepHealthyTurn);
            Check(okTurnDiag.All(d => d.Level == 0 && d.Bucket == 1),
                  "H2 zero false positive on mid-turn tool steps and final reply when turn already reasoned");

            var zeroRsnTurns = new[]
            {
                new Call
                {
                    ThreadId = "t-h2-bad", Provider = "custom_proxy", CustomProvider = true, Turn = "z1", ResponseId = "resp_z1",
                    Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", Effort = "high",
                    Input = 8000, Cached = 7000, Output = 180, Reasoning = 0, EncryptedReasoningBytes = 0,
                    SawResponseItems = true, Seconds = 2.2, FirstResponseSeconds = 0.6
                },
                new Call
                {
                    ThreadId = "t-h2-bad", Provider = "custom_proxy", CustomProvider = true, Turn = "z2", ResponseId = "resp_z2",
                    Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", Effort = "high",
                    Input = 9000, Cached = 8000, Output = 210, Reasoning = 0, EncryptedReasoningBytes = 0,
                    SawResponseItems = true, Seconds = 2.4, FirstResponseSeconds = 0.6
                }
            };
            var zDiag = HealthEngine.EvaluateCalls(zeroRsnTurns);
            Check(zDiag[0].Level == 1 && zDiag[0].CapsuleText == "单步零思考" &&
                  zDiag[1].Level == 3 && zDiag[1].CapsuleText == "硬降智 · 零思考降级" && zDiag[1].EvidenceKind == EvidenceTag.Statistical,
                  "H2 turn-scoped zero reasoning escalates 1st turn L1 -> 2nd consecutive turn L3");

            // 3. H3a (Fake non-resp_ ID) & H3b (Stripped encrypted_content on resp_ IDs)
            var fakeIdDiag = HealthEngine.EvaluateCalls(new[]
            {
                new Call
                {
                    ThreadId = "t-h3a", Provider = "custom_proxy", CustomProvider = true, Turn = "u1",
                    ResponseId = "chatcmpl-987654321", Model = "gpt-6.3-astra", Effort = "high",
                    Input = 6000, Cached = 5000, Output = 240, Reasoning = 80, EncryptedReasoningBytes = 0, Seconds = 3.0
                }
            });
            Check(fakeIdDiag[0].Level == 3 && fakeIdDiag[0].CapsuleText == "硬降智 · 伪造Responses" &&
                  fakeIdDiag[0].EvidenceKind == EvidenceTag.LogProof,
                  "H3a non-resp_ ChatCompletions-translated ID triggers immediate 1-step L3");

            var stripCalls = new[]
            {
                new Call
                {
                    ThreadId = "t-h3b", Provider = "custom_proxy", CustomProvider = true, Turn = "s1",
                    ResponseId = "resp_s1", Model = "gpt-6.3-astra", Effort = "high", SawResponseItems = true,
                    Input = 6000, Cached = 5000, Output = 300, Reasoning = 128, EncryptedReasoningBytes = 0, Seconds = 3.5
                },
                new Call
                {
                    ThreadId = "t-h3b", Provider = "custom_proxy", CustomProvider = true, Turn = "s2",
                    ResponseId = "resp_s2", Model = "gpt-6.3-astra", Effort = "high", SawResponseItems = true,
                    Input = 7000, Cached = 6000, Output = 320, Reasoning = 140, EncryptedReasoningBytes = 0, Seconds = 3.6
                }
            };
            var stripDiag = HealthEngine.EvaluateCalls(stripCalls);
            Check(stripDiag[0].Level == 1 && stripDiag[0].CapsuleText == "未见加密推理块" &&
                  stripDiag[1].Level == 3 && stripDiag[1].CapsuleText == "硬降智 · 密文剥离",
                  "H3b stripped encrypted_content on resp_ ID escalates L1 -> L3 on 2nd step");

            // 4. M1 Same-Turn Uncompacted Input Drop + Multi-Agent Tail-Fold Non-FP Guard!
            var tailFoldCalls = new[]
            {
                new Call
                {
                    ThreadId = "t-fold", Provider = "openai", Turn = "tf1", ResponseId = "resp_tf1",
                    Model = "gpt-6.3-astra", Input = 207138, Cached = 206500, Output = 300, Reasoning = 120,
                    EncryptedReasoningBytes = 2048, Seconds = 4.0
                },
                new Call
                {
                    ThreadId = "t-fold", Provider = "openai", Turn = "tf1", ResponseId = "resp_tf2",
                    Model = "gpt-6.3-astra", Input = 196897, Cached = 196612,
                    Output = 220, Reasoning = 90, EncryptedReasoningBytes = 1800, SawSubAgentActivity = true, Seconds = 3.2
                }
            };
            var foldDiag = HealthEngine.EvaluateCalls(tailFoldCalls);
            Check(foldDiag[1].Level == 0 && foldDiag[1].SubKind != "记忆残血",
                  "M1 preserves 99.86% prefix-cached multi-agent tail fold (207138->196897) without false positive");
            tailFoldCalls[1].SawSubAgentActivity = false;
            var nonSubAgentDrop = HealthEngine.EvaluateCalls(tailFoldCalls);
            Check(nonSubAgentDrop[1].Level == 2 && nonSubAgentDrop[1].SubKind == "记忆残血",
                  "M1 flags identical same-turn input+cached drop when no subagent tail fold occurred");

            var realTruncCalls = new[]
            {
                new Call
                {
                    ThreadId = "t-m1", Provider = "custom_proxy", CustomProvider = true, Turn = "m1", ResponseId = "resp_m1",
                    Model = "gpt-6.3-astra", Input = 48000, Cached = 46800, Output = 420, Reasoning = 200,
                    EncryptedReasoningBytes = 3200, Seconds = 5.0
                },
                new Call
                {
                    ThreadId = "t-m1", Provider = "custom_proxy", CustomProvider = true, Turn = "m1", ResponseId = "resp_m2",
                    Model = "gpt-6.3-astra", Input = 41200, Cached = 12400, Output = 260, Reasoning = 110,
                    EncryptedReasoningBytes = 1800, Seconds = 4.2
                }
            };
            var m1Diag = HealthEngine.EvaluateCalls(realTruncCalls);
            Check(m1Diag[1].Level == 2 && m1Diag[1].Bucket == 3 && m1Diag[1].SubKind == "记忆残血" &&
                  m1Diag[1].CapsuleText == "记忆残血" && m1Diag[1].EvidenceKind == EvidenceTag.LogProof,
                  "M1 detects uncompacted same-turn input truncation paired with cache drop");

            // 5. C1 Prefix Cache Unlock & 6-Minute KV Cache Idle-TTL Guard!
            DateTime t0 = DateTime.Today.AddHours(10);
            var ttlGuardCalls = new[]
            {
                new Call { ThreadId = "t-c1", Provider = "openai", Turn = "c1", ResponseId = "resp_c1", Model = "gpt-6.3-astra", Time = t0, Input = 32000, Cached = 30400, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 3.0 },
                // 10 minutes idle (> 6 min TTL) -> cache drops to 10%: must be at most L1 单步缓存骤降, NOT L2 缓存失锁!
                new Call { ThreadId = "t-c1", Provider = "openai", Turn = "c2", ResponseId = "resp_c2", Model = "gpt-6.3-astra", Time = t0.AddMinutes(10), Input = 33000, Cached = 3300, Output = 210, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 3.2 },
                // Next step 25s later (<= 6 min active gap) STILL misses (< 20%) -> NOW escalates to L2 缓存失锁!
                new Call { ThreadId = "t-c1", Provider = "openai", Turn = "c3", ResponseId = "resp_c3", Model = "gpt-6.3-astra", Time = t0.AddMinutes(10).AddSeconds(25), Input = 34000, Cached = 3100, Output = 210, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 3.2 }
            };
            var c1Diag = HealthEngine.EvaluateCalls(ttlGuardCalls);
            Check(c1Diag[1].Level == 1 && c1Diag[1].CapsuleText == "单步缓存骤降" &&
                  c1Diag[2].Level == 2 && c1Diag[2].CapsuleText == "缓存失锁",
                  "C1 6-minute KV cache TTL guard avoids L2 false positive after idle break and triggers on sustained active miss");

            // 6. BUG-1 Regression: Empty / "未知" / "/" RequestedModel + valid ResponseModel with non-empty Turn must never throw KeyNotFoundException
            var bug1Calls = new[]
            {
                new Call
                {
                    ThreadId = "t-bug1", Provider = "openai", Turn = "turn-b1", ResponseId = "resp_b1_1",
                    Model = "未知", RequestedModel = "", ResponseModel = "gpt-5.4", Effort = "high",
                    Input = 8000, Cached = 6000, Output = 220, Reasoning = 100, EncryptedReasoningBytes = 2048,
                    SawResponseItems = true, Seconds = 2.5, FirstResponseSeconds = 0.7
                },
                new Call
                {
                    ThreadId = "t-bug1", Provider = "openai", Turn = "turn-b1", ResponseId = "resp_b1_2",
                    Model = "/", RequestedModel = "/", ResponseModel = "gpt-5.4-2026-08", Effort = "high",
                    Input = 9000, Cached = 8000, Output = 240, Reasoning = 110, EncryptedReasoningBytes = 2048,
                    SawResponseItems = true, Seconds = 2.6, FirstResponseSeconds = 0.8
                }
            };
            var bug1Diag = HealthEngine.EvaluateCalls(bug1Calls);
            Check(bug1Diag.Length == 2 && bug1Diag[0].Level == 0 && bug1Diag[1].Level == 0,
                  "BUG-1 empty/unknown/slash RequestedModel + valid ResponseModel evaluates cleanly without KeyNotFoundException");

            // 7. BUG-2 Regression: Untimed tool step after 3 severe TTFE stalls must NOT inherit ghost L2 算力残血, and measured non-severe step resets streak
            var bug2Calls = new[]
            {
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_0a", Model = "gpt-6.3-astra", Input = 9000, Cached = 8000, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 2.2, FirstResponseSeconds = 1.0 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_0b", Model = "gpt-6.3-astra", Input = 9500, Cached = 8500, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 2.2, FirstResponseSeconds = 1.0 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_0c", Model = "gpt-6.3-astra", Input = 10000, Cached = 9000, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 2.2, FirstResponseSeconds = 1.0 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_0d", Model = "gpt-6.3-astra", Input = 11000, Cached = 10000, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 2.2, FirstResponseSeconds = 1.0 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_1", Model = "gpt-6.3-astra", Input = 12000, Cached = 10500, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 13.0, FirstResponseSeconds = 11.2 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_2", Model = "gpt-6.3-astra", Input = 13000, Cached = 11500, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 13.0, FirstResponseSeconds = 11.5 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_3", Model = "gpt-6.3-astra", Input = 14000, Cached = 12500, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 13.5, FirstResponseSeconds = 12.0 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_4", Model = "gpt-6.3-astra", Input = 15000, Cached = 13500, Output = 180, Reasoning = 90, EncryptedReasoningBytes = 1500, Seconds = 2.4, FirstResponseSeconds = 0.6, FirstResponseFromTool = true, SawToolCall = true, FirstLabel = "工具" },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_5", Model = "gpt-6.3-astra", Input = 16000, Cached = 14500, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 2.5, FirstResponseSeconds = 0.8 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_6", Model = "gpt-6.3-astra", Input = 17000, Cached = 15500, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 14.0, FirstResponseSeconds = 12.5 },
                new Call { ThreadId = "t-bug2", Provider = "openai", Turn = "tb2", ResponseId = "resp_b2_7", Model = "gpt-6.3-astra", Input = 18000, Cached = 16500, Output = 200, Reasoning = 100, EncryptedReasoningBytes = 1600, Seconds = 14.0, FirstResponseSeconds = 12.5 }
            };
            var bug2Diag = HealthEngine.EvaluateCalls(bug2Calls);
            Check(bug2Diag[6].Level == 2 && bug2Diag[6].SubKind == "算力残血" &&
                  bug2Diag[7].Level == 0 && bug2Diag[7].Warnings.Length == 0 &&
                  bug2Diag[8].Level == 0 &&
                  bug2Diag[9].Level == 1 && bug2Diag[9].SubKind == "首响偏慢" &&
                  bug2Diag[10].Level == 1 && bug2Diag[10].SubKind == "首响偏慢",
                  "BUG-2 untimed tool step never gets ghost L2 算力残血 and normal measured TTFE resets SevereStallStreak");

            // 8. BUG-3 Regression: Cross-turn M1 (cross_turn_context_strip) suppressed on > 6 min idle KV cache TTL expiry or subagent fold, active < 6 min still caught
            var bug3IdleCalls = new[]
            {
                new Call { ThreadId = "t-bug3", Provider = "openai", Turn = "tb3-1", ResponseId = "resp_b3_1", Model = "gpt-6.3-astra", Time = t0, Input = 46000, Cached = 43000, Output = 300, Reasoning = 140, EncryptedReasoningBytes = 4096, Seconds = 4.0 },
                new Call { ThreadId = "t-bug3", Provider = "openai", Turn = "tb3-2", ResponseId = "resp_b3_2", Model = "gpt-6.3-astra", Time = t0.AddMinutes(8), Input = 44200, Cached = 4200, Output = 280, Reasoning = 130, EncryptedReasoningBytes = 4096, Seconds = 4.2 },
                new Call { ThreadId = "t-bug3", Provider = "openai", Turn = "tb3-3", ResponseId = "resp_b3_3", Model = "gpt-6.3-astra", Time = t0.AddMinutes(9), Input = 45000, Cached = 42500, Output = 280, Reasoning = 130, EncryptedReasoningBytes = 4096, Seconds = 3.8 },
                new Call { ThreadId = "t-bug3", Provider = "openai", Turn = "tb3-4", ResponseId = "resp_b3_4", Model = "gpt-6.3-astra", Time = t0.AddMinutes(10), Input = 43500, Cached = 3900, Output = 260, Reasoning = 120, EncryptedReasoningBytes = 4096, SawSubAgentActivity = true, Seconds = 3.9 },
                new Call { ThreadId = "t-bug3", Provider = "custom_proxy", Turn = "tb3-5", ResponseId = "resp_b3_5", Model = "gpt-6.3-astra", Time = t0.AddMinutes(11), Input = 48000, Cached = 45000, Output = 300, Reasoning = 140, EncryptedReasoningBytes = 4096, Seconds = 4.0 },
                new Call { ThreadId = "t-bug3", Provider = "custom_proxy", Turn = "tb3-6", ResponseId = "resp_b3_6", Model = "gpt-6.3-astra", Time = t0.AddMinutes(12), Input = 42000, Cached = 3500, Output = 260, Reasoning = 120, EncryptedReasoningBytes = 2048, Seconds = 3.8 }
            };
            var bug3Diag = HealthEngine.EvaluateCalls(bug3IdleCalls);
            Check(bug3Diag[1].IdleGapExpired && bug3Diag[1].Level == 1 && bug3Diag[1].SubKind == "单步缓存骤降" &&
                  bug3Diag[3].Level != 2 && bug3Diag[3].SubKind != "记忆残血" &&
                  bug3Diag[5].Level == 2 && bug3Diag[5].SubKind == "记忆残血",
                  "BUG-3 cross-turn M1 suppressed after >6 min KV TTL expiry and subagent fold, still catches active <6 min strip");

            // 9. BUG-4 & BUG-5 Regression: Reader clamps extreme Int64.MaxValue multi-step tokens (zero overflow) and parses spaced encrypted_content
            string regDir = Path.Combine(PulseUpdater.OverrideDataDir, "reader_reg");
            Directory.CreateDirectory(Path.Combine(regDir, "sessions"));
            string regId = "88888888-1111-2222-3333-444444444444";
            string spacedEnc = new string('Q', 320);
            string regLog =
                "{\"timestamp\":\"2026-12-25T10:00:00Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"" + regId + "\",\"model_provider\":\"openai\",\"source\":\"vscode\",\"thread_source\":\"user\"}}\n" +
                "{\"timestamp\":\"2026-12-25T10:00:01Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\",\"turn_id\":\"t-clamp\"}}\n" +
                "{\"timestamp\":\"2026-12-25T10:00:02Z\",\"type\":\"turn_context\",\"payload\":{\"turn_id\":\"t-clamp\",\"model\":\"gpt-6.3-astra\",\"effort\":\"high\"}}\n" +
                "{ \"timestamp\" : \"2026-12-25T10:00:03Z\" , \"type\" : \"response_item\" , \"payload\" : { \"type\" : \"reasoning\" , \"encrypted_content\" : \"" + spacedEnc + "\" } }\n" +
                "{\"timestamp\":\"2026-12-25T10:00:04Z\",\"type\":\"token_usage_record\",\"payload\":{\"thread_id\":\"" + regId + "\",\"turn_id\":\"t-clamp\",\"response_id\":\"resp_cl_1\",\"model\":\"gpt-6.3-astra\",\"usage\":{\"input_tokens\":9223372036854775807,\"cached_input_tokens\":9223372036854775807,\"output_tokens\":9223372036854775807,\"reasoning_output_tokens\":9223372036854775807}}}\n" +
                "{ \"timestamp\" : \"2026-12-25T10:00:05Z\" , \"type\" : \"response_item\" , \"payload\" : { \"type\" : \"reasoning\" , \"encrypted_content\":   \"" + spacedEnc + "\" } }\n" +
                "{\"timestamp\":\"2026-12-25T10:00:06Z\",\"type\":\"token_usage_record\",\"payload\":{\"thread_id\":\"" + regId + "\",\"turn_id\":\"t-clamp\",\"response_id\":\"resp_cl_2\",\"model\":\"gpt-6.3-astra\",\"usage\":{\"input_tokens\":9223372036854775807,\"cached_input_tokens\":1000,\"output_tokens\":9223372036854775807,\"reasoning_output_tokens\":9223372036854775807}}}\n";
            File.WriteAllText(Path.Combine(regDir, "sessions", "rollout-reg-" + regId + ".jsonl"), regLog);
            var regSnap = new Reader(Path.Combine(regDir, "sessions")).Read(regId);
            var regEval = HealthEngine.EvaluateCalls(regSnap.Calls);
            Check(regSnap.Calls.Length == 2 &&
                  regSnap.Calls[0].Input == Reader.MaxStepTokens &&
                  regSnap.Calls[1].Output == Reader.MaxStepTokens &&
                  regSnap.Calls[1].TurnReasoningTokens == 2 * Reader.MaxStepTokens &&
                  regSnap.Calls.Sum(c => c.Input) == 2 * Reader.MaxStepTokens &&
                  regSnap.Calls.Sum(c => c.Output) == 2 * Reader.MaxStepTokens &&
                  regSnap.Calls[0].EncryptedReasoningBytes == 320 &&
                  regSnap.Calls[1].EncryptedReasoningBytes == 320 &&
                  !regEval.Any(d => d.Warnings.Any(w => w.Code == "single_missing_encrypted" || w.Code == "encrypted_stripped")),
                  "BUG-4 & BUG-5 extreme multi-step tokens clamped safely without overflow and spaced encrypted_content parsed");
        }

        void CheckCapabilityProbeV2()
        {
            for (int seed = 0; seed < 12; seed++)
            {
                var quiz = new CheckSet(seed);
                Check(quiz.Expected.Length == 6 &&
                      quiz.Score(quiz.Code + " " + String.Join(" ", quiz.Expected)) == 6 &&
                      quiz.Score(" ") == -1 &&
                      quiz.Score("not-an-answer") == -1,
                      "CapabilityCheck v2 6-problem deterministic seed " + seed);
            }

            DateTime issued = DateTime.UtcNow.AddSeconds(-10);
            var probe = new CheckSet(42, issued);
            string perfectLine = probe.Code + " " + String.Join(" ", probe.Expected);
            string poorLine = probe.Code + " 0 0 0 0 0 0";

            // Tool-cheating guard: 6/6 answer in a turn with a tool step MUST be rejected as tool_cheat!
            var cheatedCalls = new[]
            {
                new Call { ThreadId = "th-p", Provider = "custom_proxy", Turn = "tp-1", ResponseId = "resp_p1", Time = DateTime.Now, Model = "gpt-6.3-astra", Effort = "high", SawToolCall = true, FirstLabel = "工具", Input = 3000, Output = 120, Reasoning = 80, EncryptedReasoningBytes = 1200, SawResponseItems = true },
                new Call { ThreadId = "th-p", Provider = "custom_proxy", Turn = "tp-1", ResponseId = "resp_p2", Time = DateTime.Now, Model = "gpt-6.3-astra", Effort = "high", Input = 3400, Output = 150, Reasoning = 90, EncryptedReasoningBytes = 1400, SawResponseItems = true, DetectedProbeReply = perfectLine }
            };
            var cheatEval = probe.TryAutoEvaluateCalls(cheatedCalls);
            Check(cheatEval != null && cheatEval.Status == "tool_cheat" && cheatEval.Verdict == null,
                  "CapabilityCheck v2 rejects tool-assisted answer");

            // Tool-free 6/6 with >= 192 reasoning tokens and encrypted bytes > 0 -> Pass (Level 0, 满血 · 已验真)
            var passCalls = new[]
            {
                new Call { ThreadId = "th-p", Provider = "openai", Turn = "tp-2", ResponseId = "resp_pass", Time = DateTime.Now, Model = "gpt-6.3-astra", Effort = "high", Input = 2400, Cached = 1800, Output = 620, Reasoning = 580, EncryptedReasoningBytes = 9200, SawResponseItems = true, Seconds = 8.0, DetectedProbeReply = perfectLine }
            };
            var passEval = probe.TryAutoEvaluateCalls(passCalls);
            Check(passEval != null && passEval.Status == "pass" && passEval.Level == 0 && passEval.Verdict != null,
                  "CapabilityCheck v2 tool-free 6/6 + ciphertext passes");

            var engine = new HealthEngine();
            engine.RecordBlindProbeVerdict(passEval.Verdict);
            var verifiedStep = engine.Evaluate(passCalls)[0];
            Check(verifiedStep.Bucket == 1 && verifiedStep.RecentProbeVerified && verifiedStep.CapsuleText == "满血 · 已验真",
                  "HealthEngine marks blind-probe verified step as 满血 · 已验真");

            // Tool-free 0/6 on flagship reasoning model -> Fail (Level 3, H4 硬降智 · 验真未通过)
            var failCalls = new[]
            {
                new Call { ThreadId = "th-f", Provider = "custom_proxy", CustomProvider = true, Turn = "tp-3", ResponseId = "resp_fail", Time = DateTime.Now, Model = "gpt-6.3-astra", Effort = "high", Input = 2400, Cached = 1800, Output = 60, Reasoning = 20, EncryptedReasoningBytes = 256, SawResponseItems = true, Seconds = 1.5, DetectedProbeReply = poorLine }
            };
            var failEval = probe.TryAutoEvaluateCalls(failCalls);
            Check(failEval != null && failEval.Status == "fail" && failEval.Level == 3 && failEval.Verdict != null,
                  "CapabilityCheck v2 low score triggers H4 L3 fail verdict");
            engine.RecordBlindProbeVerdict(failEval.Verdict);
            var failedStep = engine.Evaluate(failCalls)[0];
            Check(failedStep.Level == 3 && failedStep.Bucket == 4 && failedStep.CapsuleText == "硬降智 · 验真未通过" &&
                  failedStep.EvidenceKind == EvidenceTag.ProbeProof,
                  "H4 probe failure propagates to HealthEngine L3");
        }

        void CheckProxyWireProbeOffline()
        {
            Check(ProxyWireProbe.EstimateMinimumTokenCount(ProxyWireProbe.CalibrationPrefix) >= 1150,
                  "ProxyWireProbe static calibration block exceeds 1,150-token prefix cache threshold");

            string cfgDir = Path.Combine(PulseUpdater.OverrideDataDir, "wire_cfg");
            Directory.CreateDirectory(cfgDir);
            Environment.SetEnvironmentVariable("PULSE_TEST_PROXY_KEY", "test-ephemeral-token-value");
            try
            {
                File.WriteAllText(Path.Combine(cfgDir, "config.toml"),
                    "[model_providers.my_https_proxy]\n" +
                    "base_url = \"https://api.example-proxy.test/v1\"\n" +
                    "env_key = \"PULSE_TEST_PROXY_KEY\"\n\n" +
                    "[model_providers.my_oauth]\n" +
                    "base_url = \"https://api.example-proxy.test/v1\"\n" +
                    "requires_openai_auth = true\n\n" +
                    "[model_providers.insecure_http]\n" +
                    "base_url = \"http://api.example-proxy.test/v1\"\n" +
                    "env_key = \"PULSE_TEST_PROXY_KEY\"\n");

                var resolved = ProxyWireProbe.ResolveProviderFromConfig("my_https_proxy", cfgDir);
                Check(resolved.Eligible && resolved.ResponsesEndpointUrl == "https://api.example-proxy.test/v1/responses",
                      "ProxyWireProbe resolves HTTPS env_key provider from config.toml without auth.json");
                Check(!ProxyWireProbe.ResolveProviderFromConfig("openai", cfgDir).Eligible &&
                      !ProxyWireProbe.ResolveProviderFromConfig("my_oauth", cfgDir).Eligible &&
                      !ProxyWireProbe.ResolveProviderFromConfig("insecure_http", cfgDir).Eligible,
                      "ProxyWireProbe blocks official openai, requires_openai_auth=true, and non-HTTPS providers");

                // Scenario A: Healthy 2-turn SSE stream with encrypted_content round-trip and sticky cached_tokens,
                // PLUS Fast -> default service_tier filtering!
                string sseTurn1 =
                    "event: response.created\n" +
                    "data: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_wire_1\",\"model\":\"gpt-6.3-astra-20261117\",\"service_tier\":\"default\"}}\n\n" +
                    "event: response.output_item.done\n" +
                    "data: {\"type\":\"response.output_item.done\",\"item\":{\"id\":\"rs_1\",\"type\":\"reasoning\",\"encrypted_content\":\"" + new string('Z', 512) + "\"}}\n\n" +
                    "event: response.completed\n" +
                    "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_wire_1\",\"model\":\"gpt-6.3-astra-20261117\",\"service_tier\":\"default\",\"usage\":{\"input_tokens\":1420,\"input_tokens_details\":{\"cached_tokens\":0},\"output_tokens\":48,\"output_tokens_details\":{\"reasoning_tokens\":42}}}}\n\n" +
                    "data: [DONE]\n";
                string sseTurn2 =
                    "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_wire_2\",\"model\":\"gpt-6.3-astra-20261117\",\"service_tier\":\"default\",\"usage\":{\"input_tokens\":1490,\"input_tokens_details\":{\"cached_tokens\":1280},\"output_tokens\":24,\"output_tokens_details\":{\"reasoning_tokens\":16}}}}\n\n" +
                    "data: [DONE]\n";

                var transportTierFilter = new MockWireTransport((turn, body) => new WireHttpResponse
                {
                    StatusCode = 200,
                    ContentType = "text/event-stream",
                    TtfeMs = turn == 1 ? 410 : 280,
                    Body = turn == 1 ? sseTurn1 : sseTurn2
                });
                var rep1 = ProxyWireProbe.ExecuteProbe(resolved, "gpt-6.3-astra", "priority", transportTierFilter, 0);
                Check(transportTierFilter.CallCount == 2 &&
                      transportTierFilter.SentBodies[1].Contains(new string('Z', 64)) &&
                      rep1.Level == 1 && rep1.Verdict != null && rep1.Verdict.VerifiedServiceTier == "default",
                      "ProxyWireProbe SSE round-trips encrypted_content and detects Fast->default tier filtering");

                // Verify pricing integration: Fast requested ($2.480) drops to Standard ($1.240) once Wire Probe confirms default tier!
                prices.Clear();
                var fastReqCall = new Call { Provider = "my_https_proxy", CustomProvider = true, Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", Input = 200000, Cached = 100000, Output = 10000, ServiceTier = "priority" };
                Check(Cost(new[] { fastReqCall }) == "$2.480", "before wire probe: billed at requested Fast 2x");
                health.RecordWireProbeVerdict(rep1.Verdict);
                Check(Cost(new[] { fastReqCall }) == "$1.240", "after wire probe: billed at verified Standard tier");
                health.ClearVerdicts();

                // Scenario B: Model spoofing detected over JSON fallback (gpt-6.3-astra -> gpt-4o-mini) -> L3
                var transportSpoof = new MockWireTransport((turn, body) => new WireHttpResponse
                {
                    StatusCode = 200,
                    ContentType = "application/json",
                    TtfeMs = 320,
                    Body = "{\"id\":\"resp_spoof_1\",\"model\":\"gpt-4o-mini\",\"service_tier\":\"default\",\"output\":[],\"usage\":{\"input_tokens\":1420,\"output_tokens\":12}}"
                });
                var repSpoof = ProxyWireProbe.ExecuteProbe(resolved, "gpt-6.3-astra", "default", transportSpoof, 0);
                Check(repSpoof.Level == 3 && repSpoof.Verdict != null && repSpoof.Verdict.ModelMismatch,
                      "ProxyWireProbe catches upstream response.model spoofing");

                // Scenario C (BUG-7 & #25 item 5): Single-quoted TOML strings, quoted provider keys, "ultrafast" tier filtering & 18-char non-resp_ ID cap
                File.AppendAllText(Path.Combine(cfgDir, "config.toml"),
                    "\n[model_providers.\"my-quoted-proxy\"]\n" +
                    "base_url = 'https://api.example-proxy.test/v1'\n" +
                    "wire_api = 'responses'\n" +
                    "http_headers = { 'X-Proxy-Token' = 'ephemeral-single-quoted' }\n\n" +
                    "[model_providers.'my-single-oauth']\n" +
                    "'requires_openai_auth' = true\n");

                var quotedResolved = ProxyWireProbe.ResolveProviderFromConfig("my-quoted-proxy", cfgDir);
                Check(quotedResolved.Eligible &&
                      quotedResolved.ResponsesEndpointUrl == "https://api.example-proxy.test/v1/responses" &&
                      quotedResolved.Headers["X-Proxy-Token"] == "ephemeral-single-quoted" &&
                      !Reader.IsCustomProvider("my-single-oauth", cfgDir),
                      "BUG-7 single-quoted TOML strings and quoted [model_providers.\"my-proxy\"] keys supported");

                var transportUltra = new MockWireTransport((turn, body) => new WireHttpResponse
                {
                    StatusCode = 200,
                    ContentType = "text/event-stream",
                    TtfeMs = turn == 1 ? 410 : 280,
                    Body = turn == 1 ? sseTurn1 : sseTurn2
                });
                var repUltra = ProxyWireProbe.ExecuteProbe(quotedResolved, "gpt-6.3-astra", "ultrafast", transportUltra, 0);
                Check(repUltra.Level == 1 && repUltra.Headline.Contains("Ultrafast") &&
                      repUltra.Verdict != null && repUltra.Verdict.VerifiedServiceTier == "default",
                      "ProxyWireProbe treats ultrafast alongside fast/priority for tier-filtering detection");

                string overlongId = "chatcmpl-123456789012345678901234567890";
                var transportLongId = new MockWireTransport((turn, body) => new WireHttpResponse
                {
                    StatusCode = 200,
                    ContentType = "application/json",
                    TtfeMs = 210,
                    Body = "{\"id\":\"" + overlongId + "\",\"model\":\"gpt-6.3-astra\",\"service_tier\":\"priority\",\"output\":[],\"usage\":{\"input_tokens\":1420,\"output_tokens\":12}}"
                });
                var repLongId = ProxyWireProbe.ExecuteProbe(quotedResolved, "gpt-6.3-astra", "priority", transportLongId, 0);
                Check(repLongId.Level == 3 &&
                      repLongId.Detail.Contains("ID=" + overlongId.Substring(0, 18) + " ") &&
                      !repLongId.Detail.Contains(overlongId),
                      "ProxyWireProbe truncates echoed non-resp_ ResponseId to at most 18 characters");
            }
            finally
            {
                Environment.SetEnvironmentVariable("PULSE_TEST_PROXY_KEY", null);
            }
        }

        void CheckUIAndRenderCleanScreenshots()
        {
            PulseUpdater.NetworkEnabled = false;
            CheckHealthEngineRules();
            CheckCapabilityProbeV2();
            CheckProxyWireProbeOffline();

            string id = "00000000-1111-2222-3333-444444444444";
            w.Width = 920;
            w.Height = 840;
            following = true;
            foreach (string action in new[] { "Pin", "Mini", "Minimize", "Quit" })
                Cmd(action).Visibility = Visibility.Collapsed;

            // -------------------------------------------------------------------------
            // 1. Direct Subscription Session Screenshots:
            //    - speed-hover.png
            //    - personal-capsule.png
            //    - personal-subscription.png
            //    - direct-subscription-realtime.png
            // -------------------------------------------------------------------------
            prices.Clear();
            var directCalls = new[]
            {
                new Call
                {
                    ThreadId = id, ResponseId = "resp_dir_1", Turn = "dt-1", Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", ResponseModel = "gpt-6.3-astra",
                    Provider = "openai", CustomProvider = false, SawResponseItems = true,
                    Time = DateTime.Today.AddHours(15), Input = 36000, Cached = 34200, Output = 420, Reasoning = 160,
                    Seconds = 7.4, FirstResponseSeconds = 0.95, FirstMessageSeconds = 4.95,
                    LocalThinkingMs = 4000, LocalReasoningTokPerSec = 40.0,
                    LocalStreamSpanMs = 2400, LocalStreamTokens = 260, LocalStreamTokPerSec = 108.3,
                    EncryptedReasoningBytes = 3200, ServiceTier = "priority", Effort = "ultra", PlanType = "pro", PrimaryUsedPct = 18.5
                },
                new Call
                {
                    ThreadId = id, ResponseId = "resp_dir_2", Turn = "dt-1", Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", ResponseModel = "gpt-6.3-astra",
                    Provider = "openai", CustomProvider = false, SawResponseItems = true, SawToolCall = true,
                    Time = DateTime.Today.AddHours(15).AddSeconds(15), Input = 38000, Cached = 36100, Output = 260, Reasoning = 180,
                    Seconds = 11.8, FirstResponseSeconds = 1.05, FirstMessageSeconds = 0, FirstLabel = "工具",
                    LocalThinkingMs = 10000, LocalReasoningTokPerSec = 18.0,
                    EncryptedReasoningBytes = 2800, ServiceTier = "priority", Effort = "ultra", PlanType = "pro", PrimaryUsedPct = 19.0
                },
                new Call
                {
                    ThreadId = id, ResponseId = "resp_dir_3", Turn = "dt-2", Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", ResponseModel = "gpt-6.3-astra",
                    Provider = "openai", CustomProvider = false, SawResponseItems = true, SawToolCall = true,
                    Time = DateTime.Today.AddHours(15).AddSeconds(32), Input = 40000, Cached = 4200, Output = 250, Reasoning = 170,
                    Seconds = 11.6, FirstResponseSeconds = 1.10, FirstMessageSeconds = 0, FirstLabel = "工具",
                    LocalThinkingMs = 10000, LocalReasoningTokPerSec = 17.0,
                    EncryptedReasoningBytes = 2600, ServiceTier = "priority", Effort = "ultra", PlanType = "pro", PrimaryUsedPct = 19.4
                }
            };

            SaveSpeedHoverScreenshot(directCalls[0], "speed-hover");

            data = new Snapshot
            {
                Id = id,
                Title = "普通 Pro 订阅直连会话",
                Provider = "openai",
                CustomProvider = false,
                WindowMatched = true,
                Sessions = new[] { new Session { Id = id, Title = "普通 Pro 订阅直连会话", Label = "今天 15:00", Updated = DateTime.Today } },
                Calls = directCalls,
                ContextLimit = 258400
            };
            InvalidateDiagnosticsCache();
            ResetSessionViews();
            viewSession = id;
            mode = 1;
            page = 2;
            selectedStepNumber = 1;
            Draw();
            Check(capsules[0].Signal.Visibility == Visibility.Visible && capsules[0].SignalText.Text == "算力残血 2/3",
                  "direct subscription capsule shows unified compute slowdown badge");
            SaveCapsuleScreenshot("personal-capsule", 473.0);
            SavePanelScreenshot("personal-subscription");

            page = 0;
            Draw();
            SavePanelScreenshot("direct-subscription-realtime");

            // Clean uncluttered healthy capsule (`capsule.png`: 0 运行中 | 99% | 84.9 t/s | 8.7s)
            var cleanCapsuleCall = new Call
            {
                ThreadId = id, ResponseId = "resp_cap_1", Turn = "tc-1", Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra",
                Provider = "openai", Time = DateTime.Today.AddHours(14).AddMinutes(20),
                Input = 198000, Cached = 186000, Output = 739, Reasoning = 220, EncryptedReasoningBytes = 4200,
                Seconds = 8.7, FirstResponseSeconds = 0.9, FirstMessageSeconds = 8.7,
                LocalThinkingMs = 4500, LocalReasoningTokPerSec = 48.9,
                LocalStreamSpanMs = 4200, LocalStreamTokens = 519, LocalStreamTokPerSec = 123.6,
                ServiceTier = "priority", Effort = "high", PlanType = "pro", PrimaryUsedPct = 12.0
            };
            data = new Snapshot
            {
                Id = id,
                Title = "日常编码与重构会话",
                Provider = "openai",
                Calls = new[] { cleanCapsuleCall },
                ContextLimit = 200000
            };
            InvalidateDiagnosticsCache();
            Meter();
            Check(!capsuleSignalVisible, "healthy L0 capsule hides alert badge by default");
            SaveCapsuleScreenshot("capsule", 343.0);

            // -------------------------------------------------------------------------
            // 2. Active-Turn Alert Capsules:
            //    - signal-memory.png (● 记忆残血)
            //    - signal-live.png (● 硬降智 · 伪造Responses)
            // -------------------------------------------------------------------------
            data = new Snapshot
            {
                Id = id,
                Title = "自定义反代会话",
                Provider = "custom_proxy",
                CustomProvider = true,
                Active = true,
                ActiveTurn = "turn-mem",
                Sessions = new[] { new Session { Id = id, Title = "自定义反代会话", Active = true, Updated = DateTime.Now } },
                ContextLimit = 200000,
                Calls = new[]
                {
                    new Call
                    {
                        ThreadId = id, Provider = "custom_proxy", CustomProvider = true, Turn = "turn-mem", ResponseId = "resp_m_prev",
                        Model = "gpt-6.3-astra", Time = DateTime.Now.AddSeconds(-18), Input = 96000, Cached = 94000, Output = 420, Reasoning = 180,
                        EncryptedReasoningBytes = 3100, Seconds = 6.2, FirstMessageSeconds = 2.4
                    },
                    new Call
                    {
                        ThreadId = id, Provider = "custom_proxy", CustomProvider = true, Turn = "turn-mem", ResponseId = "resp_m_cur",
                        Model = "gpt-6.3-astra", Time = DateTime.Now.AddSeconds(-4), Input = 84200, Cached = 14200, Output = 310, Reasoning = 120,
                        EncryptedReasoningBytes = 1900, Seconds = 5.4, FirstMessageSeconds = 2.1
                    }
                }
            };
            InvalidateDiagnosticsCache();
            Meter();
            Check(capsules[0].SignalText.Text == "记忆残血", "memory crippled capsule badge");
            SaveCapsuleScreenshot("signal-memory", 473.0);

            data = new Snapshot
            {
                Id = id,
                Title = "自定义反代会话",
                Provider = "custom_proxy",
                CustomProvider = true,
                Active = true,
                ActiveTurn = "turn-hard",
                Sessions = new[] { new Session { Id = id, Title = "自定义反代会话", Active = true, Updated = DateTime.Now } },
                ContextLimit = 200000,
                Calls = new[]
                {
                    new Call
                    {
                        ThreadId = id, Provider = "custom_proxy", CustomProvider = true, Turn = "turn-hard", ResponseId = "chatcmpl-fake-8821",
                        Model = "gpt-6.3-astra", RequestedModel = "gpt-6.3-astra", Effort = "xhigh", SawResponseItems = true,
                        Time = DateTime.Now.AddSeconds(-3), Input = 124000, Cached = 18000, Output = 285, Reasoning = 140,
                        EncryptedReasoningBytes = 0, Seconds = 6.8, FirstMessageSeconds = 2.9
                    }
                }
            };
            InvalidateDiagnosticsCache();
            Meter();
            Check(capsules[0].SignalText.Text == "硬降智 · 伪造Responses", "hard degraded capsule badge");
            SaveCapsuleScreenshot("signal-live", 488.0);

            // -------------------------------------------------------------------------
            // 3. 36-Step Unified Health Showcase:
            //    - call-details.png (overview with 5-pill bar)
            //    - step-protocol.png (Step #36 硬降智 · 伪造Responses forensic drawer)
            //    - step-memory.png (Step #35 记忆残血 forensic drawer)
            //    - step-slowdown.png (Step #34 算力残血 2/3 forensic drawer)
            //    - realtime.png (Real-Time Monitor page)
            //    - usage.png (Usage statistics & model ranking)
            //    - settings.png (Control Center with GitHub updater, Blind Probe v2 & Wire Probe)
            // -------------------------------------------------------------------------
            var showcaseCalls = new Call[36];
            for (int i = 0; i < 36; i++)
            {
                int step = i + 1;
                string turnId = step >= 34 ? "turn-s-11" : ("turn-s-" + (i / 3));
                bool isTool = (step == 33 || step == 34 || step == 27);
                string modelName = (step % 11 == 0 && step < 30) ? "gpt-6.2" : "gpt-6.3-astra";

                long inp = 92000 + i * 2400;
                long cac = inp - 1800 - (i % 3) * 240;
                long rsn = 150 + (i % 4) * 35;
                long vis = isTool ? 95 : (340 + (i % 5) * 42);
                int encBytes = (int)(rsn * 38);
                string respId = "resp_sc_" + step;
                double secs = 6.2 + (i % 4) * 0.7;
                double firstResp = 0.85 + (i % 3) * 0.15;
                double firstMsg = isTool ? 0 : (2.3 + (i % 3) * 0.35);
                long? thinkMs = (long)Math.Round(rsn / (48.0 + (i % 5) * 3.2) * 1000.0);
                double? rsnTps = Math.Round(rsn / (thinkMs.Value / 1000.0), 1);
                long? streamMs = isTool ? (long?)null : (long)Math.Round(vis / (92.0 + (i % 4) * 4.5) * 1000.0);
                int streamTok = isTool ? 0 : (int)vis;
                double? streamTps = isTool ? (double?)null : Math.Round(vis / (streamMs.Value / 1000.0), 1);

                if (step == 30)
                {
                    // Single-step cache cliff (L1 单步缓存骤降)
                    cac = (long)(inp * 0.24);
                }
                else if (step == 33 || step == 34)
                {
                    // Fast reasoning slowdown: step 33 -> L1 Fast 思考掉速 (1/3), step 34 -> L2 算力残血 2/3
                    rsn = step == 34 ? 240 : 210;
                    vis = 95;
                    encBytes = (int)(rsn * 36);
                    double slowRate = step == 34 ? 15.6 : 16.4;
                    thinkMs = (long)Math.Round(rsn / slowRate * 1000.0);
                    rsnTps = slowRate;
                    secs = step == 34 ? 16.8 : 13.9;
                }
                else if (step == 35)
                {
                    // Same-turn uncompacted input drop (M1 L2 记忆残血): turn-s-11 drops from step 34's 171,200 down to 156,400 (-14,800 tok) & cache drops to 31.2%!
                    inp = 156400;
                    cac = 48800;
                    rsn = 165;
                    vis = 380;
                    encBytes = 5800;
                    thinkMs = 3100;
                    rsnTps = 53.2;
                    streamMs = 4100;
                    streamTok = 380;
                    streamTps = 92.7;
                    secs = 7.9;
                    firstMsg = 3.8;
                }
                else if (step == 36)
                {
                    // H3a Stateless ChatCompletions-translated proxy (L3 硬降智 · 伪造Responses): non-resp_ ID + 0 B ciphertext!
                    turnId = "turn-s-12";
                    respId = "chatcmpl-proxy-fallback-36";
                    inp = 162000;
                    cac = 22400;
                    rsn = 148;
                    vis = 290;
                    encBytes = 0;
                    thinkMs = 3400;
                    rsnTps = 43.5;
                    streamMs = 3500;
                    streamTok = 290;
                    streamTps = 82.9;
                    secs = 7.8;
                    firstMsg = 4.2;
                }

                showcaseCalls[i] = new Call
                {
                    ThreadId = id,
                    Provider = "custom_proxy",
                    CustomProvider = true,
                    Turn = turnId,
                    ResponseId = respId,
                    Model = modelName,
                    RequestedModel = modelName,
                    ResponseModel = modelName,
                    Time = DateTime.Today.AddHours(14).AddMinutes(10).AddSeconds(45 * i),
                    Input = inp,
                    Cached = cac,
                    Output = rsn + vis,
                    Reasoning = rsn,
                    Seconds = secs,
                    FirstResponseSeconds = firstResp,
                    FirstMessageSeconds = firstMsg,
                    FirstLabel = isTool ? "工具" : "",
                    FirstNote = isTool ? "本步为工具调用步骤，无可见正文，已通过思考区间独立测得思考速率。" : null,
                    LocalThinkingMs = step == 27 ? null : thinkMs,
                    LocalReasoningTokPerSec = step == 27 ? null : rsnTps,
                    LocalStreamSpanMs = step == 27 ? null : streamMs,
                    LocalStreamTokens = step == 27 ? 0 : streamTok,
                    LocalStreamTokPerSec = step == 27 ? null : streamTps,
                    EncryptedReasoningBytes = encBytes,
                    SawResponseItems = true,
                    SawToolCall = isTool,
                    ServiceTier = "priority",
                    Effort = "xhigh",
                    PlanType = "pro",
                    PrimaryUsedPct = Math.Round(14.0 + i * 0.4, 1)
                };
            }

            data = new Snapshot
            {
                Id = id,
                Title = "客户端协议与健康取证 · 示例会话",
                Provider = "custom_proxy",
                CustomProvider = true,
                WindowMatched = true,
                Sessions = new[] { new Session { Id = id, Title = "客户端协议与健康取证 · 示例会话", Label = "今天 14:10", Updated = DateTime.Today } },
                Calls = showcaseCalls,
                ContextLimit = 258400
            };
            InvalidateDiagnosticsCache();
            ResetSessionViews();
            viewSession = id;
            showProtocol = true;
            mode = 1;
            page = 2;
            selectedStepNumber = -1;
            healthFilter = 0;
            Draw();

            var allRows = FilteredDetailsBase();
            Check(allRows.Count == 36, "showcase all 36 steps");
            var filterBar = (DockPanel)((StackPanel)heading.Content).Children.OfType<Border>().First().Child;
            var pillButtons = filterBar.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
            Check(pillButtons.Length == 5, "unified 5-pill health bar");
            Check(StepHealth(allRows[35].EffectiveInfo) == 4 && allRows[35].EffectiveInfo.CapsuleText == "硬降智 · 伪造Responses" &&
                  StepHealth(allRows[34].EffectiveInfo) == 3 && allRows[34].EffectiveInfo.CapsuleText == "记忆残血" &&
                  StepHealth(allRows[33].EffectiveInfo) == 3 && allRows[33].EffectiveInfo.CapsuleText == "算力残血 2/3" &&
                  StepHealth(allRows[32].EffectiveInfo) == 2 && allRows[32].EffectiveInfo.CapsuleText == "Fast 思考掉速" &&
                  StepHealth(allRows[29].EffectiveInfo) == 2 && allRows[29].EffectiveInfo.CapsuleText == "单步缓存骤降",
                  "all 5 health tiers accurately classified on 36-step showcase");

            // Verify workbook export & sorting
            string xlsxPath = Path.Combine(PulseUpdater.OverrideDataDir, "test.xlsx");
            WriteWorkbook(xlsxPath, FilteredDetails());
            Check(File.Exists(xlsxPath), "workbook export");
            foreach (int key in new[] { SortReasoning, SortText, SortQueue, 3, 4 })
            {
                sortKey = key;
                descending = true;
                var copy = allRows.ToList();
                copy.Sort(DetailOrder);
                var vals = copy.Select(r => TimingMetric(r, key)).ToArray();
                int validCount = vals.Count(v => v.HasValue);
                Check(!vals.Skip(validCount).Any(v => v.HasValue), "sort key " + key + " places missing measurements last");
            }
            sortKey = -1;
            descending = true;
            Draw();
            SavePanelScreenshot("call-details");

            selectedStepNumber = 36;
            Draw();
            Check(TipText(body).Contains("[日志实证]") && TipText(body).Contains("伪造Responses"),
                  "forensic drawer uses [日志实证] chips and client-side protocol verdict");
            SavePanelScreenshot("step-protocol");

            selectedStepNumber = 35;
            Draw();
            SavePanelScreenshot("step-memory");

            selectedStepNumber = 34;
            Draw();
            SavePanelScreenshot("step-slowdown");

            selectedStepNumber = -1;
            page = 0;
            Draw();
            SavePanelScreenshot("realtime");

            page = 1;
            Draw();
            SavePanelScreenshot("usage");

            // Settings / Control Center (`settings.png`) with clean GitHub check timestamp & v2 verification tools
            File.WriteAllText(Path.Combine(PulseUpdater.OverrideDataDir, "config.toml"),
                "[model_providers.custom_proxy]\nbase_url = \"https://proxy.example.com/v1\"\nhttp_headers = { Authorization = \"Bearer example\" }\n");
            updater.InjectManifestForTest(new PulseReleaseManifest { Version = PulseUpdater.CurrentVersion });
            check = new CheckSet(2026);
            lastCheck = "就绪 · 点击“新题组并复制”将 6 道状态追踪题发送给当前会话，自动捕获单行回复并校验推理密文。";
            lastCheckColor = Text2;
            latestWireReport = null;
            page = 3;
            Draw();
            Check(TipText(body).Contains("GitHub") && TipText(body).Contains("custom_proxy"), "clean GitHub and wire probe display in Control Center");
            SavePanelScreenshot("settings");

            // -------------------------------------------------------------------------
            // 4. 107-Step Tool-Calls Session (`tool-calls.png`)
            // -------------------------------------------------------------------------
            var toolRows = Enumerable.Range(0, 107).Select(k =>
            {
                int step = k + 1;
                long inp = 168000 + Math.Max(0, step - 90) * 1600;
                long cac = (long)Math.Round(inp * (step == 101 ? 0.978 : step == 97 ? 0.984 : 0.994));
                long rsn = step == 107 ? 140 : step == 106 ? 151 : step == 105 ? 110 : step == 104 ? 98 : step == 103 ? 112 : step == 102 ? 223 : step == 101 ? 168 : step == 100 ? 177 : step == 99 ? 120 : step == 98 ? 115 : step == 97 ? 162 : step == 96 ? 158 : 96;
                long oth = step == 107 ? 620 : step == 106 ? 308 : step == 105 ? 115 : step == 104 ? 92 : step == 103 ? 354 : step == 102 ? 195 : step == 101 ? 293 : step == 100 ? 154 : step == 99 ? 120 : step == 98 ? 464 : step == 97 ? 267 : step == 96 ? 325 : 110;
                bool slow = (step == 101 || step == 100 || step == 97 || step == 96);
                double rsnRate = slow ? (step == 101 ? 16.7 : step == 100 ? 18.9 : step == 97 ? 18.5 : 19.4) : (32.0 + (step % 6) * 2.8);
                long thinkMs = (long)Math.Round(rsn / rsnRate * 1000.0);
                double secs = Math.Round(thinkMs / 1000.0 + 2.4 + (step % 4) * 0.6, 1);
                return new Call
                {
                    ThreadId = id,
                    ResponseId = "resp_tool_" + step,
                    Turn = "turn-tool-1",
                    Model = "gpt-6.3-astra",
                    RequestedModel = "gpt-6.3-astra",
                    ResponseModel = "gpt-6.3-astra",
                    CustomProvider = false,
                    Provider = "openai",
                    Time = DateTime.Today.AddHours(1).AddMinutes(9).AddSeconds(Math.Max(0, step - 90) * 14),
                    Input = inp,
                    Cached = cac,
                    Output = rsn + oth,
                    Reasoning = rsn,
                    Seconds = secs,
                    FirstResponseSeconds = 0.88 + (step % 4) * 0.12,
                    FirstMessageSeconds = 0,
                    FirstLabel = "工具",
                    LocalThinkingMs = thinkMs,
                    LocalReasoningTokPerSec = rsnRate,
                    EncryptedReasoningBytes = (int)(rsn * 38),
                    SawResponseItems = true,
                    SawToolCall = true,
                    ServiceTier = "priority",
                    Effort = "xhigh",
                    PlanType = "pro",
                    PrimaryUsedPct = 24.5
                };
            }).ToArray();

            data = new Snapshot
            {
                Id = id,
                Title = "长会话工具调用 · 示例会话",
                Provider = "openai",
                CustomProvider = false,
                WindowMatched = true,
                Sessions = new[] { new Session { Id = id, Title = "长会话工具调用 · 示例会话", Label = "今天 01:12", Updated = DateTime.Today } },
                Calls = toolRows,
                ContextLimit = 258400
            };
            InvalidateDiagnosticsCache();
            ResetSessionViews();
            viewSession = id;
            selectedStepNumber = -1;
            healthFilter = 0;
            page = 2;
            mode = 1;
            Draw();
            SavePanelScreenshot("tool-calls");

            // Verify all 15 target screenshots exist and are non-empty!
            string[] expectedShots = new[]
            {
                "capsule", "personal-capsule", "signal-live", "signal-memory", "speed-hover",
                "personal-subscription", "direct-subscription-realtime", "call-details", "realtime",
                "step-protocol", "step-memory", "step-slowdown", "tool-calls", "usage", "settings"
            };
            foreach (string s in expectedShots)
            {
                var fi = new FileInfo(DocsScreenshotPath(s));
                Check(fi.Exists && fi.Length > 2048, "generated clean screenshot " + s + ".png (" + fi.Length + " B)");
            }
        }

        [STAThread]
        public static int TestMain(string[] args = null)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ChatGPTPulseTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            WriteDocsScreenshots = args != null && args.Any(a => String.Equals(a, "--screenshots", StringComparison.OrdinalIgnoreCase));
            PulseUpdater.NetworkEnabled = false;
            PulseUpdater.OverrideDataDir = tempDir;
            string prevCodexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            Environment.SetEnvironmentVariable("CODEX_HOME", tempDir);
            try
            {
                var app = new Application();
                var panel = new PanelApp();
                panel.CheckUIAndRenderCleanScreenshots();
                return 0;
            }
            catch (Exception e)
            {
                Console.WriteLine(e.ToString());
                return 1;
            }
            finally
            {
                WriteDocsScreenshots = false;
                Environment.SetEnvironmentVariable("CODEX_HOME", prevCodexHome);
                PulseUpdater.OverrideDataDir = null;
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }
    }

    class CheckApp
    {
        [STAThread]
        public static int Main(string[] args)
        {
            return PanelApp.TestMain(args);
        }
    }
}
