using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Pulse
{
    internal static class ReaderTests
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static DateTime epoch = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddMinutes(-2).ToUnixTimeMilliseconds()).UtcDateTime;
        static string root;

        static void Check(bool ok, string note)
        {
            if (!ok) throw new Exception("FAIL " + note);
            Console.WriteLine("OK " + note);
        }

        static string Row(int n, string kind, object payload)
        {
            return Json.Serialize(new
            {
                timestamp = epoch.AddSeconds(n).ToString("o", CultureInfo.InvariantCulture),
                type = kind,
                payload = payload
            }) + "\n";
        }

        static string Log(string id) { return Path.Combine(root, "sessions", "rollout-fixture-" + id + ".jsonl"); }

        static string Header(string id, string provider, string source)
        {
            return Row(0, "session_meta", new { id = id, model_provider = provider, source = "vscode", thread_source = source });
        }

        static string Start(string turn)
        {
            return Row(1, "event_msg", new { type = "task_started", turn_id = turn, model_context_window = 200000 });
        }

        static string Usage(string id, string turn, string response, int n)
        {
            return Row(n, "token_usage_record", new
            {
                thread_id = id,
                turn_id = turn,
                response_id = response,
                model = "test",
                usage = new { input_tokens = 1500, cached_input_tokens = 1000, output_tokens = 40, reasoning_output_tokens = 5 },
                thread_token_usage = new { total_tokens = n * 1540 }
            });
        }

        static string Checkpoint(int n)
        {
            return Row(n, "event_msg", new
            {
                type = "token_count",
                info = new
                {
                    total_token_usage = new { total_tokens = n * 1540 },
                    last_token_usage = new { input_tokens = 1500, cached_input_tokens = 1000, output_tokens = 40, reasoning_output_tokens = 5 }
                }
            });
        }

        static string NewId() { return Guid.NewGuid().ToString("D"); }

        static void RunFixtures()
        {
            Directory.CreateDirectory(Path.Combine(root, "sessions"));
            string a = NewId(), b = NewId(), child = NewId(), imported = NewId(), empty = NewId();
            string local = Header(a, "openai", "user") + Start("a1") +
                Row(2, "event_msg", new
                {
                    type = "item_completed",
                    item = new { type = "AgentMessage" },
                    content_token_count = 12,
                    started_at_ms = new DateTimeOffset(epoch.AddSeconds(2)).ToUnixTimeMilliseconds()
                }) +
                Usage(a, "a1", "resp_a1", 3) + Checkpoint(3) + Usage(a, "a1", "resp_a1", 3) + Usage(b, "b1", "foreigndata", 4) +
                Row(4, "event_msg", new { type = "task_complete", turn_id = "a1" });
            File.WriteAllText(Log(a), local, Utf8);
            File.WriteAllText(Log(b), Header(b, "custom_proxy_alpha", "user") + Start("b1") + Usage(b, "b1", "resp_b1", 5) +
                Row(6, "response_item", new { type = "function_call_output", output = new string('a', 153600) }), Utf8);
            File.WriteAllText(Log(child), Header(child, "custom_proxy", "subagent") + Start("c1"), Utf8);
            File.WriteAllText(Log(imported), Header(imported, "openai", "user") + Start("external-import-turn-sync"), Utf8);
            File.WriteAllText(Log(empty), Header(empty, "unknown", "user"), Utf8);
            File.SetLastWriteTimeUtc(Log(a), epoch.AddDays(-2));
            for (int i = 0; i < 130; i++)
            {
                string id = NewId();
                File.WriteAllText(Log(id), Header(id, "openai", "user"), Utf8);
            }
            string index = Path.Combine(root, "session_index.jsonl");
            File.WriteAllText(index, Json.Serialize(new { id = a, thread_name = "历史窗口 A" }) + "\n" +
                Json.Serialize(new { id = b, thread_name = "运行窗口 B" }) + "\n", Utf8);

            var reader = new Reader(Path.Combine(root, "sessions"));
            var one = new IntPtr(101);
            var two = new IntPtr(102);
            var target = a;
            reader.WindowResolver = delegate(IntPtr hwnd) { return hwnd == one ? target : hwnd == two ? b : null; };
            var view = reader.Read(null, one);
            Check(view.WindowMatched && view.Id == a && view.Title == "历史窗口 A" && !view.Active && !view.CustomProvider,
                "idle thread selected instead of newer active thread");
            Check(view.Sessions.Length == 133 && view.Sessions.Count(x => x.Active) == 1 && view.Sessions.Single(x => x.Active).Id == b,
                "all histories indexed; subagent and external import excluded; long tool result retains active state");
            Check(view.Calls.Length == 1 && view.Calls[0].ThreadId == a && !view.Calls[0].CustomProvider && view.Calls[0].Output == 40
                && view.Calls[0].Seconds == 2 && view.Calls[0].FirstMessageSeconds == 1 && view.ContextLimit == 200000,
                "exact identity, no foreign records, no double counting, timing bounds");
            var other = reader.Read(null, two);
            Check(other.Id == b && other.CustomProvider && other.Active && other.Calls.Single().CustomProvider &&
                other.Calls.Single().ResponseId == "resp_b1", "second window tracks custom provider independently");
            Check(other.ActiveModel == "test" && other.ActiveStartMs == new DateTimeOffset(other.Calls.Last().Time).ToUnixTimeMilliseconds(),
                "latest local usage bounds the next request");
            File.AppendAllText(Log(b), Row(9, "event_msg", new { type = "task_started", turn_id = "b2" }), Utf8);
            Check(String.IsNullOrEmpty(reader.Read(null, two).ActiveModel), "new turn does not inherit last model");
            File.AppendAllText(Log(b), Row(10, "turn_context", new { turn_id = "b2", model = "second" }), Utf8);
            other = reader.Read(null, two);
            Check(other.ActiveModel == "second" && other.ActiveStartMs == new DateTimeOffset(epoch.AddSeconds(9)).ToUnixTimeMilliseconds(),
                "first pending response uses current turn context");
            File.AppendAllText(Log(b), Row(11, "event_msg", new { type = "task_started" }) + Row(12, "turn_context", new { turn_id = "b3", model = "third" }), Utf8);
            Check(reader.Read(null, two).ActiveStartMs == 0, "synthetic start cannot bind an active turn timestamp");
            Check(reader.Read(a, two).Id == a, "manual selection takes priority");
            Check(reader.Read(null, new IntPtr(103)).Id == null, "unrecognized window never inherits background data");
            target = empty;
            var none = reader.Read(null, one);
            Check(none.Id == empty && !none.CustomProvider && none.Calls.Length == 0, "empty local window stays empty");
            target = a;
            File.AppendAllText(Log(a), Start("a2") + Usage(a, "a2", "resp_a2", 8).TrimEnd('\n'), Utf8);
            view = reader.Read(null, one);
            Check(view.Active && view.Calls.Length == 1, "partial line deferred; unseen invalid tail not counted");
            File.AppendAllText(Log(a), "\n" + Row(9, "event_msg", new { type = "turn_aborted", turn_id = "a2" }), Utf8);
            File.AppendAllText(index, Json.Serialize(new { id = a, thread_name = "新标题 A" }) + "\n", Utf8);
            view = reader.Read(null, one);
            Check(!view.Active && view.Calls.Length == 2 && view.Title == "新标题 A", "append after switching, title rename, aborted turn");
            File.WriteAllText(Log(a), Header(a, "unknown", "user") + Start("legacy") + Checkpoint(2) + Checkpoint(2), Utf8);
            view = reader.Read(null, one);
            Check(view.Calls.Length == 1 && !view.CustomProvider && view.Calls[0].Turn == "legacy", "truncated file reset and legacy dedup");
            int resolution = 0;
            reader.WindowResolver = delegate(IntPtr h) { return resolution++ == 0 ? a : b; };
            var switched = reader.Read(null, one);
            Check(switched.Id == b && switched.Calls.All(c => c.ThreadId == b), "same HWND changed during read, last stable thread wins");
            reader.WindowResolver = delegate(IntPtr h) { return ++resolution % 2 == 0 ? a : b; };
            var unstable = reader.Read(null, one);
            Check(unstable.Id == null && !unstable.CustomProvider && unstable.Calls.Length == 0, "rapid switching drops stale results");

            var names = new Dictionary<string, string> { { a, "A" }, { b, "B" } };
            Check(WindowSession.Match("B", null, a, false, names) == b, "per-HWND document beats another window's route");
            names[b] = "A";
            Check(WindowSession.Match("A", null, a, false, names) == null, "duplicate titles across windows remain unresolved");
            Check(WindowSession.Match("A", null, a, true, names) == a && WindowSession.ThreadId("\"/local/" + a + "\"") == a,
                "single-window exact local route resolves ambiguous names");
            Check(WindowSession.Match("A", "/local/" + b, a, false, names) == b &&
                WindowSession.Match("Settings", null, a, true, names) == null &&
                WindowSession.Match("ChatGPT", "/new", a, true, names) == null, "explicit route wins; unknown document fails closed");

            File.WriteAllText(Path.Combine(root, "config.toml"),
                "[model_providers.oauth_mirror]\nrequires_openai_auth = true\n\n[model_providers.custom_proxy]\nbase_url = \"https://proxy.example.com/v1\"\n", Utf8);
            Check(!Reader.IsCustomProvider("openai", root) && !Reader.IsCustomProvider("", root) &&
                !Reader.IsCustomProvider("unknown", root) && !Reader.IsCustomProvider("oauth_mirror", root) &&
                Reader.IsCustomProvider("custom_proxy", root) && Reader.IsCustomProvider("unlisted_proxy", root),
                "generic custom provider classification honors config.toml requires_openai_auth");
        }

        static void TimingFixtures()
        {
            var priorRoot = root;
            root = Path.Combine(root, "timing");
            Directory.CreateDirectory(Path.Combine(root, "sessions"));
            var id = NewId();
            Func<int, string, int, string> message = (time, turn, started) => Row(time, "event_msg", new
            {
                type = "item_completed",
                thread_id = id,
                turn_id = turn,
                item = new { type = "AgentMessage" },
                content_token_count = 8,
                started_at_ms = new DateTimeOffset(epoch.AddSeconds(started)).ToUnixTimeMilliseconds()
            });
            var log = Header(id, "openai", "user") + Start("a") +
                message(3, "a", 2) + Row(4, "response_item", new { type = "custom_tool_call" }) + Usage(id, "a", "resp_1", 5) + Checkpoint(5) +
                Row(6, "response_item", new { type = "reasoning" }) +
                Json.Serialize(new
                {
                    timestamp = epoch.AddSeconds(7).ToString("o"),
                    ordinal = 1592,
                    type = "response_item",
                    payload = new { type = "custom_tool_call" }
                }) + "\n" + Usage(id, "a", "resp_2", 8) + Checkpoint(8) +
                Row(9, "response_item", new { type = "function_call_output" }) + message(10, "foreign", 9) +
                Usage(id, "a", "resp_3", 11) +
                Row(12, "token_usage_record", new
                {
                    thread_id = id,
                    turn_id = "a",
                    response_id = "resp_4",
                    usage = new { input_tokens = 1, output_tokens = 9, reasoning_output_tokens = 9 }
                }) +
                message(13, "a", 8) + Usage(id, "a", "resp_5", 14) +
                Row(15, "response_item", new { type = "function_call" }) + Usage(id, "a", "resp_6", 16) +
                Row(17, "response_item", new { type = "message", role = "assistant" }) + Usage(id, "a", "resp_7", 18) +
                message(19, "a", 19) + Usage(id, "b", "resp_8", 20);
            File.WriteAllText(Log(id), log, Utf8);
            var calls = new Reader(Path.Combine(root, "sessions")).Read(id).Calls;
            Check(calls.Length == 8 && calls[0].FirstMessageSeconds == 1 && calls[0].FirstNote.Contains("本机") &&
                calls.Skip(1).All(x => x.FirstMessageSeconds == 0), "text plus tool has first timing, no reuse on later steps");
            Check(calls[1].FirstLabel == "工具" && calls[5].FirstLabel == "工具" && calls[2].FirstLabel == "—",
                "both tool types recognized, tool results and foreign messages ignored");
            Check(calls[3].FirstLabel == "思考" && calls[4].FirstLabel == "缺计时" && calls[6].FirstLabel == "缺计时",
                "reasoning only, out-of-range timing and missing starts distinguished");
            Check(calls[7].FirstLabel == "—", "cross-turn unscoped timing discarded");
            root = priorRoot;
        }

        static void DirectSubscriptionStreamingFixtures()
        {
            var priorRoot = root;
            root = Path.Combine(root, "direct-sub");
            Directory.CreateDirectory(Path.Combine(root, "sessions"));
            var id = NewId();
            Func<int, long> msAt = sec => new DateTimeOffset(epoch.AddSeconds(sec)).ToUnixTimeMilliseconds();
            var log = Header(id, "openai", "user") +
                Start("t1") +
                Row(1, "turn_context", new { turn_id = "t1", model = "gpt-6.3-astra", effort = "ultra" }) +
                Row(1, "event_msg", new { type = "thread_settings_applied", thread_settings = new { model = "gpt-6.3-astra", service_tier = "priority", reasoning_effort = "ultra", model_provider_id = "openai" } }) +
                Row(1, "event_msg", new { type = "item_completed", thread_id = id, turn_id = "t1", item = new { type = "UserMessage" }, started_at_ms = msAt(1), completed_at_ms = msAt(1) }) +
                Row(6, "event_msg", new { type = "item_completed", thread_id = id, turn_id = "t1", item = new { type = "Reasoning" }, started_at_ms = msAt(2), completed_at_ms = msAt(6) }) +
                Row(6, "response_item", new { type = "reasoning", encrypted_content = new string('E', 2048) }) +
                Row(8, "event_msg", new { type = "item_completed", thread_id = id, turn_id = "t1", item = new { type = "AgentMessage" }, content_token_count = 200, started_at_ms = msAt(6), completed_at_ms = msAt(8) }) +
                Row(8, "token_usage_record", new { thread_id = id, turn_id = "t1", response_id = "resp_ds_1", model = "gpt-6.3-astra", usage = new { input_tokens = 24000, cached_input_tokens = 22000, output_tokens = 360, reasoning_output_tokens = 160 }, turn_token_usage = new { reasoning_output_tokens = 160 }, thread_token_usage = new { total_tokens = 24360 } }) +
                Row(8, "event_msg", new { type = "token_count", rate_limits = new { plan_type = "pro", primary = new { used_percent = 14.5 } }, info = new { total_token_usage = new { total_tokens = 24360 } } }) +
                Row(14, "compacted", new { window_number = 2 }) +
                Row(15, "response_item", new { type = "custom_tool_call_output", output = "ok" }) +
                Row(20, "event_msg", new { type = "item_completed", thread_id = id, turn_id = "t1", item = new { type = "Reasoning" }, started_at_ms = msAt(16), completed_at_ms = msAt(20) }) +
                Row(20, "response_item", new { type = "reasoning", encrypted_content = new string('R', 1024) }) +
                Row(21, "response_item", new { type = "custom_tool_call", name = "exec_command" }) +
                Row(21, "token_usage_record", new { thread_id = id, turn_id = "t1", response_id = "resp_ds_2", model = "gpt-6.3-astra", usage = new { input_tokens = 25000, cached_input_tokens = 24000, output_tokens = 190, reasoning_output_tokens = 120 }, turn_token_usage = new { reasoning_output_tokens = 280 }, thread_token_usage = new { total_tokens = 49550 } });
            File.WriteAllText(Log(id), log, Utf8);
            var reader = new Reader(Path.Combine(root, "sessions"));
            var snap = reader.Read(id);
            Check(!snap.CustomProvider && snap.Calls.Length == 2, "direct subscription session parsed without proxy flag");
            var c1 = snap.Calls[0];
            Check(c1.FirstResponseSeconds == 1.0 && c1.FirstMessageSeconds == 5.0 &&
                  c1.LocalThinkingMs == 4000 && c1.LocalReasoningTokPerSec == 40.0 &&
                  c1.LocalStreamSpanMs == 2000 && c1.LocalStreamTokPerSec == 100.0 &&
                  c1.EncryptedReasoningBytes == 2048 && c1.SawResponseItems && c1.ServiceTier == "priority" &&
                  c1.Effort == "ultra" && c1.PlanType == "pro" && c1.PrimaryUsedPct == 14.5,
                  "direct subscription decouples first response from thinking and extracts pure decode rates + plan/tier");
            var c2 = snap.Calls[1];
            Check(c2.FirstLabel == "工具" && c2.FirstResponseSeconds == 1.0 && !c2.FirstResponseFromTool &&
                  c2.LocalThinkingMs == 4000 && c2.LocalReasoningTokPerSec == 30.0 && c2.ContextCompacted &&
                  c2.EncryptedReasoningBytes == 1024 && c2.TurnReasoningTokens == 280 && c2.TurnEncryptedReasoningBytes == 3072 &&
                  c2.SawToolCall && c2.PlanType == "pro" && !c2.PrimaryUsedPct.HasValue,
                  "tool step strips 7s local tool execution gap, accumulates turn reasoning/ciphertext and flags compaction");

            Func<int, string, string, int, double, string> limits = (sec, turn, plan, total, used) =>
                Row(sec, "event_msg", new
                {
                    type = "token_count",
                    turn_id = turn,
                    rate_limits = new { plan_type = plan, primary = new { used_percent = used } },
                    info = new { total_token_usage = new { total_tokens = total } }
                });
            File.AppendAllText(Log(id), limits(21, "t1", "pro", 49550, 18.0) +
                limits(22, "t1", "pro", 49550, 18.2), Utf8);
            snap = reader.Read(id);
            Check(snap.Calls[0].PrimaryUsedPct == 14.5 && snap.Calls[1].PrimaryUsedPct == 18.2 &&
                  !c2.PrimaryUsedPct.HasValue, "nearby quota update replaces only the matched step and preserves earlier snapshots");
            File.AppendAllText(Log(id),
                limits(22, "t1", "plus", 24360, 20) + limits(22, "t1", "plus", 24360, 22) +
                limits(22, "other", "plus", 49550, 23) +
                Row(22, "event_msg", new
                {
                    type = "token_count",
                    response_id = "resp_ds_1",
                    rate_limits = new { primary = new { used_percent = 24 } },
                    info = new { total_token_usage = new { total_tokens = 49550 } }
                }) +
                Row(22, "event_msg", new
                {
                    type = "token_count",
                    model_provider = "custom_proxy",
                    rate_limits = new { primary = new { used_percent = 25 } },
                    info = new { total_token_usage = new { total_tokens = 49550 } }
                }) +
                Row(22, "event_msg", new { type = "token_count", rate_limits = new { primary = new { used_percent = 26 } } }) +
                Row(23, "event_msg", new { type = "task_started", turn_id = "t2" }) +
                limits(23, "t2", "plus", 49550, 27) + Usage(id, "t2", "resp_ds_3", 36) +
                limits(42, "t2", "plus", 36 * 1540, 28), Utf8);
            snap = reader.Read(id);
            Check(snap.Calls.Length == 3 && snap.Calls[1].PrimaryUsedPct == 18.2 && snap.Calls[1].PlanType == "pro" &&
                  snap.Calls[2].PlanType == "pro" && !snap.Calls[2].PrimaryUsedPct.HasValue,
                  "mismatched, unbound, cross-turn and stale checkpoints cannot attach quota to a different response");
            File.AppendAllText(Log(id), Row(42, "event_msg", new
            {
                type = "thread_settings_applied",
                thread_settings = new { service_tier = (string)null }
            }) + Usage(id, "t2", "resp_no_tier", 43), Utf8);
            var cleared = reader.Read(id).Calls.Last();
            Check(cleared.ServiceTier == "" && cleared.Effort == "ultra" && cleared.PlanType == "pro",
                "explicitly cleared tier does not carry Fast into later steps");

            // Mid-session provider switch via Codex 0.177-0.180 thread_settings.model_provider_id!
            File.AppendAllText(Log(id), Row(43, "event_msg", new
            {
                type = "thread_settings_applied",
                thread_settings = new { model_provider_id = "custom_proxy_beta", service_tier = "default", reasoning_effort = "high", model = "gpt-6.3-astra" }
            }) +
                Row(44, "token_usage_record", new
                {
                    thread_id = id,
                    turn_id = "t2",
                    response_id = "resp_px_1",
                    model = "gpt-4o-mini",
                    usage = new { input_tokens = 12000, cached_input_tokens = 10000, output_tokens = 180, reasoning_output_tokens = 0 },
                    thread_token_usage = new { total_tokens = 99999 }
                }) +
                Row(45, "token_usage_record", new
                {
                    thread_id = id,
                    turn_id = "t1",
                    model_provider = "openai",
                    response_id = "resp_ds_1",
                    usage = new { input_tokens = 24000, output_tokens = 360 }
                }), Utf8);
            snap = reader.Read(id);
            var switchedCall = snap.Calls.Last();
            Check(snap.CustomProvider && snap.Provider == "custom_proxy_beta" && switchedCall.CustomProvider &&
                  switchedCall.PlanType == "" && switchedCall.ServiceTier == "default" && switchedCall.Effort == "high" &&
                  switchedCall.RequestedModel == "gpt-6.3-astra" && switchedCall.ResponseModel == "gpt-4o-mini" &&
                  switchedCall.Model == "gpt-6.3-astra" && !switchedCall.PrimaryUsedPct.HasValue &&
                  snap.Calls[0].ServiceTier == "priority",
                  "thread_settings.model_provider_id switch tracked and RequestedModel preserved separately from ResponseModel");

            var legacy = NewId();
            File.WriteAllText(Log(legacy), Header(legacy, "openai", "user") + Start("old") +
                Row(3, "event_msg", new
                {
                    type = "token_count",
                    rate_limits = new { plan_type = "plus", primary = new { used_percent = 0 } },
                    info = new
                    {
                        total_token_usage = new { total_tokens = 4620 },
                        last_token_usage = new { input_tokens = 1500, output_tokens = 40 }
                    }
                }) +
                Usage(legacy, "old", "resp_real", 3), Utf8);
            var final = reader.Read(legacy).Calls.Single();
            Check(final.ResponseId == "resp_real" && final.PlanType == "plus" && final.PrimaryUsedPct == 0,
                  "authoritative response retains verified zero quota from the matching legacy checkpoint");
            root = priorRoot;
        }

        static void ForensicsEnhancementFixtures()
        {
            var priorRoot = root;
            root = Path.Combine(root, "forensics");
            Directory.CreateDirectory(Path.Combine(root, "sessions"));
            var id = NewId();
            Func<int, long> msAt = sec => new DateTimeOffset(epoch.AddSeconds(sec)).ToUnixTimeMilliseconds();

            // Verify:
            // 1. response_item:agent_message advances Dispatch when idle, marks SawSubAgentActivity=true,
            //    and is NEVER treated as assistant reply or scanned for DetectedProbeReply!
            // 2. LocalStreamTokPerSec IS computed on a tool-calling step when msgItems==1 && msgSpanMs>=250 && 80<=msgTokens<=output-rsnOut.
            // 3. DetectedProbeReply extracts ONLY the digits-and-spaces tuple (zero prose!) from response_item:message(role=assistant) and task_complete.last_agent_message.
            var log = Header(id, "custom_proxy", "user") +
                Start("turn-sub") +
                Row(1, "turn_context", new { turn_id = "turn-sub", model = "gpt-6.3-astra", effort = "high" }) +
                // Subagent wait until t=9: inbound agent_message contains fake probe numbers that MUST be ignored!
                Row(9, "response_item", new
                {
                    type = "agent_message",
                    author = "worker-1",
                    content = new object[] { new { type = "input_text", text = "999888 1 2 3 4 5 6 subagent internal text" } }
                }) +
                Row(11, "event_msg", new
                {
                    type = "item_completed",
                    thread_id = id,
                    turn_id = "turn-sub",
                    item = new { type = "AgentMessage", phase = "commentary" },
                    content_token_count = 120,
                    started_at_ms = msAt(10),
                    completed_at_ms = msAt(12)
                }) +
                Row(12, "response_item", new { type = "reasoning", encrypted_content = new string('C', 1536) }) +
                Row(13, "response_item", new { type = "custom_tool_call", name = "exec_command" }) +
                Row(13, "token_usage_record", new
                {
                    thread_id = id,
                    turn_id = "turn-sub",
                    response_id = "resp_sub_1",
                    model = "gpt-6.3-astra",
                    usage = new { input_tokens = 18000, cached_input_tokens = 17500, output_tokens = 260, reasoning_output_tokens = 100 },
                    turn_token_usage = new { reasoning_output_tokens = 100 },
                    thread_token_usage = new { total_tokens = 18260 }
                }) +
                // Turn 2: Assistant replies to blind probe via response_item:message with surrounding prose (prose must be stripped!)
                Row(20, "event_msg", new { type = "task_started", turn_id = "turn-probe-a" }) +
                Row(20, "turn_context", new { turn_id = "turn-probe-a", model = "gpt-6.3-astra", effort = "high" }) +
                Row(22, "response_item", new { type = "reasoning", encrypted_content = new string('P', 2400) }) +
                Row(23, "response_item", new
                {
                    type = "message",
                    role = "assistant",
                    content = new object[] { new { type = "output_text", text = "Confidential user prose before\n482915 1042 87 3910 44 128 19\nExtra prose after" } }
                }) +
                Row(23, "token_usage_record", new
                {
                    thread_id = id,
                    turn_id = "turn-probe-a",
                    response_id = "resp_probe_a",
                    model = "gpt-6.3-astra",
                    usage = new { input_tokens = 4200, cached_input_tokens = 3800, output_tokens = 420, reasoning_output_tokens = 390 },
                    thread_token_usage = new { total_tokens = 22880 }
                }) +
                Row(23, "event_msg", new { type = "task_complete", turn_id = "turn-probe-a" }) +
                // Turn 3: Probe reply present ONLY in task_complete.last_agent_message
                Row(30, "event_msg", new { type = "task_started", turn_id = "turn-probe-b" }) +
                Row(30, "turn_context", new { turn_id = "turn-probe-b", model = "gpt-6.3-astra", effort = "high" }) +
                Row(33, "token_usage_record", new
                {
                    thread_id = id,
                    turn_id = "turn-probe-b",
                    response_id = "resp_probe_b",
                    model = "gpt-6.3-astra",
                    usage = new { input_tokens = 4500, cached_input_tokens = 4100, output_tokens = 310, reasoning_output_tokens = 290 },
                    thread_token_usage = new { total_tokens = 27690 }
                }) +
                Row(33, "event_msg", new
                {
                    type = "task_complete",
                    turn_id = "turn-probe-b",
                    last_agent_message = "  731604 -12 840 519 33 107 62  "
                });

            File.WriteAllText(Log(id), log, Utf8);
            var snap = new Reader(Path.Combine(root, "sessions")).Read(id);
            Check(snap.Calls.Length == 3, "three forensic calls parsed");

            var s1 = snap.Calls[0];
            Check(s1.SawSubAgentActivity && s1.SawToolCall && s1.SawResponseItems &&
                  s1.DetectedProbeReply == "" &&
                  s1.FirstResponseSeconds == 1.0 && // t=10 started_at_ms minus t=9 agent_message Dispatch advance!
                  s1.LocalStreamTokPerSec == 60.0 && s1.LocalStreamTokens == 120,
                  "agent_message advances Dispatch, ignores subagent numbers, and commentary stream rate works on tool step");

            var s2 = snap.Calls[1];
            Check(s2.DetectedProbeReply == "482915 1042 87 3910 44 128 19" &&
                  !s2.DetectedProbeReply.Contains("Confidential"),
                  "response_item:message extracts strict digits-only probe tuple with zero prose");

            var s3 = snap.Calls[2];
            Check(s3.DetectedProbeReply == "731604 -12 840 519 33 107 62",
                  "task_complete.last_agent_message attaches sanitized probe tuple to turn final call");

            root = priorRoot;
        }

        static void HistoryFixtures()
        {
            root = Path.Combine(root, "history");
            Directory.CreateDirectory(Path.Combine(root, "sessions"));
            Directory.CreateDirectory(Path.Combine(root, "archived_sessions"));
            string parent = NewId(), fork = NewId(), archived = NewId(), child = NewId();
            string a = Row(0, "session_meta", new { id = parent, model_provider = "custom_proxy", thread_source = "user", cwd = @"C:\dev\widgets" }) +
                Start("thread-start") + Usage(parent, "thread-start", "resp_first", 4) + Checkpoint(4) +
                Row(5, "event_msg", new { type = "task_complete", turn_id = "thread-start" });
            string b = Row(0, "session_meta", new
            {
                id = fork,
                model_provider = "custom_proxy",
                thread_source = "user",
                cwd = @"D:\dev\widgets",
                forked_from_id = parent
            }) + Start("thread-start") + Usage(parent, "thread-start", "resp_first", 4) + Checkpoint(4) +
                Start("thread-start") + Usage(fork, "thread-start", "resp_first", 4) + Checkpoint(4) +
                Start("thread-start") + Usage(fork, "thread-start", "resp_fork", 8) + Checkpoint(8);
            File.WriteAllText(Log(parent), a, Utf8);
            File.WriteAllText(Log(fork), b, Utf8);
            File.WriteAllText(Log(child), Header(child, "custom_proxy", "subagent") + Start("child") + Usage(child, "child", "resp_c", 9), Utf8);
            File.WriteAllText(Path.Combine(root, "archived_sessions", Path.GetFileName(Log(archived))),
                Header(archived, "openai", "user") + Start("thread-start") + Usage(archived, "thread-start", "resp_archive", 6), Utf8);
            var reader = new Reader(Path.Combine(root, "sessions"));
            var before = reader.Read(parent);
            var all = reader.ReadAllHistory();
            Check(all.Error == null && !all.CustomProvider && all.Calls.All(c => !c.CustomProvider) && all.Sessions.Length == 3 &&
                !all.Sessions.Single(x => x.Id == archived).Active, "history includes archived, omits children and suppresses custom provider flag");
            Check(all.Calls.Length == 3 && all.Calls.Select(c => c.ResponseId).SequenceEqual(
                new[] { "resp_first", "resp_archive", "resp_fork" }) && all.Calls.Select(c => c.Turn).Distinct().Count() == 3 &&
                all.Calls.All(c => c.Turn.StartsWith(c.ThreadId + "/")), "fork, distinct turns, sorted history and global response dedup");
            Check(all.Sessions.Count(x => x.Project == "widgets") == 2 &&
                all.Sessions.Where(x => x.Project == "widgets").Select(x => x.ProjectKey).Distinct().Count() == 2, "same-name projects kept separate");
            var again = reader.Read(parent);
            Check(before.Calls.Single().CustomProvider && again.Calls.Single().Turn == "thread-start" &&
                before.Calls.Single().Turn == "thread-start", "aggregate read leaves live snapshot and cursor untouched");
            File.AppendAllText(Log(fork), "{\"type\":\"token_usage_record\",\"payload\":", Utf8);
            var partial = reader.ReadAllHistory();
            Check(partial.Error != null && partial.Calls.Length == 3, "partial aggregate explicitly marked");

            // BUG-6 Regression: lineage-scoped priorTurns preserves unrelated turn IDs on post-fork legacy token_count calls while deduplicating 2-gen ancestors
            string lineageRoot = Path.Combine(root, "lineage");
            Directory.CreateDirectory(Path.Combine(lineageRoot, "sessions"));
            string unrelated = NewId(), rootSess = NewId(), fork1 = NewId(), fork2 = NewId();
            File.WriteAllText(Path.Combine(lineageRoot, "sessions", "rollout-fixture-" + unrelated + ".jsonl"),
                Row(0, "session_meta", new { id = unrelated, model_provider = "openai", thread_source = "user", timestamp = epoch.AddSeconds(0).ToString("o") }) +
                Start("shared-turn") + Checkpoint(2), Utf8);
            File.WriteAllText(Path.Combine(lineageRoot, "sessions", "rollout-fixture-" + rootSess + ".jsonl"),
                Row(0, "session_meta", new { id = rootSess, model_provider = "openai", thread_source = "user", timestamp = epoch.AddSeconds(1).ToString("o") }) +
                Start("root-turn") + Checkpoint(3), Utf8);
            File.WriteAllText(Path.Combine(lineageRoot, "sessions", "rollout-fixture-" + fork1 + ".jsonl"),
                Row(5, "session_meta", new { id = fork1, model_provider = "openai", thread_source = "user", forked_from_id = rootSess, timestamp = epoch.AddSeconds(5).ToString("o") }) +
                Row(6, "event_msg", new { type = "task_started", turn_id = "root-turn" }) + Checkpoint(6) +
                Row(7, "event_msg", new { type = "task_started", turn_id = "shared-turn" }) + Checkpoint(7), Utf8);
            File.WriteAllText(Path.Combine(lineageRoot, "sessions", "rollout-fixture-" + fork2 + ".jsonl"),
                Row(10, "session_meta", new { id = fork2, model_provider = "openai", thread_source = "user", forked_from_id = fork1, timestamp = epoch.AddSeconds(10).ToString("o") }) +
                Row(11, "event_msg", new { type = "task_started", turn_id = "root-turn" }) + Checkpoint(11) +
                Row(12, "event_msg", new { type = "task_started", turn_id = "shared-turn" }) + Checkpoint(12) +
                Row(13, "event_msg", new { type = "task_started", turn_id = "fork2-turn" }) + Checkpoint(13), Utf8);
            var lineageHistory = new Reader(Path.Combine(lineageRoot, "sessions")).ReadAllHistory();
            Check(lineageHistory.Error == null && lineageHistory.Calls.Length == 4 &&
                  lineageHistory.Calls.Count(c => c.ThreadId == unrelated) == 1 &&
                  lineageHistory.Calls.Count(c => c.ThreadId == rootSess) == 1 &&
                  lineageHistory.Calls.Count(c => c.ThreadId == fork1 && c.Turn == fork1 + "/shared-turn") == 1 &&
                  lineageHistory.Calls.Count(c => c.ThreadId == fork2 && c.Turn == fork2 + "/fork2-turn") == 1,
                  "BUG-6 lineage-scoped priorTurns keeps post-fork turn matching unrelated session while deduplicating 2-gen ancestors");

            root = Directory.GetParent(root).FullName;
        }

        static int Live()
        {
            var host = Host.Find();
            Check(host != IntPtr.Zero, "visible ChatGPT/Codex host");
            var reader = new Reader();
            var watch = Stopwatch.StartNew();
            var view = reader.Read(null, host);
            var ms = watch.ElapsedMilliseconds;
            watch.Restart();
            var after = reader.Read(null, host);
            var route = WindowSession.DesktopId(Reader.Home);
            Console.WriteLine("visible-match={0} same-as-single-desktop-route={1} sessions={2} running={3} calls={4} initial-ms={5} next-ms={6}",
                view.WindowMatched, route != null && view.Id == route, view.Sessions.Length, view.Sessions.Count(x => x.Active),
                view.Calls.Length, ms, watch.ElapsedMilliseconds);
            Check(view.WindowMatched && view.Id != null && after.Id == view.Id, "two consecutive window polls");
            var stable = view.Sessions.FirstOrDefault(x => !x.Active && x.Id != view.Id);
            if (stable != null)
            {
                var v = reader.Read(stable.Id, host);
                Check(v.Id == stable.Id && v.Calls.All(c => c.ThreadId == v.Id), "manual idle history isolated");
                Check(reader.Read(null, host).Id == view.Id, "resume window after reading history");
            }
            return 0;
        }

        static int History()
        {
            var reader = new Reader();
            var current = WindowSession.DesktopId(Reader.Home);
            var sessions = reader.Read(null).Sessions.Where(x => x.Id != current).ToArray();
            long inputs = 0, outputs = 0, reasoning = 0, cached = 0;
            int calls = 0, errors = 0, foreign = 0;
            foreach (var session in sessions)
            {
                var data = reader.Read(session.Id);
                if (data.Error != null || data.Id != session.Id) errors++;
                foreach (var c in data.Calls)
                {
                    if (c.ThreadId != session.Id) foreign++;
                    inputs += c.Input; cached += c.Cached; outputs += c.Output; reasoning += c.Reasoning;
                    calls++;
                }
            }
            Console.WriteLine("sessions={0} calls={1} input={2} cached={3} output={4} reasoning={5} errors={6} wrong-thread={7}",
                sessions.Length, calls, inputs, cached, outputs, reasoning, errors, foreign);
            var aggregate = reader.ReadAllHistory();
            var rows = aggregate.Calls.Where(c => c.ThreadId != current).ToArray();
            Check(aggregate.Error == null && rows.Length == calls && rows.Sum(c => c.Input) == inputs &&
                rows.Sum(c => c.Cached) == cached && rows.Sum(c => c.Output) == outputs &&
                rows.Sum(c => c.Reasoning) == reasoning, "all-history rollup matches individual thread totals");
            return errors == 0 && foreign == 0 ? 0 : 1;
        }

        [MTAThread]
        public static int Main(string[] args)
        {
            if (args.Contains("--live")) return Live();
            if (args.Contains("--history")) return History();
            root = Path.Combine(Path.GetTempPath(), "PulseReaderFixture-" + Guid.NewGuid().ToString("N"));
            var fixtureRoot = root;
            try
            {
                RunFixtures();
                TimingFixtures();
                DirectSubscriptionStreamingFixtures();
                ForensicsEnhancementFixtures();
                HistoryFixtures();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
            finally
            {
                root = fixtureRoot;
                if (Directory.Exists(root) && Path.GetDirectoryName(Path.GetFullPath(root)).TrimEnd('\\') ==
                    Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\') && Path.GetFileName(root).StartsWith("PulseReaderFixture-"))
                    Directory.Delete(root, true);
            }
        }
    }
}
