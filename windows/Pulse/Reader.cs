using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Pulse
{
    public class Snapshot
    {
        public string Id, Error, ActiveTurn, Title, Provider, ActiveModel;
        public long ActiveStartMs;
        public bool CustomProvider, WindowMatched;
        public Session[] Sessions = new Session[0];
        public Call[] Calls = new Call[0];
        public bool Active;
        public DateTime Updated;
        public long ContextLimit;
        public long ProbeVersion;
    }

    public class Session
    {
        public string Id, Label, Title, Project;
        internal string ProjectKey; // In-memory grouping key only. Never render or transmit the path.
        public DateTime Updated;
        public bool Active;
        public override string ToString() { return Label; }
    }

    public class Call
    {
        public string Model, RequestedModel = "", ResponseModel = "", Turn, ResponseId, ThreadId, Provider;
        public bool CustomProvider, ContextCompacted, FirstResponseFromTool, SawResponseItems, SawSubAgentActivity, SawToolCall;
        public DateTime Time;
        public long Input, Cached, CacheWrite, Output, Reasoning, TurnReasoningTokens;
        public double Seconds, FirstMessageSeconds, FirstResponseSeconds;
        public long? LocalThinkingMs, LocalStreamSpanMs;
        public int LocalStreamTokens, EncryptedReasoningBytes, TurnEncryptedReasoningBytes, ReasoningItemCount;
        public double? LocalReasoningTokPerSec, LocalStreamTokPerSec, PrimaryUsedPct;
        public string FirstLabel, FirstNote, ServiceTier = "", ReportedServiceTier = "", Effort = "", PlanType = "", IncompleteReason = "", DetectedProbeReply = "";

        internal Call WithRateLimits(string plan, double? usedPct)
        {
            var copy = (Call)MemberwiseClone();
            if (plan.Length > 0 && !String.Equals(plan, PlanType, StringComparison.OrdinalIgnoreCase))
            {
                copy.PlanType = plan;
                copy.PrimaryUsedPct = null;
            }
            if (usedPct.HasValue) copy.PrimaryUsedPct = usedPct;
            return copy;
        }

        internal Call WithDetectedProbeReply(string probeReply)
        {
            if (String.IsNullOrEmpty(probeReply)) return this;
            var copy = (Call)MemberwiseClone();
            copy.DetectedProbeReply = probeReply;
            return copy;
        }
    }

    public sealed class Reader
    {
        sealed class Entry
        {
            public string Id, Path, Label, Provider, Project, ProjectKey, Parent;
            public DateTime Created;
            public bool Child, Running, Archived;
            public DateTime Last, Written;
            public long Length, Position, Access;
            public UsageState State;
            public bool Active
            {
                get
                {
                    var age = DateTime.UtcNow - Last;
                    return !Archived && Running && age > TimeSpan.FromMinutes(-1) && age < TimeSpan.FromHours(1);
                }
            }
        }

        readonly string root, home;
        readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal Func<IntPtr, string> WindowResolver { get; set; }
        DateTime namesWrite;
        bool partialScan;
        long namesSize = -1, access;
        static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(3);
        readonly Dictionary<string, Entry> index = new Dictionary<string, Entry>();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 4194304 };
        readonly byte[] buffer = new byte[65536];
        readonly object gate = new object();
        static readonly Regex Stamp = new Regex("^\\s*\\{\\s*\"timestamp\"\\s*:\\s*\"([^\"]{12,42})\"");
        DateTime scanAt;
        static readonly Regex TaskMarker = new Regex(
            @"""type""\s*:\s*""(task_started|task_complete|task_completed|turn_aborted|turn_cancelled|task_cancelled)""");
        internal const long MaxStepTokens = 1000000000L;
        static readonly Regex ConfigSectionRegex = new Regex(@"^\s*\[([^\]]+)\]\s*(?:#.*)?$");
        static readonly Regex RequiresOpenAiAuthRegex = new Regex(@"^\s*(?:""requires_openai_auth""|'requires_openai_auth'|requires_openai_auth)\s*=\s*(true|false)\b", RegexOptions.IgnoreCase);
        static readonly Regex ProbeTupleLineRegex = new Regex(@"(?:^|\r?\n)\s*(\d{6}(?:\s+-?\d+){6})\s*(?:$|\r?\n)", RegexOptions.CultureInvariant);

        internal static string[] ParseTomlSectionSegments(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return new string[0];
            var segments = new List<string>();
            int i = 0, n = raw.Length;
            while (i < n)
            {
                while (i < n && Char.IsWhiteSpace(raw[i])) i++;
                if (i >= n) break;
                char q = raw[i];
                if (q == '"' || q == '\'')
                {
                    i++;
                    var sb = new StringBuilder();
                    bool closed = false;
                    while (i < n)
                    {
                        char ch = raw[i++];
                        if (q == '"' && ch == '\\' && i < n)
                        {
                            sb.Append(raw[i++]);
                            continue;
                        }
                        if (ch == q) { closed = true; break; }
                        sb.Append(ch);
                    }
                    if (!closed) return new string[0];
                    segments.Add(sb.ToString().Trim());
                    while (i < n && Char.IsWhiteSpace(raw[i])) i++;
                    if (i < n)
                    {
                        if (raw[i] != '.') return new string[0];
                        i++;
                    }
                }
                else
                {
                    int start = i;
                    while (i < n && raw[i] != '.') i++;
                    string part = raw.Substring(start, i - start).Trim();
                    if (part.Length == 0) return new string[0];
                    segments.Add(part);
                    if (i < n && raw[i] == '.') i++;
                }
            }
            return segments.ToArray();
        }

        static readonly object configCacheGate = new object();
        static string cachedConfigPath = "";
        static long cachedConfigLen = -1;
        static DateTime cachedConfigWrite = DateTime.MinValue;
        static HashSet<string> cachedOpenAiAuthProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static string Home
        {
            get
            {
                var alternate = Environment.GetEnvironmentVariable("CODEX_HOME");
                return !String.IsNullOrWhiteSpace(alternate) ? alternate :
                    Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE")
                        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            }
        }

        public Reader() : this(Path.Combine(Home, "sessions")) { }
        internal Reader(string directory)
        {
            root = Path.GetFullPath(directory);
            home = new DirectoryInfo(root).Parent.FullName;
        }

        // Strict privacy-safe digits-only extractor: returns at most 96 ASCII digits/spaces/minus, zero prose.
        public static string ExtractProbeReply(string text)
        {
            if (String.IsNullOrEmpty(text)) return "";
            var m = ProbeTupleLineRegex.Match(text);
            if (!m.Success) return "";
            string tuple = Regex.Replace(m.Groups[1].Value.Trim(), @"\s+", " ");
            if (tuple.Length < 19 || tuple.Length > 96) return "";
            for (int i = 0; i < tuple.Length; i++)
            {
                char ch = tuple[i];
                if (!((ch >= '0' && ch <= '9') || ch == ' ' || ch == '-'))
                    return "";
            }
            return tuple;
        }

        // Client-only provider classification (never touches auth.json):
        // OfficialSubscription: "", "openai", "unknown", or config.toml [model_providers.<id>] requires_openai_auth = true.
        // CustomProxy: non-empty provider != "openai" with requires_openai_auth != true.
        public static bool IsCustomProvider(string provider)
        {
            return IsCustomProvider(provider, Home);
        }

        internal static bool IsCustomProvider(string provider, string codexHome)
        {
            if (String.IsNullOrWhiteSpace(provider)) return false;
            string p = provider.Trim();
            if (p.Equals("openai", StringComparison.OrdinalIgnoreCase) ||
                p.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                return false;
            return !RequiresOpenAiAuth(p, codexHome);
        }

        internal static bool RequiresOpenAiAuth(string provider, string codexHome)
        {
            if (String.IsNullOrWhiteSpace(provider) || String.IsNullOrWhiteSpace(codexHome)) return false;
            string cfgPath;
            try { cfgPath = Path.GetFullPath(Path.Combine(codexHome, "config.toml")); }
            catch { return false; }

            lock (configCacheGate)
            {
                try
                {
                    var fi = new FileInfo(cfgPath);
                    if (!fi.Exists)
                    {
                        if (String.Equals(cachedConfigPath, cfgPath, StringComparison.OrdinalIgnoreCase))
                        {
                            cachedOpenAiAuthProviders.Clear();
                            cachedConfigLen = -1;
                        }
                        return false;
                    }
                    if (!String.Equals(cachedConfigPath, cfgPath, StringComparison.OrdinalIgnoreCase) ||
                        cachedConfigLen != fi.Length || cachedConfigWrite != fi.LastWriteTimeUtc)
                    {
                        var authSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        string sectionProvider = "";
                        foreach (string rawLine in File.ReadLines(cfgPath, Encoding.UTF8))
                        {
                            string line = rawLine.Trim();
                            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                            if (line.StartsWith("[", StringComparison.Ordinal))
                            {
                                var sm = ConfigSectionRegex.Match(line);
                                var segs = sm.Success ? ParseTomlSectionSegments(sm.Groups[1].Value) : new string[0];
                                sectionProvider = (segs.Length == 2 && segs[0].Equals("model_providers", StringComparison.OrdinalIgnoreCase))
                                    ? segs[1] : "";
                                continue;
                            }
                            if (sectionProvider.Length == 0) continue;
                            var am = RequiresOpenAiAuthRegex.Match(line);
                            if (am.Success && am.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase))
                                authSet.Add(sectionProvider);
                        }
                        cachedConfigPath = cfgPath;
                        cachedConfigLen = fi.Length;
                        cachedConfigWrite = fi.LastWriteTimeUtc;
                        cachedOpenAiAuthProviders = authSet;
                    }
                    return cachedOpenAiAuthProviders.Contains(provider.Trim());
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }

        static object Get(Map map, string key)
        {
            object val;
            return map != null && map.TryGetValue(key, out val) ? val : null;
        }

        static string Str(Map map, string key) { return Get(map, key) as string ?? ""; }
        static Map Obj(Map map, string key) { return Get(map, key) as Map; }
        static long Num(Map map, string key)
        {
            var val = Get(map, key);
            return val is long ? (long)val : val is int ? (int)val : 0;
        }

        static double? OptFloat(Map map, string key)
        {
            var val = Get(map, key);
            if (val is double) return (double)val;
            if (val is decimal) return (double)(decimal)val;
            if (val is int) return (int)val;
            if (val is long) return (long)val;
            return null;
        }

        static DateTime ParseDate(string s)
        {
            DateTime t;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)
                ? t : DateTime.MinValue;
        }

        static FileStream Open(string file)
        {
            return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        Map Parse(string line)
        {
            try { return json.DeserializeObject(line) as Map; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
        }

        // Only explicitly indexed UI names are used. Do not derive a title from
        // the first message or any other part of the conversation.
        void RefreshNames()
        {
            var file = new FileInfo(Path.Combine(home, "session_index.jsonl"));
            try
            {
                if (!file.Exists) { names.Clear(); namesSize = -1; return; }
                if (namesSize == file.Length && namesWrite == file.LastWriteTimeUtc) return;
                var fresh = new Dictionary<string, string>();
                using (var reader = new StreamReader(Open(file.FullName), Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0 || line.Length > 65536) continue;
                        var item = Parse(line);
                        Guid id;
                        if (!Guid.TryParseExact(Str(item, "id"), "D", out id)) continue;
                        var title = Regex.Replace(Str(item, "thread_name").Trim(), @"\s+", " ");
                        if (title.Length > 0) fresh[id.ToString("D")] = title;
                        else fresh.Remove(id.ToString("D"));
                    }
                }
                names.Clear();
                foreach (var item in fresh) names.Add(item.Key, item.Value);
                namesSize = file.Length;
                namesWrite = file.LastWriteTimeUtc;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        string Title(Entry e)
        {
            string name;
            return names.TryGetValue(e.Id, out name) ? name : "";
        }

        Entry Describe(FileInfo file, string id)
        {
            using (var input = new StreamReader(Open(file.FullName), Encoding.UTF8))
            {
                var line = input.ReadLine();
                if (String.IsNullOrEmpty(line)) return null;
                var meta = Parse(line);
                if (Str(meta, "type") != "session_meta") return null;
                var payload = Obj(meta, "payload");
                Guid metaId;
                if (Guid.TryParse(Str(payload, "id"), out metaId) && metaId.ToString("D") != id) return null;
                var source = Obj(payload, "source");
                var thread = Str(payload, "thread_source");
                bool child = Get(source, "subagent") != null || Get(source, "sub_agent") != null
                    || Get(payload, "agent_role") != null || Get(payload, "agent_nickname") != null
                    || (Get(payload, "parent_thread_id") != null && String.IsNullOrEmpty(Str(payload, "forked_from_id")))
                    || thread.Equals("guardian_review", StringComparison.OrdinalIgnoreCase)
                    || Str(payload, "source").StartsWith("subagent", StringComparison.OrdinalIgnoreCase)
                    || Str(payload, "source").StartsWith("import", StringComparison.OrdinalIgnoreCase)
                    || Str(payload, "originator").IndexOf("external-agent-import", StringComparison.OrdinalIgnoreCase) >= 0
                    || thread.StartsWith("sub", StringComparison.OrdinalIgnoreCase)
                    || thread.StartsWith("import", StringComparison.OrdinalIgnoreCase);
                if (!child)
                {
                    var line2 = input.ReadLine();
                    if (!String.IsNullOrEmpty(line2) && line2.IndexOf("\"external-import-turn-", StringComparison.Ordinal) >= 0)
                        child = true;
                }
                var created = ParseDate(Str(payload, "timestamp"));
                if (created == DateTime.MinValue) created = ParseDate(Str(meta, "timestamp"));
                if (created == DateTime.MinValue) created = file.CreationTimeUtc;
                var label = created.ToLocalTime().ToString("MM-dd HH:mm") + "  ·  " + id.Substring(id.Length - 6);
                var cwd = Str(payload, "cwd").TrimEnd('\\', '/');
                var leaf = cwd.Substring(Math.Max(cwd.LastIndexOf('/'), cwd.LastIndexOf('\\')) + 1);
                string projectKey = cwd;
                if (cwd.Contains("\\") || cwd.Length >= 2 && cwd[1] == ':')
                {
                    projectKey = projectKey.Replace('/', '\\');
                    if (projectKey.StartsWith(@"\\?\", StringComparison.Ordinal)) projectKey = projectKey.Substring(4);
                    projectKey = projectKey.ToUpperInvariant();
                }
                return new Entry
                {
                    Id = id,
                    Label = label,
                    Child = child,
                    Last = created,
                    Created = created,
                    Path = file.FullName,
                    Project = leaf,
                    ProjectKey = projectKey,
                    Parent = Str(payload, "forked_from_id"),
                    Provider = Str(payload, "model_provider")
                };
            }
        }

        // Read only the tail on metadata refresh. For a recent conversation with
        // a long ongoing turn, search back to its last actual task lifecycle event.
        void Refresh(Entry entry, FileInfo file)
        {
            long size = file.Length;
            var written = file.LastWriteTimeUtc;
            if (entry.Length == size && entry.Written == written) return;
            bool reset = size <= entry.Length;
            if (reset)
            {
                entry.State = null;
                entry.Position = 0;
                entry.Running = false;
                var fresh = Describe(file, entry.Id);
                if (fresh == null) { index.Remove(entry.Id); partialScan = true; return; }
                entry.Provider = fresh.Provider;
                entry.Project = fresh.Project;
                entry.ProjectKey = fresh.ProjectKey;
                entry.Created = fresh.Created;
                entry.Child = fresh.Child;
                entry.Parent = fresh.Parent;
                if (entry.Child) return;
            }
            using (var f = Open(file.FullName))
            {
                long offset = size;
                long floor = reset ? 0 : Math.Max(0, entry.Length - 1024);
                bool gotTime = false, gotStatus = false;
                while (offset > floor)
                {
                    long start = Math.Max(floor, offset - buffer.Length);
                    f.Position = start;
                    int n = f.Read(buffer, 0, (int)(offset - start));
                    if (n < 1) break;
                    int end = n;
                    for (int i = n - 1; i >= -1; i--)
                    {
                        if (i >= 0 && buffer[i] != 10) continue;
                        int len = Math.Min(384, end - i - 1);
                        end = i;
                        if (len < 24 || (i < 0 && start > 0)) continue;
                        var head = Encoding.UTF8.GetString(buffer, i + 1, len);
                        var match = Stamp.Match(head);
                        if (!match.Success) continue;
                        if (!gotTime)
                        {
                            var stamp = ParseDate(match.Groups[1].Value);
                            if (stamp == DateTime.MinValue) continue;
                            entry.Last = stamp;
                            gotTime = true;
                            if (DateTime.UtcNow - stamp > TimeSpan.FromHours(1))
                            {
                                entry.Running = false;
                                gotStatus = true;
                                break;
                            }
                        }
                        if (!head.Contains("\"event_msg\"")) continue;
                        var marker = TaskMarker.Match(head);
                        if (marker.Success)
                        {
                            entry.Running = marker.Groups[1].Value == "task_started";
                            gotStatus = true;
                            break;
                        }
                    }
                    if (gotStatus || start == floor) break;
                    offset = start + 385;
                }
            }
            entry.Length = size;
            entry.Written = written;
        }

        void Discover()
        {
            partialScan = false;
            var dir = new DirectoryInfo(root);
            var seen = new HashSet<string>();
            IEnumerable<FileInfo> files = dir.Exists ? dir.EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories)
                : Enumerable.Empty<FileInfo>();
            var archive = new DirectoryInfo(Path.Combine(home, "archived_sessions"));
            if (dir.Name.Equals("sessions", StringComparison.OrdinalIgnoreCase) && archive.Exists)
                files = files.Concat(archive.EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories));
            string archivePrefix = archive.FullName + Path.DirectorySeparatorChar;
            files = files.OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (var f in files)
            {
                string stem = Path.GetFileNameWithoutExtension(f.Name);
                if (stem.Length < 36) continue;
                string id = stem.Substring(stem.Length - 36);
                Guid uuid;
                if (!Guid.TryParseExact(id, "D", out uuid)) continue;
                id = uuid.ToString("D");
                if (!seen.Add(id)) continue;
                try
                {
                    Entry e;
                    if (!index.TryGetValue(id, out e) || e.Path != f.FullName)
                    {
                        e = Describe(f, id);
                        if (e == null) { partialScan = true; continue; }
                        e.Archived = f.FullName.StartsWith(archivePrefix, StringComparison.OrdinalIgnoreCase);
                        index[id] = e;
                    }
                    if (!e.Child) Refresh(e, f);
                }
                catch (IOException) { partialScan = true; }
                catch (UnauthorizedAccessException) { partialScan = true; }
            }
            foreach (var id in index.Keys.Where(id => !seen.Contains(id)).ToArray()) index.Remove(id);
            scanAt = DateTime.UtcNow + ScanInterval;
        }

        sealed class UsageState
        {
            public readonly List<Call> Calls = new List<Call>();
            public readonly HashSet<string> ResponseIds = new HashSet<string>();
            readonly string homeDir;
            readonly JavaScriptSerializer msgJson = new JavaScriptSerializer { MaxJsonLength = 524288 };
            public string RequestedModel = "", Turn = "", Provider, ThreadId;
            public string ServiceTier = "", Effort = "", PlanType = "";
            long lastCallTotal, turnCumulativeReasoning;
            int turnCumulativeEncryptedBytes;
            public DateTime Start, Dispatch, First, FirstEvent, FirstTool, Updated;
            public string StartedTurn = "", ActiveModel = "";
            public DateTime ActiveStart;
            public bool Active, HasRecords, Incomplete;
            bool sawTool, sawMessage, sawReasoning, sawResponseItems, sawSubAgentActivity;
            bool timingAttempted, generatedTurn, pendingCompaction, reasoningInvalid;
            long reasoningSpanMs, lastReasoningEndMs, msgSpanMs;
            int reasoningItems, reasoningItemCount, msgTokens, msgItems, encryptedReasoningBytes;
            string pendingProbeReply = "", responseItemModel = "", responseItemIncomplete = "";

            static readonly Regex ResponseType = new Regex(
                @"^\s*\{\s*""timestamp""\s*:\s*""([^""]+)""\s*,\s*(?:""ordinal""\s*:\s*\d+\s*,\s*)?""type""\s*:\s*""response_item""\s*,\s*""payload""\s*:\s*\{\s*""type""\s*:\s*""([a-z_]+)""");
            static readonly Regex AssistantRole = new Regex(@"""role""\s*:\s*""assistant""");
            static readonly Regex CompactedType = new Regex(@"^\s*\{\s*""timestamp""\s*:\s*""[^""]+""\s*,\s*(?:""ordinal""\s*:\s*\d+\s*,\s*)?""type""\s*:\s*""compacted""");
            static readonly byte[] EncKeyMarker = Encoding.ASCII.GetBytes("\"encrypted_content\"");

            static bool IsAsciiSpace(byte b)
            {
                return b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n';
            }

            static int ScanEncryptedLength(byte[] data, int len)
            {
                if (data == null || len <= EncKeyMarker.Length + 3) return 0;
                int limit = len - EncKeyMarker.Length - 2;
                int total = 0;
                for (int i = 0; i <= limit; i++)
                {
                    if (data[i] != EncKeyMarker[0]) continue;
                    bool match = true;
                    for (int j = 1; j < EncKeyMarker.Length; j++)
                    {
                        if (data[i + j] != EncKeyMarker[j]) { match = false; break; }
                    }
                    if (!match) continue;
                    int pos = i + EncKeyMarker.Length;
                    while (pos < len && IsAsciiSpace(data[pos])) pos++;
                    if (pos >= len || data[pos] != (byte)':') { i = pos - 1; continue; }
                    pos++;
                    while (pos < len && IsAsciiSpace(data[pos])) pos++;
                    if (pos >= len || data[pos] != (byte)'"') { i = pos - 1; continue; }
                    pos++;
                    int count = 0;
                    bool closed = false;
                    while (pos < len)
                    {
                        byte b = data[pos++];
                        if (b == (byte)'\\') { if (pos < len) pos++; continue; }
                        if (b == (byte)'"') { closed = true; break; }
                        count++;
                    }
                    if (closed)
                        total = total > Int32.MaxValue - count ? Int32.MaxValue : total + count;
                    i = pos - 1;
                }
                return total;
            }

            void ScanAssistantMessageForProbe(byte[] rawData, int rawLen)
            {
                if (rawData == null || rawLen <= 20 || rawLen > 262144) return;
                try
                {
                    string rawText = Encoding.UTF8.GetString(rawData, 0, rawLen);
                    var rec = msgJson.DeserializeObject(rawText) as Map;
                    var payload = Obj(rec, "payload");
                    if (payload == null) return;
                    if (!String.Equals(Str(payload, "role"), "assistant", StringComparison.OrdinalIgnoreCase))
                        return;
                    string itemModel = Str(payload, "model");
                    if (itemModel.Length > 0) responseItemModel = itemModel;
                    string inc = Str(Obj(payload, "incomplete_details"), "reason");
                    if (inc.Length == 0 && Str(payload, "status") == "incomplete") inc = "incomplete";
                    if (inc.Length > 0) responseItemIncomplete = inc;

                    string directText = Str(payload, "text");
                    if (directText.Length > 0)
                    {
                        string p = ExtractProbeReply(directText);
                        if (p.Length > 0) { pendingProbeReply = p; return; }
                    }
                    object contentObj = Get(payload, "content");
                    if (contentObj is string)
                    {
                        string p = ExtractProbeReply((string)contentObj);
                        if (p.Length > 0) { pendingProbeReply = p; return; }
                    }
                    var arr = contentObj as object[];
                    var list = contentObj as System.Collections.ArrayList;
                    if (arr != null)
                    {
                        foreach (var part in arr)
                        {
                            var pm = part as Map;
                            if (pm == null) continue;
                            string p = ExtractProbeReply(Str(pm, "text"));
                            if (p.Length > 0) { pendingProbeReply = p; return; }
                        }
                    }
                    else if (list != null)
                    {
                        foreach (var part in list)
                        {
                            var pm = part as Map;
                            if (pm == null) continue;
                            string p = ExtractProbeReply(Str(pm, "text"));
                            if (p.Length > 0) { pendingProbeReply = p; return; }
                        }
                    }
                }
                catch { }
            }

            public void AcceptCompactionHeader(string header)
            {
                if (CompactedType.IsMatch(header)) pendingCompaction = true;
            }

            public void AcceptResponseItem(string header, byte[] rawData, int rawLen)
            {
                var match = ResponseType.Match(header);
                if (!match.Success) return;
                var stamp = ParseDate(match.Groups[1].Value);
                var kind = match.Groups[2].Value;
                if (kind == "agent_message")
                {
                    // Inbound multi-agent / subagent message injected into input context, NEVER an assistant reply.
                    sawSubAgentActivity = true;
                    if (!sawMessage && !sawTool && !sawReasoning && Active && stamp != DateTime.MinValue && stamp > Dispatch)
                        Dispatch = stamp;
                    return;
                }
                if (kind == "message" && AssistantRole.IsMatch(header))
                {
                    sawMessage = true;
                    sawResponseItems = true;
                    ScanAssistantMessageForProbe(rawData, rawLen);
                }
                else if (kind == "reasoning")
                {
                    sawReasoning = true;
                    sawResponseItems = true;
                    reasoningItemCount++;
                    int encAdd = ScanEncryptedLength(rawData, rawLen);
                    encryptedReasoningBytes = encryptedReasoningBytes > Int32.MaxValue - encAdd ? Int32.MaxValue : encryptedReasoningBytes + encAdd;
                }
                else if (kind == "function_call_output" || kind == "custom_tool_call_output")
                {
                    if (!sawMessage && !sawTool && !sawReasoning && Active && stamp != DateTime.MinValue && stamp > Dispatch)
                        Dispatch = stamp;
                }
                else if (kind.EndsWith("_call", StringComparison.Ordinal))
                {
                    sawTool = true;
                    sawResponseItems = true;
                    if (FirstTool == DateTime.MinValue && stamp != DateTime.MinValue) FirstTool = stamp;
                }
            }

            void ResetTiming(DateTime start)
            {
                Start = Dispatch = start;
                First = FirstEvent = FirstTool = DateTime.MinValue;
                sawTool = sawMessage = sawReasoning = sawResponseItems = sawSubAgentActivity = false;
                timingAttempted = reasoningInvalid = false;
                reasoningSpanMs = lastReasoningEndMs = msgSpanMs = 0;
                reasoningItems = reasoningItemCount = msgTokens = msgItems = encryptedReasoningBytes = 0;
                pendingProbeReply = responseItemModel = responseItemIncomplete = "";
            }

            void ResetTurnAccumulators()
            {
                turnCumulativeReasoning = 0;
                turnCumulativeEncryptedBytes = 0;
            }

            public long Limit, Total;
            public UsageState(Entry e, string codexHome)
            {
                Provider = e.Provider;
                ThreadId = e.Id;
                homeDir = codexHome;
            }

            public void Accept(Map record)
            {
                var now = ParseDate(Str(record, "timestamp"));
                var kind = Str(record, "type");
                var payload = Obj(record, "payload");
                if (payload == null || now == DateTime.MinValue) return;
                var thread = Str(payload, "thread_id");
                if (thread != "" && !String.Equals(thread, ThreadId, StringComparison.OrdinalIgnoreCase))
                {
                    if (kind == "token_usage_record") { HasRecords = true; ResetTiming(DateTime.MinValue); }
                    return;
                }
                Updated = now;
                var type = Str(payload, "type");
                var turnId = Str(payload, "turn_id");
                var response = Str(payload, "response_id");
                if (kind == "token_usage_record" && response.Length > 0 && ResponseIds.Contains(response)) return;

                if (kind == "turn_context" || kind == "token_usage_record")
                {
                    if (!generatedTurn && !String.IsNullOrEmpty(turnId) && !String.IsNullOrEmpty(Turn) && turnId != Turn)
                    {
                        ResetTiming(DateTime.MinValue);
                        ResetTurnAccumulators();
                    }
                    var provider = Str(payload, "model_provider");
                    if (!String.IsNullOrWhiteSpace(provider) && !String.Equals(provider, Provider, StringComparison.OrdinalIgnoreCase))
                    {
                        Provider = provider.Trim();
                        ServiceTier = Effort = PlanType = "";
                    }
                    if (kind == "turn_context")
                    {
                        string reqModel = Str(payload, "model");
                        if (reqModel.Length != 0)
                        {
                            RequestedModel = reqModel;
                            if (Active && StartedTurn != "" && turnId == StartedTurn)
                                ActiveModel = reqModel;
                        }
                        if (payload.ContainsKey("effort")) Effort = Str(payload, "effort").Trim().ToLowerInvariant();
                        if (payload.ContainsKey("service_tier")) ServiceTier = Str(payload, "service_tier").Trim().ToLowerInvariant();
                    }
                    if (turnId != "")
                    {
                        if (Turn != "" && Turn != turnId) ResetTurnAccumulators();
                        Turn = turnId;
                        generatedTurn = false;
                    }
                }

                if (kind == "token_usage_record")
                {
                    var usage = Obj(payload, "usage");
                    if (usage == null) { Incomplete = true; ResetTiming(now); return; }
                    if (response.Length > 0) ResponseIds.Add(response);

                    string respModel = Str(payload, "response_model");
                    if (respModel.Length == 0) respModel = Str(payload, "model");
                    if (respModel.Length == 0) respModel = Str(usage, "model");
                    if (respModel.Length == 0) respModel = responseItemModel;

                    if (Active && StartedTurn != "" && turnId == StartedTurn && String.IsNullOrEmpty(ActiveModel))
                        ActiveModel = RequestedModel.Length > 0 ? RequestedModel : respModel;

                    string repTier = Str(payload, "service_tier");
                    if (repTier.Length == 0) repTier = Str(usage, "service_tier");
                    repTier = repTier.Trim().ToLowerInvariant();

                    string incReason = Str(Obj(payload, "incomplete_details"), "reason");
                    if (incReason.Length == 0) incReason = Str(payload, "incomplete_reason");
                    if (incReason.Length == 0 && Str(payload, "status") == "incomplete") incReason = "incomplete";
                    if (incReason.Length == 0) incReason = responseItemIncomplete;

                    var turnUsage = Obj(payload, "turn_token_usage");
                    long? turnRsnFromRecord = turnUsage != null && turnUsage.ContainsKey("reasoning_output_tokens")
                        ? (long?)Math.Max(0L, Math.Min(MaxStepTokens * 100L, Num(turnUsage, "reasoning_output_tokens"))) : null;

                    long newTotal = Num(Obj(payload, "thread_token_usage"), "total_tokens");
                    double? usedPct = null;
                    if (newTotal > 0 && newTotal == lastCallTotal && Calls.Count != 0)
                    {
                        var tail = Calls[Calls.Count - 1];
                        if (tail.Turn == Turn && tail.Provider == Provider && String.IsNullOrEmpty(tail.ResponseId))
                        {
                            Calls.RemoveAt(Calls.Count - 1);
                            turnCumulativeReasoning = Math.Max(0L, turnCumulativeReasoning - tail.Reasoning);
                            turnCumulativeEncryptedBytes = Math.Max(0, turnCumulativeEncryptedBytes - tail.EncryptedReasoningBytes);
                            usedPct = tail.PrimaryUsedPct;
                            Start = tail.Seconds > 0 ? tail.Time.ToUniversalTime().AddSeconds(-tail.Seconds) : DateTime.MinValue;
                            Dispatch = Start;
                            First = tail.FirstMessageSeconds > 0 ? Start.AddSeconds(tail.FirstMessageSeconds) : DateTime.MinValue;
                            FirstEvent = !tail.FirstResponseFromTool && tail.FirstResponseSeconds > 0 && Dispatch != DateTime.MinValue
                                ? Dispatch.AddSeconds(tail.FirstResponseSeconds) : DateTime.MinValue;
                            FirstTool = tail.FirstResponseFromTool && tail.FirstResponseSeconds > 0 && Dispatch != DateTime.MinValue
                                ? Dispatch.AddSeconds(tail.FirstResponseSeconds) : DateTime.MinValue;
                            if (tail.LocalThinkingMs.HasValue) { reasoningSpanMs = tail.LocalThinkingMs.Value; reasoningItems = 1; }
                            if (tail.LocalStreamSpanMs.HasValue && tail.LocalStreamTokens > 0) { msgSpanMs = tail.LocalStreamSpanMs.Value; msgTokens = tail.LocalStreamTokens; msgItems = 1; }
                            encryptedReasoningBytes = tail.EncryptedReasoningBytes;
                            reasoningItemCount = tail.ReasoningItemCount;
                            sawResponseItems |= tail.SawResponseItems;
                            sawSubAgentActivity |= tail.SawSubAgentActivity;
                            pendingCompaction |= tail.ContextCompacted;
                            if (String.IsNullOrEmpty(pendingProbeReply)) pendingProbeReply = tail.DetectedProbeReply;
                            sawMessage = tail.FirstLabel == "缺计时";
                            sawTool = tail.SawToolCall || tail.FirstLabel == "工具";
                        }
                        else if (response == "") return;
                    }
                    HasRecords = true;
                    Total = newTotal;
                    Add(usage, now, response, newTotal, usedPct, respModel, repTier, incReason, turnRsnFromRecord);
                    return;
                }

                if (kind != "event_msg") return;
                switch (type)
                {
                    case "thread_settings_applied":
                        var ts = Obj(payload, "thread_settings");
                        if (ts != null)
                        {
                            string tsProvider = Str(ts, "model_provider_id");
                            if (String.IsNullOrWhiteSpace(tsProvider)) tsProvider = Str(ts, "model_provider");
                            if (!String.IsNullOrWhiteSpace(tsProvider) && !String.Equals(tsProvider.Trim(), Provider, StringComparison.OrdinalIgnoreCase))
                            {
                                Provider = tsProvider.Trim();
                                ServiceTier = Effort = PlanType = "";
                            }
                            if (ts.ContainsKey("service_tier")) ServiceTier = Str(ts, "service_tier").Trim().ToLowerInvariant();
                            if (ts.ContainsKey("reasoning_effort")) Effort = Str(ts, "reasoning_effort").Trim().ToLowerInvariant();
                            string tsModel = Str(ts, "model");
                            if (tsModel.Length != 0)
                            {
                                RequestedModel = tsModel;
                                if (Active && StartedTurn != "" && Turn == StartedTurn)
                                    ActiveModel = tsModel;
                            }
                        }
                        break;
                    case "task_started":
                        Active = true;
                        HasRecords = false;
                        ResetTiming(now);
                        ResetTurnAccumulators();
                        Turn = Str(payload, "turn_id");
                        StartedTurn = Turn;
                        ActiveStart = now;
                        ActiveModel = Str(payload, "model");
                        if (ActiveModel.Length != 0) RequestedModel = ActiveModel;
                        generatedTurn = Turn == "";
                        if (generatedTurn) Turn = now.Ticks.ToString(CultureInfo.InvariantCulture);
                        if (Num(payload, "model_context_window") > 0) Limit = Num(payload, "model_context_window");
                        break;
                    case "task_complete":
                    case "task_completed":
                    case "turn_aborted":
                    case "turn_cancelled":
                    case "task_cancelled":
                        if (Str(payload, "turn_id") != "" && Turn != "" && Str(payload, "turn_id") != Turn) break;
                        if (type == "task_complete" || type == "task_completed")
                        {
                            string lastAgentMsg = Str(payload, "last_agent_message");
                            if (lastAgentMsg.Length > 0 && Calls.Count > 0)
                            {
                                string probe = ExtractProbeReply(lastAgentMsg);
                                if (probe.Length > 0)
                                {
                                    var tailCall = Calls[Calls.Count - 1];
                                    if ((turnId == "" || tailCall.Turn == turnId || tailCall.Turn == Turn) &&
                                        String.IsNullOrEmpty(tailCall.DetectedProbeReply))
                                    {
                                        Calls[Calls.Count - 1] = tailCall.WithDetectedProbeReply(probe);
                                    }
                                }
                            }
                        }
                        Active = false;
                        ResetTiming(DateTime.MinValue);
                        break;
                    case "item_completed":
                        if (!generatedTurn && turnId != "" && Turn != "" && turnId != Turn) break;
                        var itemObj = Obj(payload, "item");
                        var itemKind = Str(itemObj, "type");
                        var started = Num(payload, "started_at_ms");
                        var completed = Num(payload, "completed_at_ms");
                        if (itemKind == "SubAgentActivity")
                        {
                            sawSubAgentActivity = true;
                            break;
                        }
                        if (itemKind == "UserMessage")
                        {
                            if (!sawMessage && !sawTool && !sawReasoning && Active)
                            {
                                var uAt = completed > 0 && completed < 253402300800000L
                                    ? DateTimeOffset.FromUnixTimeMilliseconds(completed).UtcDateTime : now;
                                if (uAt > Dispatch && uAt <= now.AddSeconds(1)) Dispatch = uAt;
                                else if (now > Dispatch) Dispatch = now;
                            }
                            break;
                        }
                        if (itemKind == "ContextCompaction")
                        {
                            pendingCompaction = true;
                            break;
                        }
                        if (itemKind == "Reasoning")
                        {
                            sawReasoning = true;
                            if (started > 0 && started < 253402300800000L)
                            {
                                var rStart = DateTimeOffset.FromUnixTimeMilliseconds(started).UtcDateTime;
                                if (rStart > Dispatch && rStart <= now && (FirstEvent == DateTime.MinValue || rStart < FirstEvent))
                                    FirstEvent = rStart;
                                if (completed >= started && completed < 253402300800000L)
                                {
                                    if (started < lastReasoningEndMs) reasoningInvalid = true;
                                    else { reasoningSpanMs += (completed - started); lastReasoningEndMs = completed; reasoningItems++; }
                                }
                                else reasoningInvalid = true;
                            }
                            break;
                        }
                        if (itemKind != "AgentMessage") break;
                        sawMessage = true;
                        if (String.IsNullOrEmpty(pendingProbeReply))
                        {
                            string itemText = Str(itemObj, "text");
                            if (itemText.Length > 0)
                            {
                                string p = ExtractProbeReply(itemText);
                                if (p.Length > 0) pendingProbeReply = p;
                            }
                        }
                        long contentTok = Num(payload, "content_token_count");
                        if (contentTok <= 0) break;
                        msgItems++;
                        if (started > 0 && started < 253402300800000L)
                        {
                            var candidate = DateTimeOffset.FromUnixTimeMilliseconds(started).UtcDateTime;
                            if (!timingAttempted)
                            {
                                timingAttempted = true;
                                if (candidate > Start && candidate <= now) First = candidate;
                            }
                            if (candidate > Dispatch && candidate <= now && (FirstEvent == DateTime.MinValue || candidate < FirstEvent))
                                FirstEvent = candidate;
                            if (completed > started && completed < 253402300800000L && msgItems == 1)
                            {
                                msgSpanMs = completed - started;
                                msgTokens = (int)Math.Min(Int32.MaxValue, contentTok);
                            }
                        }
                        else timingAttempted = true;
                        break;
                    case "token_count":
                        if (!generatedTurn && turnId != "" && Turn != "" && turnId != Turn) break;
                        var source = Str(payload, "model_provider");
                        if (source != "" && !String.Equals(source, Provider, StringComparison.OrdinalIgnoreCase)) break;
                        var info = Obj(payload, "info");
                        var last = Obj(info, "last_token_usage");
                        var total = Num(Obj(info, "total_token_usage"), "total_tokens");
                        var rl = Obj(payload, "rate_limits");
                        var plan = Str(rl, "plan_type").Trim();
                        var pct = OptFloat(Obj(rl, "primary"), "used_percent");
                        pct = pct >= 0 && pct <= 100 ? (double?)Math.Round(pct.Value, 1) : null;
                        if (Num(info, "model_context_window") > 0) Limit = Num(info, "model_context_window");
                        if (!HasRecords && last != null && (Num(last, "input_tokens") > 0 || Num(last, "output_tokens") > 0) && (total == 0 || total != Total))
                        {
                            if (plan.Length > 0) PlanType = plan;
                            string ckModel = Str(info, "model");
                            string ckTier = Str(info, "service_tier").Trim().ToLowerInvariant();
                            Add(last, now, "", total, pct, ckModel, ckTier, "", null);
                        }
                        else if (plan.Length > 0 || pct.HasValue)
                            ApplyRateLimits(now, total, response, plan, pct);
                        if (info != null) Total = total;
                        if (!sawMessage && !sawTool && Active && now > Start)
                        {
                            Start = now;
                            if (!sawReasoning && now > Dispatch) Dispatch = now;
                        }
                        break;
                }
            }

            void ApplyRateLimits(DateTime now, long total, string response, string plan, double? usedPct)
            {
                var tail = Calls.Count == 0 ? null : Calls[Calls.Count - 1];
                if (tail == null || (response == "" && total <= 0))
                {
                    if (plan.Length > 0) PlanType = plan;
                    return;
                }
                if (tail.Provider != Provider || tail.Turn != Turn ||
                    (response != "" && tail.ResponseId != response) ||
                    (total > 0 && total != lastCallTotal)) return;
                double age = (now - tail.Time.ToUniversalTime()).TotalSeconds;
                if (age < 0 || age > 5) return;
                if (plan.Length > 0) PlanType = plan;
                Calls[Calls.Count - 1] = tail.WithRateLimits(plan, usedPct);
            }

            void Add(Map usage, DateTime now, string responseId, long total, double? usedPct,
                string respModel, string repTier, string incReason, long? turnRsnFromRecord)
            {
                var seconds = Start == DateTime.MinValue || now <= Start ? 0 : (now - Start).TotalSeconds;
                var first = seconds > 0 && First > Start && First <= now ? (First - Start).TotalSeconds : 0;
                var rawInput = Num(usage, "input_tokens");
                var rawOutput = Num(usage, "output_tokens");
                if (rawInput < 0 || rawOutput < 0) { Incomplete = true; ResetTiming(now); return; }
                if (rawInput == 0 && rawOutput == 0) { ResetTiming(now); return; }
                long rawCached = Num(usage, "cached_input_tokens");
                long rawReasoning = Num(usage, "reasoning_output_tokens");
                long rawCacheWrite = Num(usage, "cache_write_input_tokens");
                if (rawInput > MaxStepTokens || rawOutput > MaxStepTokens || rawCached > rawInput || rawReasoning > rawOutput)
                    Incomplete = true;
                long input = Math.Min(MaxStepTokens, rawInput);
                long output = Math.Min(MaxStepTokens, rawOutput);
                long rsnOut = Math.Max(0L, Math.Min(output, rawReasoning));
                string label = "", note;
                if (first > 0)
                    note = "本机估算 · 从本步起点到首条助手消息开始，约 " + first.ToString("0.###", CultureInfo.InvariantCulture) + " 秒。";
                else if (sawMessage)
                {
                    label = "缺计时"; note = "检测到助手消息，但缺少有效的本步起点或首条消息开始时间。";
                }
                else if (sawTool)
                {
                    label = "工具"; note = "本步调用了工具，未记录助手正文。工具参数不计作首字。";
                }
                else if (output > 0 && output == rsnOut)
                {
                    label = "思考"; note = "本步输出全部为思考 Token，没有可计时的正文。";
                }
                else
                {
                    label = "—"; note = "未记录可验证的助手消息，无法估算本步首字。";
                }
                DateTime effDispatch = Dispatch != DateTime.MinValue && Dispatch < now ? Dispatch : Start;
                double firstResp = 0;
                bool fromTool = false;
                if (effDispatch != DateTime.MinValue && now > effDispatch)
                {
                    if (FirstEvent > effDispatch && FirstEvent <= now)
                        firstResp = (FirstEvent - effDispatch).TotalSeconds;
                    else if (FirstTool > effDispatch && FirstTool <= now)
                    {
                        firstResp = (FirstTool - effDispatch).TotalSeconds;
                        fromTool = true;
                    }
                }
                long? localThinkMs = null;
                double? localRsnTps = null;
                if (!reasoningInvalid && reasoningItems > 0 && reasoningSpanMs >= 250 && (seconds <= 0 || reasoningSpanMs <= seconds * 1000.0 + 1000.0))
                {
                    localThinkMs = reasoningSpanMs;
                    if (rsnOut >= 64) localRsnTps = Math.Round(rsnOut / (reasoningSpanMs / 1000.0), 1);
                }
                long? localStreamMs = null;
                int localStreamTok = 0;
                double? localStreamTps = null;
                long visibleMax = Math.Max(0L, output - rsnOut);
                if (msgItems == 1 && msgSpanMs >= 250 && msgTokens >= 80 && msgTokens <= visibleMax &&
                    (seconds <= 0 || msgSpanMs <= seconds * 1000.0 + 1000.0))
                {
                    localStreamMs = msgSpanMs;
                    localStreamTok = msgTokens;
                    localStreamTps = Math.Round(msgTokens / (msgSpanMs / 1000.0), 1);
                }
                bool compacted = pendingCompaction;
                pendingCompaction = false;
                long cachedTok = Math.Max(0L, Math.Min(input, rawCached));
                long cacheWriteTok = Math.Max(0L, Math.Min(input - cachedTok, rawCacheWrite));
                lastCallTotal = total;

                turnCumulativeReasoning = turnCumulativeReasoning > Int64.MaxValue - rsnOut ? Int64.MaxValue : turnCumulativeReasoning + rsnOut;
                turnCumulativeEncryptedBytes = turnCumulativeEncryptedBytes > Int32.MaxValue - encryptedReasoningBytes ? Int32.MaxValue : turnCumulativeEncryptedBytes + encryptedReasoningBytes;
                long effTurnRsn = turnRsnFromRecord.HasValue
                    ? Math.Max(turnCumulativeReasoning, turnRsnFromRecord.Value)
                    : turnCumulativeReasoning;

                string primaryModel = !String.IsNullOrEmpty(RequestedModel) ? RequestedModel
                    : (!String.IsNullOrEmpty(respModel) ? respModel : "未知");

                Calls.Add(new Call
                {
                    ThreadId = ThreadId,
                    Provider = Provider,
                    CustomProvider = IsCustomProvider(Provider, homeDir),
                    Model = primaryModel,
                    RequestedModel = RequestedModel ?? "",
                    ResponseModel = respModel ?? "",
                    Turn = Turn,
                    ResponseId = responseId ?? "",
                    Time = now.ToLocalTime(),
                    Input = input,
                    Cached = cachedTok,
                    CacheWrite = cacheWriteTok,
                    Output = output,
                    Reasoning = rsnOut,
                    TurnReasoningTokens = effTurnRsn,
                    Seconds = seconds,
                    FirstMessageSeconds = first,
                    FirstResponseSeconds = firstResp,
                    FirstResponseFromTool = fromTool,
                    LocalThinkingMs = localThinkMs,
                    LocalReasoningTokPerSec = localRsnTps,
                    LocalStreamSpanMs = localStreamMs,
                    LocalStreamTokens = localStreamTok,
                    LocalStreamTokPerSec = localStreamTps,
                    EncryptedReasoningBytes = encryptedReasoningBytes,
                    TurnEncryptedReasoningBytes = turnCumulativeEncryptedBytes,
                    ReasoningItemCount = reasoningItemCount,
                    SawResponseItems = sawResponseItems,
                    SawSubAgentActivity = sawSubAgentActivity,
                    SawToolCall = sawTool,
                    ContextCompacted = compacted,
                    ServiceTier = ServiceTier,
                    ReportedServiceTier = repTier ?? "",
                    Effort = Effort,
                    PlanType = PlanType,
                    PrimaryUsedPct = usedPct,
                    IncompleteReason = incReason ?? "",
                    DetectedProbeReply = pendingProbeReply ?? "",
                    FirstLabel = label,
                    FirstNote = note
                });
                if (Active && Turn == StartedTurn) ActiveStart = now;
                ResetTiming(now);
            }
        }

        // Only commit complete lines. A split UTF-8 character will be reread on the next poll.
        void ReadNew(Entry entry)
        {
            using (var f = Open(entry.Path))
            {
                long size = f.Length;
                entry.Access = ++access;
                if (entry.State == null || size < entry.Position)
                {
                    foreach (var old in index.Values.Where(e => e != entry && e.State != null)
                        .OrderByDescending(e => e.Access).Skip(5).ToArray())
                    {
                        old.State = null;
                        old.Position = 0;
                    }
                    entry.State = new UsageState(entry, home);
                    entry.Position = 0;
                }
                var state = entry.State;
                if (size == entry.Position) return;
                f.Position = entry.Position;
                using (var line = new MemoryStream())
                {
                    bool skip = false;
                    while (f.Position < size)
                    {
                        int n = f.Read(buffer, 0, (int)Math.Min(buffer.Length, size - f.Position));
                        if (n == 0) break;
                        for (int i = 0, start = 0; i < n; i++)
                        {
                            bool end = buffer[i] == 10;
                            if (!end && i != n - 1) continue;
                            int count = i - start + (end ? 0 : 1);
                            if (line.Length + count > 4194304) skip = true;
                            if (!skip) line.Write(buffer, start, count);
                            start = i + 1;
                            if (!end) continue;
                            if (!skip && line.Length > 0)
                            {
                                var data = line.GetBuffer();
                                int len = (int)line.Length;
                                var header = Encoding.UTF8.GetString(data, 0, Math.Min(len, 320));
                                if (header.Contains("\"response_item\"")) state.AcceptResponseItem(header, data, len);
                                else if (header.Contains("\"compacted\"")) state.AcceptCompactionHeader(header);
                                if (header.Contains("\"token_usage_record\"") || header.Contains("\"turn_context\"")
                                    || (header.Contains("\"event_msg\"") && (header.Contains("\"token_count\"")
                                    || header.Contains("\"task_") || header.Contains("\"turn_aborted\"") || header.Contains("\"turn_cancelled\"")
                                    || header.Contains("\"thread_settings_applied\"")
                                    || header.Contains("\"item_completed\"") && (header.Contains("\"AgentMessage\"")
                                        || header.Contains("\"Reasoning\"") || header.Contains("\"UserMessage\"")
                                        || header.Contains("\"ContextCompaction\"") || header.Contains("\"SubAgentActivity\"")))))
                                {
                                    var record = Parse(Encoding.UTF8.GetString(data, 0, len));
                                    if (record != null) state.Accept(record);
                                    else if (header.Contains("\"token_usage_record\"") || header.Contains("\"token_count\""))
                                        state.Incomplete = true;
                                }
                            }
                            entry.Position = f.Position - n + i + 1;
                            line.SetLength(0);
                            skip = false;
                        }
                    }
                }
            }
        }

        Session ToSession(Entry e)
        {
            var title = Title(e);
            return new Session
            {
                Id = e.Id,
                Title = title.Length > 0 ? title : e.Label,
                Project = e.Project,
                ProjectKey = e.ProjectKey,
                Active = e.Active,
                Updated = e.Last.ToLocalTime(),
                Label = title.Length == 0 ? e.Label : title + "  ·  " + e.Id.Substring(e.Id.Length - 6)
            };
        }

        public Snapshot ReadAllHistory()
        {
            return new Reader(root).CollectHistory();
        }

        int AncestorDepth(Entry entry)
        {
            int depth = 0;
            string curParent = entry != null ? entry.Parent : null;
            if (String.IsNullOrEmpty(curParent)) return 0;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!String.IsNullOrEmpty(entry.Id)) visited.Add(entry.Id);
            while (!String.IsNullOrEmpty(curParent) && visited.Add(curParent))
            {
                depth++;
                Entry parentEntry;
                if (!index.TryGetValue(curParent, out parentEntry)) break;
                curParent = parentEntry.Parent;
            }
            return depth;
        }

        Snapshot CollectHistory()
        {
            var result = new Snapshot { Title = "全部会话", CustomProvider = false };
            var records = new List<Call>();
            var userSessions = new List<Session>();
            var responses = new HashSet<string>(StringComparer.Ordinal);
            var turnsBySession = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            bool incomplete = false;
            try
            {
                RefreshNames();
                Discover();
                incomplete = partialScan;
                foreach (var entry in index.Values.Where(e => !e.Child)
                    .OrderBy(e => AncestorDepth(e)).ThenBy(e => e.Created).ToArray())
                {
                    userSessions.Add(ToSession(entry));
                    try
                    {
                        ReadNew(entry);
                        var state = entry.State;
                        if (state.Incomplete || entry.Position < entry.Length) incomplete = true;
                        bool fork = !String.IsNullOrEmpty(entry.Parent);
                        HashSet<string> ancestorTurns = null;
                        if (fork)
                            turnsBySession.TryGetValue(entry.Parent, out ancestorTurns);
                        var ownTurns = new HashSet<string>(StringComparer.Ordinal);
                        int step = 0;
                        foreach (var call in state.Calls)
                        {
                            ++step;
                            var response = call.ResponseId;
                            var turn = call.Turn;
                            if (!String.IsNullOrEmpty(turn)) ownTurns.Add(turn);
                            if (fork && (call.Time.ToUniversalTime() < entry.Created ||
                                (String.IsNullOrEmpty(response) && !String.IsNullOrEmpty(turn) && ancestorTurns != null && ancestorTurns.Contains(turn))))
                                continue;
                            if (!String.IsNullOrEmpty(response) && !responses.Add(response)) continue;
                            if (String.IsNullOrEmpty(turn))
                                turn = String.IsNullOrEmpty(response) ? "#" + step.ToString(CultureInfo.InvariantCulture) : response;
                            call.Turn = entry.Id + "/" + turn;
                            call.CustomProvider = false;
                            records.Add(call);
                        }
                        var lineageTurns = ancestorTurns != null
                            ? new HashSet<string>(ancestorTurns, StringComparer.Ordinal)
                            : new HashSet<string>(StringComparer.Ordinal);
                        lineageTurns.UnionWith(ownTurns);
                        turnsBySession[entry.Id] = lineageTurns;
                        if (entry.Last.ToLocalTime() > result.Updated) result.Updated = entry.Last.ToLocalTime();
                    }
                    catch (IOException) { incomplete = true; }
                    catch (UnauthorizedAccessException) { incomplete = true; }
                    finally { entry.State = null; entry.Position = 0; }
                }
            }
            catch (IOException) { incomplete = true; }
            catch (UnauthorizedAccessException) { incomplete = true; }
            result.Sessions = userSessions.OrderByDescending(x => x.Updated).ToArray();
            result.Calls = records.OrderBy(c => c.Time.ToUniversalTime()).ToArray();
            if (incomplete) result.Error = "部分会话数据暂不可读，以下仅统计已读取记录";
            else if (result.Sessions.Length == 0) result.Error = "未找到可用的本地会话";
            return result;
        }

        public Snapshot Read(string preferredId) { return Read(preferredId, IntPtr.Zero); }

        string ResolveWindow(IntPtr hostWindow)
        {
            return WindowResolver != null ? WindowResolver(hostWindow) : WindowSession.Resolve(hostWindow, home, names);
        }

        public Snapshot Read(string preferredId, IntPtr hostWindow)
        {
            lock (gate)
            {
                var view = ReadCore(preferredId, hostWindow);
                if (!view.WindowMatched || view.Id == ResolveWindow(hostWindow)) return view;
                view = ReadCore(preferredId, hostWindow);
                if (!view.WindowMatched || view.Id == ResolveWindow(hostWindow)) return view;
                return new Snapshot { Sessions = view.Sessions, Error = "正在切换会话…" };
            }
        }

        Snapshot ReadCore(string preferredId, IntPtr hostWindow)
        {
            var result = new Snapshot();
            try
            {
                if (!Directory.Exists(root) && !Directory.Exists(Path.Combine(home, "archived_sessions")))
                { result.Error = "未找到本地会话文件夹"; return result; }
                RefreshNames();
                bool byWindow = String.IsNullOrEmpty(preferredId) && hostWindow != IntPtr.Zero;
                string target = preferredId;
                if (byWindow)
                    target = ResolveWindow(hostWindow);

                if (DateTime.UtcNow >= scanAt || !String.IsNullOrEmpty(target) && !index.ContainsKey(target))
                    Discover();
                else
                    foreach (var e in index.Values.Where(x => !x.Child).ToArray())
                    {
                        try
                        {
                            var file = new FileInfo(e.Path);
                            if (file.Exists) Refresh(e, file);
                            else { index.Remove(e.Id); scanAt = DateTime.MinValue; }
                        }
                        catch (IOException) { scanAt = DateTime.MinValue; }
                        catch (UnauthorizedAccessException) { scanAt = DateTime.MinValue; }
                    }

                var sorted = index.Values.Where(e => !e.Child).OrderByDescending(e => e.Last).ThenBy(e => e.Id).ToArray();
                var selected = !String.IsNullOrEmpty(target) ? sorted.FirstOrDefault(e => e.Id == target)
                    : byWindow ? null : sorted.FirstOrDefault(e => !e.Archived) ?? sorted.FirstOrDefault();
                if (selected == null)
                {
                    result.Sessions = sorted.Select(ToSession).ToArray();
                    result.Error = byWindow ? "未匹配当前窗口，请手动选择会话" : "未找到可用的本地会话";
                    return result;
                }
                ReadNew(selected);
                if (!byWindow && String.IsNullOrEmpty(preferredId) && selected.State.Calls.Count == 0 &&
                    !selected.State.Active && (DateTime.UtcNow - selected.Last).TotalMinutes > 3)
                {
                    foreach (var candidate in sorted.Where(x => x != selected && !x.Archived).Take(7))
                    {
                        ReadNew(candidate);
                        if (candidate.State.Calls.Count > 0 || candidate.State.Active) { selected = candidate; break; }
                    }
                }
                if (selected.State == null) ReadNew(selected);
                var state = selected.State;
                selected.Running = state.Active;
                result.Id = selected.Id;
                result.Title = Title(selected);
                if (String.IsNullOrWhiteSpace(result.Title)) result.Title = selected.Label;
                result.Provider = state.Provider;
                result.CustomProvider = IsCustomProvider(result.Provider, home);
                result.WindowMatched = byWindow;
                result.Updated = (state.Updated > selected.Last ? state.Updated : selected.Last).ToLocalTime();
                result.Active = selected.Active;
                result.ActiveTurn = state.Turn;
                if (result.Active && state.StartedTurn != "" && state.StartedTurn == state.Turn && !state.Incomplete)
                {
                    result.ActiveModel = state.ActiveModel;
                    result.ActiveStartMs = new DateTimeOffset(state.ActiveStart).ToUnixTimeMilliseconds();
                }
                result.Calls = state.Calls.ToArray();
                result.ContextLimit = state.Limit;
                if (state.Incomplete) result.Error = "日志有未能解析的用量记录，合计可能不完整";
                result.Sessions = sorted.Select(ToSession).ToArray();
            }
            catch (IOException) { scanAt = DateTime.MinValue; result.Error = "会话文件暂时不可读"; }
            catch (UnauthorizedAccessException) { result.Error = "无权读取本地会话"; }
            return result;
        }
    }
}
