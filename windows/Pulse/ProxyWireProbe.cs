using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Pulse
{
    public sealed class WireHttpResponse
    {
        public int StatusCode;
        public string ContentType = "";
        public string Body = "";
        public long TtfeMs;
        public string ErrorMessage = "";
    }

    public interface IWireProbeTransport
    {
        WireHttpResponse PostJson(string url, IDictionary<string, string> headers, string jsonBody, int timeoutMs);
    }

    public sealed class HttpWebRequestWireTransport : IWireProbeTransport
    {
        static HttpWebRequestWireTransport()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }
            catch { }
        }

        public WireHttpResponse PostJson(string url, IDictionary<string, string> headers, string jsonBody, int timeoutMs)
        {
            var result = new WireHttpResponse();
            Uri parsedUri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || parsedUri.Scheme != "https" || !String.IsNullOrEmpty(parsedUri.UserInfo))
            {
                result.ErrorMessage = "仅允许无内嵌凭据的 HTTPS 端点";
                return result;
            }

            var sw = Stopwatch.StartNew();
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(parsedUri);
                req.Method = "POST";
                req.AllowAutoRedirect = false;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.ContentType = "application/json; charset=utf-8";
                req.Accept = "text/event-stream, application/json";
                req.UserAgent = "ChatGPTPulse-WireProbe/" + PulseUpdater.CurrentVersion;
                if (headers != null)
                {
                    foreach (var kv in headers)
                    {
                        if (String.IsNullOrWhiteSpace(kv.Key) || String.IsNullOrWhiteSpace(kv.Value)) continue;
                        if (kv.Key.Equals("Accept", StringComparison.OrdinalIgnoreCase) ||
                            kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                            kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ||
                            kv.Key.Equals("Host", StringComparison.OrdinalIgnoreCase))
                            continue;
                        req.Headers[kv.Key] = kv.Value;
                    }
                }

                byte[] payload = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
                req.ContentLength = payload.Length;
                using (var reqStream = req.GetRequestStream())
                {
                    reqStream.Write(payload, 0, payload.Length);
                }

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    result.StatusCode = (int)resp.StatusCode;
                    result.ContentType = resp.ContentType ?? "";
                    result.Body = ReadCappedStreamWithTtfe(resp.GetResponseStream(), sw, out result.TtfeMs);
                    return result;
                }
            }
            catch (WebException wex)
            {
                var errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    using (errResp)
                    {
                        result.StatusCode = (int)errResp.StatusCode;
                        result.ContentType = errResp.ContentType ?? "";
                        try
                        {
                            long ttfe;
                            result.Body = ReadCappedStreamWithTtfe(errResp.GetResponseStream(), sw, out ttfe);
                            result.TtfeMs = ttfe;
                        }
                        catch { }
                        result.ErrorMessage = "HTTP " + result.StatusCode;
                        return result;
                    }
                }
                result.ErrorMessage = wex.Status == WebExceptionStatus.Timeout ? "连接或首包超时" : "HTTPS 请求失败";
                return result;
            }
            catch (Exception)
            {
                result.ErrorMessage = "请求执行异常";
                return result;
            }
        }

        static string ReadCappedStreamWithTtfe(Stream stream, Stopwatch sw, out long ttfeMs)
        {
            ttfeMs = 0;
            if (stream == null) return "";
            const int MaxBytes = 1048576;
            byte[] buf = new byte[8192];
            using (var ms = new MemoryStream())
            {
                bool gotFirstByte = false;
                while (ms.Length < MaxBytes)
                {
                    int toRead = Math.Min(buf.Length, MaxBytes - (int)ms.Length);
                    int n = stream.Read(buf, 0, toRead);
                    if (n <= 0) break;
                    if (!gotFirstByte)
                    {
                        gotFirstByte = true;
                        ttfeMs = sw.ElapsedMilliseconds;
                    }
                    ms.Write(buf, 0, n);
                }
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
    }

    public sealed class ResolvedCustomProvider
    {
        public string ProviderId = "";
        public string BaseUrl = "";
        public string WireApi = "responses";
        public bool RequiresOpenAiAuth;
        public bool Eligible;
        public string IneligibleReason = "";
        internal readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string ResponsesEndpointUrl
        {
            get
            {
                if (String.IsNullOrEmpty(BaseUrl)) return "";
                string trimmed = BaseUrl.TrimEnd('/');
                if (trimmed.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
                    return trimmed;
                if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                    return trimmed + "/responses";
                return trimmed + "/v1/responses";
            }
        }
    }

    public sealed class ParsedWireTurn
    {
        public string ResponseId = "";
        public string ResponseModel = "";
        public string ServiceTier = "";
        public int InputTokens;
        public int CachedTokens;
        public int OutputTokens;
        public int ReasoningTokens;
        public int EncryptedBytes;
        public long TtfeMs;
        public Map ReasoningItem;
        public Map MessageItem;
        public string AssistantText = "";
        public string ErrorText = "";
    }

    public sealed class WireProbeReport
    {
        public string ProviderId = "";
        public string RequestedModel = "";
        public string RequestedTier = "";
        public bool Executed;
        public int Level; // 0 = Pass, 1 = TierFiltered, 2 = CacheWarn, 3 = HardFail
        public string Headline = "";
        public string Detail = "";
        public ParsedWireTurn Turn1;
        public ParsedWireTurn Turn2;
        public bool Turn2RoundTripAccepted;
        public ActiveProbeVerdict Verdict;
    }

    public static class ProxyWireProbe
    {
        static readonly Regex SectionRegex = new Regex(@"^\s*\[([^\]]+)\]\s*(?:#.*)?$");
        static readonly Regex StringKvRegex = new Regex(@"^\s*(?:""([^""]+)""|'([^']+)'|([A-Za-z0-9_.-]+))\s*=\s*(?:""((?:\\.|[^""\\])*)""|'([^']*)')\s*(?:#.*)?$");
        static readonly Regex BoolKvRegex = new Regex(@"^\s*(?:""([A-Za-z0-9_.-]+)""|'([A-Za-z0-9_.-]+)'|([A-Za-z0-9_.-]+))\s*=\s*(true|false)\b", RegexOptions.IgnoreCase);
        static readonly Regex InlineTableKeyRegex = new Regex(@"^\s*(?:""([A-Za-z0-9_.-]+)""|'([A-Za-z0-9_.-]+)'|([A-Za-z0-9_.-]+))\s*=\s*\{(.*)$");
        static readonly Regex InlinePairRegex = new Regex(@"(?:""([^""]+)""|'([^']+)'|([A-Za-z0-9_.-]+))\s*=\s*(?:""((?:\\.|[^""\\])*)""|'([^']*)')");
        static readonly string StaticCalibrationBlock = BuildStaticCalibrationBlock();

        static string UnescapeTomlDoubleQuoted(string s)
        {
            if (String.IsNullOrEmpty(s) || s.IndexOf('\\') < 0) return s ?? "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char next = s[++i];
                    if (next == 'n') sb.Append('\n');
                    else if (next == 'r') sb.Append('\r');
                    else if (next == 't') sb.Append('\t');
                    else sb.Append(next);
                }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        static bool TryParseTomlStringKv(string line, out string key, out string val)
        {
            key = val = "";
            var m = StringKvRegex.Match(line);
            if (!m.Success) return false;
            key = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
            val = m.Groups[4].Success ? UnescapeTomlDoubleQuoted(m.Groups[4].Value).Trim() : m.Groups[5].Value.Trim();
            return key.Length > 0;
        }

        static bool TryParseTomlBoolKv(string line, out string key, out bool val)
        {
            key = "";
            val = false;
            var m = BoolKvRegex.Match(line);
            if (!m.Success) return false;
            key = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
            val = m.Groups[4].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
            return key.Length > 0;
        }

        static string FormatEchoedResponseId(string id)
        {
            if (String.IsNullOrEmpty(id)) return "—";
            if (id.StartsWith("resp_", StringComparison.OrdinalIgnoreCase)) return "resp_✓";
            return id.Length <= 18 ? id : id.Substring(0, 18);
        }

        // >= 1,150 BPE tokens deterministic prefix so OpenAI's >= 1,024-token prefix cache activates on Turn 1 -> Turn 2.
        public static string CalibrationPrefix
        {
            get { return StaticCalibrationBlock; }
        }

        static string BuildStaticCalibrationBlock()
        {
            var sb = new StringBuilder(10240);
            sb.Append("Protocol Verification Calibration Specification (Deterministic Static Prefix):\n");
            for (int i = 1; i <= 52; i++)
            {
                sb.Append("Clause ").Append(i.ToString("00", CultureInfo.InvariantCulture))
                  .Append(": Streaming Responses wire invariant check-").Append(i * 19 + 107)
                  .Append(" validates model identity, encrypted reasoning block preservation, prompt cache key routing stickiness, and service tier fidelity across multi-turn agentic executions.\n");
            }
            return sb.ToString();
        }

        public static int EstimateMinimumTokenCount(string text)
        {
            if (String.IsNullOrEmpty(text)) return 0;
            // Conservative lower-bound token estimator: count whitespace/punctuation-delimited lexical atoms.
            return Regex.Matches(text, @"[A-Za-z]+|\d+|[^\sA-Za-z\d]").Count;
        }

        // Strict read-only narrow TOML resolver for ~/.codex/config.toml. NEVER reads auth.json.
        public static ResolvedCustomProvider ResolveProviderFromConfig(string providerId, string codexHome = null)
        {
            var res = new ResolvedCustomProvider { ProviderId = (providerId ?? "").Trim() };
            if (String.IsNullOrWhiteSpace(res.ProviderId) ||
                res.ProviderId.Equals("openai", StringComparison.OrdinalIgnoreCase) ||
                res.ProviderId.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            {
                res.IneligibleReason = "当前为官方订阅直连模式（不使用第三方反代协议探针）";
                return res;
            }

            string home = String.IsNullOrWhiteSpace(codexHome) ? Reader.Home : codexHome;
            string configPath = Path.Combine(home, "config.toml");
            if (!File.Exists(configPath))
            {
                res.IneligibleReason = "未找到 ~/.codex/config.toml 中的自定义服务商配置";
                return res;
            }

            bool foundSection = false;
            string envKeyName = "";
            var envHeaderVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                int sectionKind = 0; // 0 = other, 1 = main, 2 = http_headers, 3 = env_http_headers
                foreach (string rawLine in File.ReadLines(configPath, Encoding.UTF8))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    if (line.StartsWith("[", StringComparison.Ordinal))
                    {
                        var sm = SectionRegex.Match(line);
                        string[] segs = sm.Success ? Reader.ParseTomlSectionSegments(sm.Groups[1].Value) : new string[0];
                        sectionKind = 0;
                        if (segs.Length >= 2 &&
                            segs[0].Equals("model_providers", StringComparison.OrdinalIgnoreCase) &&
                            segs[1].Equals(res.ProviderId, StringComparison.OrdinalIgnoreCase))
                        {
                            if (segs.Length == 2) sectionKind = 1;
                            else if (segs.Length == 3 && segs[2].Equals("http_headers", StringComparison.OrdinalIgnoreCase)) sectionKind = 2;
                            else if (segs.Length == 3 && segs[2].Equals("env_http_headers", StringComparison.OrdinalIgnoreCase)) sectionKind = 3;
                        }
                        if (sectionKind != 0)
                            foundSection = true;
                        continue;
                    }

                    if (sectionKind == 1)
                    {
                        string bk;
                        bool bv;
                        if (TryParseTomlBoolKv(line, out bk, out bv) && bk.Equals("requires_openai_auth", StringComparison.OrdinalIgnoreCase))
                        {
                            res.RequiresOpenAiAuth = bv;
                            continue;
                        }
                        string k, v;
                        if (TryParseTomlStringKv(line, out k, out v))
                        {
                            if (k.Equals("base_url", StringComparison.OrdinalIgnoreCase)) res.BaseUrl = v;
                            else if (k.Equals("wire_api", StringComparison.OrdinalIgnoreCase) && v.Length > 0) res.WireApi = v.ToLowerInvariant();
                            else if (k.Equals("env_key", StringComparison.OrdinalIgnoreCase)) envKeyName = v;
                            continue;
                        }
                        var im = InlineTableKeyRegex.Match(line);
                        if (im.Success)
                        {
                            string ik = (im.Groups[1].Success ? im.Groups[1].Value : im.Groups[2].Success ? im.Groups[2].Value : im.Groups[3].Value).Trim();
                            string braceBody = im.Groups[4].Value;
                            int closeBrace = braceBody.LastIndexOf('}');
                            if (closeBrace >= 0) braceBody = braceBody.Substring(0, closeBrace);
                            var targetDict = ik.Equals("http_headers", StringComparison.OrdinalIgnoreCase) ? res.Headers
                                : ik.Equals("env_http_headers", StringComparison.OrdinalIgnoreCase) ? envHeaderVars : null;
                            if (targetDict != null)
                            {
                                foreach (Match m in InlinePairRegex.Matches(braceBody))
                                {
                                    string pk = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
                                    string pv = m.Groups[4].Success ? UnescapeTomlDoubleQuoted(m.Groups[4].Value).Trim() : m.Groups[5].Value.Trim();
                                    if (pk.Length > 0) targetDict[pk] = pv;
                                }
                            }
                        }
                    }
                    else if (sectionKind == 2)
                    {
                        string k, v;
                        if (TryParseTomlStringKv(line, out k, out v))
                            res.Headers[k] = v;
                    }
                    else if (sectionKind == 3)
                    {
                        string k, v;
                        if (TryParseTomlStringKv(line, out k, out v))
                            envHeaderVars[k] = v;
                    }
                }
            }
            catch (IOException)
            {
                res.IneligibleReason = "config.toml 暂时不可读";
                return res;
            }
            catch (UnauthorizedAccessException)
            {
                res.IneligibleReason = "无权读取 config.toml";
                return res;
            }

            if (!foundSection)
            {
                res.IneligibleReason = "config.toml 未定义 [model_providers." + res.ProviderId + "]";
                return res;
            }
            if (res.RequiresOpenAiAuth)
            {
                res.IneligibleReason = "该服务商启用了 requires_openai_auth（官方 OAuth 登录，不读取 auth.json）";
                return res;
            }
            if (!String.IsNullOrEmpty(envKeyName) && !res.Headers.ContainsKey("Authorization"))
            {
                string envVal = Environment.GetEnvironmentVariable(envKeyName);
                if (!String.IsNullOrWhiteSpace(envVal))
                    res.Headers["Authorization"] = "Bearer " + envVal.Trim();
            }
            foreach (var kv in envHeaderVars)
            {
                if (res.Headers.ContainsKey(kv.Key)) continue;
                string envVal = Environment.GetEnvironmentVariable(kv.Value);
                if (!String.IsNullOrWhiteSpace(envVal))
                    res.Headers[kv.Key] = envVal.Trim();
            }

            Uri uri;
            if (String.IsNullOrWhiteSpace(res.BaseUrl) || !Uri.TryCreate(res.BaseUrl, UriKind.Absolute, out uri) ||
                uri.Scheme != "https" || !String.IsNullOrEmpty(uri.UserInfo) || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            {
                res.IneligibleReason = "仅支持配置了有效 https:// base_url 的自定义服务商";
                return res;
            }
            if (res.Headers.Count == 0 || res.Headers.Values.All(String.IsNullOrWhiteSpace))
            {
                res.IneligibleReason = "未检测到可用的内存认证头（http_headers / env_key / env_http_headers）";
                return res;
            }

            res.Eligible = true;
            return res;
        }

        public static ParsedWireTurn ParseWireResponse(string rawBody, long ttfeMs = 0)
        {
            var turn = new ParsedWireTurn { TtfeMs = ttfeMs };
            if (String.IsNullOrWhiteSpace(rawBody))
            {
                turn.ErrorText = "响应体为空";
                return turn;
            }

            var serializer = new JavaScriptSerializer { MaxJsonLength = 2097152 };
            string trimmed = rawBody.TrimStart();

            if (trimmed.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    var root = serializer.DeserializeObject(trimmed) as Map;
                    if (root != null)
                    {
                        var errObj = Get(root, "error") as Map;
                        if (errObj != null)
                        {
                            turn.ErrorText = Str(errObj, "code").Length > 0 ? Str(errObj, "code") : "upstream_error";
                            return turn;
                        }
                        ApplyResponseObject(turn, Obj(root, "response") ?? root);
                        return turn;
                    }
                }
                catch
                {
                    turn.ErrorText = "JSON 解析失败";
                    return turn;
                }
            }

            // Parse Server-Sent Events (SSE) stream (`data: {...}`)
            bool anyEvent = false;
            using (var sr = new StringReader(rawBody))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    string s = line.Trim();
                    if (!s.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                    string payload = s.Substring(5).Trim();
                    if (payload.Length == 0 || payload == "[DONE]") continue;
                    try
                    {
                        var ev = serializer.DeserializeObject(payload) as Map;
                        if (ev == null) continue;
                        anyEvent = true;
                        string evType = Str(ev, "type");
                        if (evType == "error" || Get(ev, "error") is Map)
                        {
                            var em = (Get(ev, "error") as Map) ?? ev;
                            turn.ErrorText = Str(em, "code").Length > 0 ? Str(em, "code") : "stream_error";
                        }
                        var respObj = Obj(ev, "response");
                        if (respObj != null)
                            ApplyResponseObject(turn, respObj);
                        else if (evType == "response.output_item.done" || evType == "response.output_item.added")
                        {
                            var item = Obj(ev, "item");
                            if (item != null) ApplyOutputItem(turn, item);
                        }
                        else if (ev.ContainsKey("object") || ev.ContainsKey("choices") || ev.ContainsKey("output"))
                        {
                            ApplyResponseObject(turn, ev);
                        }
                    }
                    catch { }
                }
            }

            if (!anyEvent && String.IsNullOrEmpty(turn.ResponseId))
                turn.ErrorText = "未能解析 SSE 或 JSON 响应";
            return turn;
        }

        static void ApplyResponseObject(ParsedWireTurn turn, Map resp)
        {
            if (resp == null) return;
            string id = Str(resp, "id");
            if (id.Length > 0) turn.ResponseId = id;
            string model = Str(resp, "model");
            if (model.Length > 0) turn.ResponseModel = model;
            string tier = Str(resp, "service_tier");
            if (tier.Length > 0) turn.ServiceTier = tier.Trim().ToLowerInvariant();

            var usage = Obj(resp, "usage");
            if (usage != null)
            {
                int inp = IntVal(usage, "input_tokens");
                if (inp == 0) inp = IntVal(usage, "prompt_tokens");
                if (inp > 0) turn.InputTokens = inp;

                int outTok = IntVal(usage, "output_tokens");
                if (outTok == 0) outTok = IntVal(usage, "completion_tokens");
                if (outTok > 0) turn.OutputTokens = outTok;

                int cached = IntVal(Obj(usage, "input_tokens_details"), "cached_tokens");
                if (cached == 0) cached = IntVal(usage, "cached_input_tokens");
                if (cached == 0) cached = IntVal(Obj(usage, "prompt_tokens_details"), "cached_tokens");
                if (cached > 0) turn.CachedTokens = cached;

                int rsn = IntVal(Obj(usage, "output_tokens_details"), "reasoning_tokens");
                if (rsn == 0) rsn = IntVal(usage, "reasoning_output_tokens");
                if (rsn == 0) rsn = IntVal(Obj(usage, "completion_tokens_details"), "reasoning_tokens");
                if (rsn > 0) turn.ReasoningTokens = rsn;
            }

            object outObj = Get(resp, "output");
            var arr = outObj as object[];
            var list = outObj as System.Collections.ArrayList;
            if (arr != null)
            {
                foreach (var x in arr) if (x is Map) ApplyOutputItem(turn, (Map)x);
            }
            else if (list != null)
            {
                foreach (var x in list) if (x is Map) ApplyOutputItem(turn, (Map)x);
            }
        }

        static void ApplyOutputItem(ParsedWireTurn turn, Map item)
        {
            string type = Str(item, "type");
            if (type == "reasoning")
            {
                string enc = Str(item, "encrypted_content");
                if (enc.Length > 0)
                {
                    int encBytes = Encoding.UTF8.GetByteCount(enc);
                    if (encBytes > turn.EncryptedBytes)
                    {
                        turn.EncryptedBytes = encBytes;
                        turn.ReasoningItem = item;
                    }
                }
                else if (turn.ReasoningItem == null)
                {
                    turn.ReasoningItem = item;
                }
            }
            else if (type == "message")
            {
                turn.MessageItem = item;
                object contentObj = Get(item, "content");
                var arr = contentObj as object[];
                var list = contentObj as System.Collections.ArrayList;
                if (arr != null)
                {
                    foreach (var p in arr)
                    {
                        var pm = p as Map;
                        if (pm != null && Str(pm, "text").Length > 0) turn.AssistantText = Str(pm, "text").Trim();
                    }
                }
                else if (list != null)
                {
                    foreach (var p in list)
                    {
                        var pm = p as Map;
                        if (pm != null && Str(pm, "text").Length > 0) turn.AssistantText = Str(pm, "text").Trim();
                    }
                }
            }
        }

        static object Get(Map m, string k)
        {
            object v;
            return m != null && m.TryGetValue(k, out v) ? v : null;
        }
        static string Str(Map m, string k) { return Get(m, k) as string ?? ""; }
        static Map Obj(Map m, string k) { return Get(m, k) as Map; }
        static int IntVal(Map m, string k)
        {
            object v = Get(m, k);
            if (v is int) return (int)v;
            if (v is long) return (int)(long)v;
            if (v is decimal) return (int)(decimal)v;
            if (v is double) return (int)(double)v;
            return 0;
        }

        public static WireProbeReport ExecuteProbe(
            ResolvedCustomProvider provider,
            string requestedModel,
            string requestedTier,
            IWireProbeTransport transport,
            int settleDelayMs = 600)
        {
            string model = String.IsNullOrWhiteSpace(requestedModel) || requestedModel == "未知" ? "gpt-5.4" : requestedModel.Trim();
            string tier = (requestedTier ?? "").Trim().ToLowerInvariant();
            bool requestFast = ModelCapabilities.IsFastTier(tier);
            var report = new WireProbeReport
            {
                ProviderId = provider != null ? provider.ProviderId : "",
                RequestedModel = model,
                RequestedTier = requestFast ? "priority" : "default"
            };

            if (provider == null || !provider.Eligible)
            {
                report.Headline = provider != null && !String.IsNullOrEmpty(provider.IneligibleReason)
                    ? provider.IneligibleReason
                    : "当前服务商不可执行协议探针";
                return report;
            }

            if (String.Equals(provider.WireApi, "chat", StringComparison.OrdinalIgnoreCase))
            {
                report.Executed = true;
                report.Level = 3;
                report.Headline = "硬降智风险 · 服务商在 config.toml 中配置为 wire_api = \"chat\"";
                report.Detail = "ChatCompletions 协议不支持原生 encrypted_content 跨步推理密文回传。";
                report.Verdict = new ActiveProbeVerdict
                {
                    Kind = "wire",
                    Provider = provider.ProviderId,
                    ModelFamily = ModelCapabilities.CanonicalFamily(model),
                    Level = 3,
                    SubKind = "伪造Responses",
                    Label = "协议配置为Chat",
                    Detail = report.Detail
                };
                return report;
            }

            var serializer = new JavaScriptSerializer { MaxJsonLength = 2097152 };
            string cacheKey = "pulse_probe_" + Guid.NewGuid().ToString("N");
            bool reasoningCapable = ModelCapabilities.IsReasoningCapable(model);
            string endpoint = provider.ResponsesEndpointUrl;

            // --- Turn 1 ---
            var t1UserMsg = new Dictionary<string, object>
            {
                { "role", "user" },
                { "content", new object[] {
                    new Dictionary<string, object> {
                        { "type", "input_text" },
                        { "text", StaticCalibrationBlock + "\nProbe Turn 1: Compute (17 * 19) + 23. Reply with the single integer only." }
                    }
                } }
            };
            var t1Body = new Dictionary<string, object>
            {
                { "model", model },
                { "stream", true },
                { "store", false },
                { "prompt_cache_key", cacheKey },
                { "include", new[] { "reasoning.encrypted_content" } },
                { "input", new object[] { t1UserMsg } }
            };
            if (reasoningCapable)
                t1Body["reasoning"] = new Dictionary<string, object> { { "effort", "medium" } };
            if (requestFast)
                t1Body["service_tier"] = "priority";

            WireHttpResponse r1 = (transport ?? new HttpWebRequestWireTransport()).PostJson(
                endpoint, provider.Headers, serializer.Serialize(t1Body), 25000);
            report.Executed = true;

            if (r1.StatusCode < 200 || r1.StatusCode >= 300)
            {
                report.Level = 0;
                report.Headline = "探针请求未完成（" + (!String.IsNullOrEmpty(r1.ErrorMessage) ? r1.ErrorMessage : ("HTTP " + r1.StatusCode)) + "）";
                report.Detail = "网络或鉴权失败不判定为模型降智，请检查服务商连通性。";
                return report;
            }

            ParsedWireTurn t1 = ParseWireResponse(r1.Body, r1.TtfeMs);
            report.Turn1 = t1;
            if (!String.IsNullOrEmpty(t1.ErrorText) && String.IsNullOrEmpty(t1.ResponseId))
            {
                report.Headline = "探针首轮解析失败（" + t1.ErrorText + "）";
                return report;
            }

            if (settleDelayMs > 0)
                Thread.Sleep(settleDelayMs);

            // --- Turn 2: Round-trip encrypted_content & verify prefix cache stickiness ---
            var t2Inputs = new List<object> { t1UserMsg };
            if (t1.ReasoningItem != null)
                t2Inputs.Add(t1.ReasoningItem);
            if (t1.MessageItem != null)
                t2Inputs.Add(t1.MessageItem);
            else
            {
                t2Inputs.Add(new Dictionary<string, object>
                {
                    { "type", "message" },
                    { "role", "assistant" },
                    { "content", new object[] {
                        new Dictionary<string, object> { { "type", "output_text" }, { "text", String.IsNullOrEmpty(t1.AssistantText) ? "346" : t1.AssistantText } }
                    } }
                });
            }
            t2Inputs.Add(new Dictionary<string, object>
            {
                { "role", "user" },
                { "content", new object[] {
                    new Dictionary<string, object> {
                        { "type", "input_text" },
                        { "text", "Probe Turn 2: Add 11 to your previous integer. Reply with the single integer only." }
                    }
                } }
            });

            var t2Body = new Dictionary<string, object>
            {
                { "model", model },
                { "stream", true },
                { "store", false },
                { "prompt_cache_key", cacheKey },
                { "include", new[] { "reasoning.encrypted_content" } },
                { "input", t2Inputs.ToArray() }
            };
            if (reasoningCapable)
                t2Body["reasoning"] = new Dictionary<string, object> { { "effort", "low" } };
            if (requestFast)
                t2Body["service_tier"] = "priority";

            WireHttpResponse r2 = (transport ?? new HttpWebRequestWireTransport()).PostJson(
                endpoint, provider.Headers, serializer.Serialize(t2Body), 25000);

            ParsedWireTurn t2 = null;
            if (r2.StatusCode >= 200 && r2.StatusCode < 300)
            {
                t2 = ParseWireResponse(r2.Body, r2.TtfeMs);
                report.Turn2 = t2;
                report.Turn2RoundTripAccepted = String.IsNullOrEmpty(t2.ErrorText);
            }
            else
            {
                report.Turn2RoundTripAccepted = false;
                report.Turn2 = new ParsedWireTurn { TtfeMs = r2.TtfeMs, ErrorText = "HTTP " + r2.StatusCode };
            }

            // --- Synthesize Wire Probe Verdict ---
            string reqFamily = ModelCapabilities.CanonicalFamily(model);
            string respFamily = ModelCapabilities.CanonicalFamily(t1.ResponseModel);
            bool modelMismatch = !String.IsNullOrEmpty(reqFamily) && !String.IsNullOrEmpty(respFamily) && reqFamily != respFamily;
            bool nonRespId = !String.IsNullOrEmpty(t1.ResponseId) && !t1.ResponseId.StartsWith("resp_", StringComparison.OrdinalIgnoreCase);
            bool missingCipher = reasoningCapable && t1.EncryptedBytes == 0;
            bool rejectedCipherRoundTrip = reasoningCapable && t1.EncryptedBytes > 0 && !report.Turn2RoundTripAccepted;
            bool tierFiltered = requestFast &&
                (ModelCapabilities.IsStandardTier(t1.ServiceTier) ||
                 (!String.IsNullOrEmpty(t1.ServiceTier) && !ModelCapabilities.IsFastTier(t1.ServiceTier)));
            bool cacheMissOnTurn2 = report.Turn2RoundTripAccepted && t2 != null && t2.InputTokens >= 1024 && t2.CachedTokens == 0;

            string verifiedTier = !String.IsNullOrEmpty(t1.ServiceTier) ? t1.ServiceTier : "";
            string summaryMetrics = String.Format(CultureInfo.InvariantCulture,
                "ID={0} · 实测模型={1} · 档位={2} · 首轮密文={3} · 二轮回传={4} · 二轮缓存={5}/{6} tok · 首帧={7}ms",
                FormatEchoedResponseId(t1.ResponseId),
                String.IsNullOrEmpty(t1.ResponseModel) ? "—" : t1.ResponseModel,
                String.IsNullOrEmpty(t1.ServiceTier) ? "未回传" : t1.ServiceTier,
                StepProtocolInfo.FormatBytesShort(t1.EncryptedBytes),
                report.Turn2RoundTripAccepted ? "HTTP 200 ✓" : ("失败 (" + (report.Turn2 != null ? report.Turn2.ErrorText : "ERR") + ")"),
                t2 != null ? t2.CachedTokens : 0,
                t2 != null ? t2.InputTokens : 0,
                t1.TtfeMs);
            report.Detail = summaryMetrics;

            if (modelMismatch)
            {
                report.Level = 3;
                report.Headline = "硬降智 · 模型失配（请求 " + model + " → 实测返回 " + t1.ResponseModel + "）";
                report.Verdict = new ActiveProbeVerdict
                {
                    Kind = "wire",
                    Provider = provider.ProviderId,
                    ModelFamily = reqFamily,
                    Level = 3,
                    ModelMismatch = true,
                    SubKind = "模型失配",
                    Label = "探针模型失配",
                    Detail = "请求 " + model + " → 响应 " + t1.ResponseModel + " · " + summaryMetrics,
                    VerifiedServiceTier = verifiedTier
                };
            }
            else if (nonRespId || missingCipher || rejectedCipherRoundTrip)
            {
                report.Level = 3;
                string why = nonRespId ? "非原生 resp_ 响应标识"
                    : missingCipher ? "未返回 encrypted_content 推理密文"
                    : "二轮拒绝 encrypted_content 回传";
                report.Headline = "硬降智 · 反代协议失真（" + why + "）";
                report.Verdict = new ActiveProbeVerdict
                {
                    Kind = "wire",
                    Provider = provider.ProviderId,
                    ModelFamily = reqFamily,
                    Level = 3,
                    SubKind = "验真未通过",
                    Label = "协议验真未通过",
                    Detail = why + " · " + summaryMetrics,
                    VerifiedServiceTier = verifiedTier
                };
            }
            else if (cacheMissOnTurn2)
            {
                report.Level = 2;
                report.Headline = "残血预警 · 二轮前缀缓存 0 命中（疑似多号轮询未粘滞 prompt_cache_key）";
                report.Verdict = new ActiveProbeVerdict
                {
                    Kind = "wire",
                    Provider = provider.ProviderId,
                    ModelFamily = reqFamily,
                    Level = 2,
                    SubKind = "缓存失锁",
                    Label = "探针二轮零缓存",
                    Detail = summaryMetrics,
                    VerifiedServiceTier = verifiedTier
                };
            }
            else if (tierFiltered)
            {
                report.Level = 1;
                string reqTierText = tier == "ultrafast" ? "Ultrafast" : "Fast (priority)";
                string repTierText = !String.IsNullOrEmpty(verifiedTier) ? verifiedTier : "default";
                report.Headline = "单步异动 · 请求 " + reqTierText + " 被过滤为标准档 (" + repTierText + ")，模型与密文完整";
                report.Verdict = new ActiveProbeVerdict
                {
                    Kind = "wire",
                    Provider = provider.ProviderId,
                    ModelFamily = reqFamily,
                    Level = 1,
                    SubKind = "Fast 档位被过滤",
                    Label = "Fast 档位被过滤",
                    Detail = summaryMetrics,
                    VerifiedServiceTier = ModelCapabilities.IsStandardTier(verifiedTier) ? verifiedTier : "default"
                };
            }
            else
            {
                report.Level = 0;
                report.Headline = "满血通过 · 原生 /v1/responses 密文回传与前缀缓存校验全部正常";
                report.Verdict = new ActiveProbeVerdict
                {
                    Kind = "wire",
                    Provider = provider.ProviderId,
                    ModelFamily = reqFamily,
                    Level = 0,
                    Label = "协议探针已验真",
                    Detail = summaryMetrics,
                    VerifiedServiceTier = verifiedTier
                };
            }

            return report;
        }
    }

    internal partial class PanelApp
    {
        bool wireProbeRunning;
        WireProbeReport latestWireReport;

        void WireProbeControls()
        {
            body.Children.Add(new Border { Height = 1, Background = B("#32343C"), Margin = new Thickness(6, 14, 8, 12) });
            body.Children.Add(StatTitle("反代协议验真", "可选手动 2 轮 /v1/responses 探针 · 零 auth.json 访问"));

            string activeProvider = data != null ? (data.Provider ?? "") : "";
            var lastCall = data != null && data.Calls != null ? data.Calls.LastOrDefault() : null;
            string activeModel = lastCall != null && !String.IsNullOrEmpty(lastCall.Model) && lastCall.Model != "未知"
                ? lastCall.Model
                : (data != null && !String.IsNullOrEmpty(data.ActiveModel) ? data.ActiveModel : "gpt-6.3-astra");
            string activeTier = lastCall != null ? lastCall.ServiceTier : "priority";

            var resolved = ProxyWireProbe.ResolveProviderFromConfig(activeProvider);
            var box = new StackPanel();

            var topLine = new DockPanel { Margin = new Thickness(4, 2, 4, 4) };
            bool canRun = resolved.Eligible && !wireProbeRunning && PulseUpdater.NetworkEnabled;
            var runBtn = Choice(wireProbeRunning ? "正在执行 2 轮验真…" : "一键执行 2 轮协议验真", canRun, delegate
            {
                if (wireProbeRunning || !resolved.Eligible || !PulseUpdater.NetworkEnabled) return;
                wireProbeRunning = true;
                Draw();
                Task.Run(delegate
                {
                    var rep = ProxyWireProbe.ExecuteProbe(resolved, activeModel, activeTier, null, 600);
                    w.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        wireProbeRunning = false;
                        latestWireReport = rep;
                        if (rep != null && rep.Verdict != null)
                        {
                            health.RecordWireProbeVerdict(rep.Verdict);
                            InvalidateDiagnosticsCache();
                        }
                        if (!closed) Draw();
                    }));
                });
            });
            runBtn.IsEnabled = canRun;
            DockPanel.SetDock(runBtn, Dock.Right);
            topLine.Children.Add(runBtn);

            string modeSummary = resolved.Eligible
                ? ("当前服务商：" + resolved.ProviderId + "   ·   待验模型：" + activeModel + "   ·   消耗约 1.5k 输入 Token")
                : (String.IsNullOrWhiteSpace(activeProvider) || activeProvider.Equals("openai", StringComparison.OrdinalIgnoreCase)
                    ? "当前会话为官方订阅直连 (openai) · 无需反代协议探针，可直接使用上方认知盲测 v2"
                    : ("当前服务商 (" + activeProvider + ") 暂不可用：" + resolved.IneligibleReason));
            var modeText = T(modeSummary, resolved.Eligible ? Text2 : Muted, 13);
            modeText.TextWrapping = TextWrapping.Wrap;
            topLine.Children.Add(modeText);
            box.Children.Add(topLine);

            if (latestWireReport != null)
            {
                string col = latestWireReport.Level == 3 ? "#FF6375"
                    : latestWireReport.Level == 2 ? "#FF903F"
                    : latestWireReport.Level == 1 ? "#F9BF51"
                    : (latestWireReport.Verdict != null ? Green : Text2);
                var head = T(latestWireReport.Headline, col, 13, true);
                head.TextWrapping = TextWrapping.Wrap;
                head.Margin = new Thickness(4, 4, 4, 2);
                box.Children.Add(head);

                if (!String.IsNullOrEmpty(latestWireReport.Detail))
                {
                    var det = T(latestWireReport.Detail, Text2, 12.5);
                    det.TextWrapping = TextWrapping.Wrap;
                    det.Margin = new Thickness(4, 1, 4, 2);
                    box.Children.Add(det);
                }
            }
            else
            {
                var hint = T("仅在用户点击时向 config.toml 中配置的 HTTPS 自定义服务商发送 2 轮最小化流式校准请求，核验 resp_ 标识、实测返回模型、Fast 档位过滤、encrypted_content 往返兼容性与前缀缓存粘滞度。", Muted, 12.5);
                hint.TextWrapping = TextWrapping.Wrap;
                hint.Margin = new Thickness(4, 3, 4, 2);
                box.Children.Add(hint);
            }

            body.Children.Add(Surface(box, 10));
        }
    }
}
