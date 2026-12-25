using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Pulse
{
    public sealed class PulseUpdateFileInfo
    {
        public string Name = "";
        public string Url = "";
        public string Sha256 = "";
    }

    public sealed class PulseReleaseManifest
    {
        public string Version = "";
        public string PublishedAt = "";
        public string Notes = "";
        public Dictionary<string, PulseUpdateFileInfo> Files = new Dictionary<string, PulseUpdateFileInfo>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class PulseUpdater
    {
        public const string CurrentVersion = "1.3.7";
        public static string GitHubRepo = "a64307410/gpt-pulse";

        public static bool NetworkEnabled = true;
        public static string OverrideDataDir = null;

        readonly object gate = new object();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 2097152 };
        readonly string dataDir;
        readonly string settingsPath;
        readonly string installDir;
        readonly DispatcherTimer periodicTimer;

        string configuredRepo = "";
        string configuredManifestUrl = "";
        string mode = "off"; // "auto" | "manual" | "off"
        string state = "idle"; // "idle" | "checking" | "available" | "updating" | "up_to_date" | "error"
        string latestVersion = CurrentVersion;
        string releaseNotes = "";
        string statusMessage = "";
        string errorMessage = "";
        string dismissedError = "";
        DateTime lastCheckedLocal = DateTime.MinValue;
        PulseReleaseManifest latestManifest;

        static PulseUpdater()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }
            catch { }
        }

        public event Action Changed;

        public PulseUpdater(bool enableTimers, string customDataDir = null)
        {
            if (!String.IsNullOrEmpty(customDataDir))
                dataDir = customDataDir;
            else if (!String.IsNullOrEmpty(OverrideDataDir))
                dataDir = OverrideDataDir;
            else
                dataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ChatGPTPulse");
            settingsPath = Path.Combine(dataDir, "settings.json");
            installDir = AppDomain.CurrentDomain.BaseDirectory;
            LoadSettings();
            CleanupOldBinaries();

            if (enableTimers)
            {
                periodicTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
                periodicTimer.Tick += delegate
                {
                    if (Mode != "off" && HasConfiguredSource) CheckForUpdatesAsync(false);
                };
            }
        }

        static readonly Regex StrictSemVerRegex = new Regex(@"^\d+\.\d+\.\d+(?:\.\d+)?$", RegexOptions.CultureInvariant);
        static readonly Regex StrictRepoSegmentRegex = new Regex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);
        static readonly Regex Sha256HexRegex = new Regex(@"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);
        static readonly HashSet<string> AllowedUpdateFileNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "ChatGPTPulse.exe",
            "PulseWatch.exe"
        };

        public static bool IsValidSemVer(string version)
        {
            return !String.IsNullOrWhiteSpace(version) && StrictSemVerRegex.IsMatch(version.Trim());
        }

        public static bool IsValidSha256Hex(string sha)
        {
            return !String.IsNullOrEmpty(sha) && Sha256HexRegex.IsMatch(sha);
        }

        public static bool IsAllowedUpdateFileName(string name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0 || name.Contains(".."))
                return false;
            if (Path.GetFileName(name) != name) return false;
            return AllowedUpdateFileNames.Contains(name);
        }

        public static bool IsSafeHttpsUrl(string raw, out Uri uri)
        {
            uri = null;
            if (String.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (s.IndexOf('<') >= 0 || s.IndexOf('>') >= 0) return false;
            if (!Uri.TryCreate(s, UriKind.Absolute, out uri)) return false;
            if (uri.Scheme != "https" || !String.IsNullOrEmpty(uri.UserInfo) || String.IsNullOrWhiteSpace(uri.Host))
                return false;
            return true;
        }

        public static string SanitizeRepoSlug(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim().Trim('/');
            if (s.IndexOf('<') >= 0 || s.IndexOf('>') >= 0 || s.Contains("..")) return "";
            if (s.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                s = s.Substring("https://github.com/".Length).Trim('/');
            if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            if (s.Contains("..")) return "";
            int slash = s.IndexOf('/');
            if (slash <= 0 || slash >= s.Length - 1 || s.IndexOf('/', slash + 1) >= 0)
                return "";
            string owner = s.Substring(0, slash);
            string repo = s.Substring(slash + 1);
            if (owner == "." || owner == ".." || repo == "." || repo == "..")
                return "";
            if (!StrictRepoSegmentRegex.IsMatch(owner) || !StrictRepoSegmentRegex.IsMatch(repo))
                return "";
            return owner + "/" + repo;
        }

        public static string SanitizeManifestUrl(string raw)
        {
            Uri uri;
            return IsSafeHttpsUrl(raw, out uri) ? raw.Trim() : "";
        }

        string EffectiveGitHubRepoLocked()
        {
            string envRepo = SanitizeRepoSlug(Environment.GetEnvironmentVariable("GPTPULSE_GITHUB_REPO"));
            if (!String.IsNullOrEmpty(envRepo)) return envRepo;
            if (!String.IsNullOrEmpty(configuredRepo)) return configuredRepo;
            return SanitizeRepoSlug(GitHubRepo);
        }

        string EffectiveManifestUrlLocked()
        {
            string envUrl = SanitizeManifestUrl(Environment.GetEnvironmentVariable("GPTPULSE_MANIFEST_URL"));
            if (!String.IsNullOrEmpty(envUrl)) return envUrl;
            if (!String.IsNullOrEmpty(configuredManifestUrl)) return configuredManifestUrl;
            string repo = EffectiveGitHubRepoLocked();
            if (String.IsNullOrEmpty(repo)) return "";
            return "https://github.com/" + repo + "/releases/latest/download/release-manifest.json";
        }

        string FallbackManifestUrlLocked()
        {
            string repo = EffectiveGitHubRepoLocked();
            if (String.IsNullOrEmpty(repo)) return "";
            return "https://raw.githubusercontent.com/" + repo + "/main/release-manifest.json";
        }

        public static string ReleaseAssetBaseUrl(string repoSlug = null)
        {
            string repo = SanitizeRepoSlug(repoSlug);
            if (String.IsNullOrEmpty(repo))
                repo = SanitizeRepoSlug(Environment.GetEnvironmentVariable("GPTPULSE_GITHUB_REPO"));
            if (String.IsNullOrEmpty(repo))
                repo = SanitizeRepoSlug(GitHubRepo);
            if (String.IsNullOrEmpty(repo)) return "";
            return "https://github.com/" + repo + "/releases/latest/download/";
        }

        public bool HasConfiguredSource
        {
            get
            {
                lock (gate)
                    return !String.IsNullOrEmpty(EffectiveManifestUrlLocked());
            }
        }

        public string EffectiveGitHubRepo
        {
            get { lock (gate) return EffectiveGitHubRepoLocked(); }
        }

        public string Mode
        {
            get { lock (gate) return mode; }
        }

        public string State
        {
            get { lock (gate) return state; }
        }

        public string LatestVersion
        {
            get { lock (gate) return latestVersion; }
        }

        public string ReleaseNotes
        {
            get { lock (gate) return releaseNotes; }
        }

        public string StatusMessage
        {
            get { lock (gate) return statusMessage; }
        }

        public string ErrorMessage
        {
            get
            {
                lock (gate)
                {
                    if (String.IsNullOrEmpty(errorMessage) || errorMessage == dismissedError)
                        return "";
                    return errorMessage;
                }
            }
        }

        public DateTime LastCheckedLocal
        {
            get { lock (gate) return lastCheckedLocal; }
        }

        public bool HasUpdate
        {
            get
            {
                lock (gate)
                    return CompareSemVer(latestVersion, CurrentVersion) > 0;
            }
        }

        public bool IsBusy
        {
            get
            {
                lock (gate)
                    return state == "checking" || state == "updating";
            }
        }

        public bool IsDevWorktree
        {
            get { return IsInsideGitWorktree(installDir); }
        }

        public static bool IsInsideGitWorktree(string dir)
        {
            try
            {
                if (String.IsNullOrEmpty(dir)) return false;
                DirectoryInfo cur = new DirectoryInfo(dir);
                for (int depth = 0; depth < 5 && cur != null; depth++)
                {
                    if (Directory.Exists(Path.Combine(cur.FullName, ".git")) ||
                        File.Exists(Path.Combine(cur.FullName, ".git")))
                        return true;
                    cur = cur.Parent;
                }
            }
            catch { }
            return false;
        }

        public void StartBackgroundSchedule()
        {
            if (periodicTimer != null && !periodicTimer.IsEnabled)
                periodicTimer.Start();
            if (Mode != "off" && NetworkEnabled && HasConfiguredSource)
            {
                Task.Run(async delegate
                {
                    await Task.Delay(2600);
                    CheckForUpdatesAsync(false);
                });
            }
        }

        public void StopBackgroundSchedule()
        {
            if (periodicTimer != null) periodicTimer.Stop();
        }

        public void SetMode(string nextMode)
        {
            string normalized = NormalizeMode(nextMode);
            bool triggerCheck = false;
            lock (gate)
            {
                if (mode == normalized) return;
                mode = normalized;
                SaveSettingsLocked();
                if (mode != "off" && lastCheckedLocal == DateTime.MinValue && !String.IsNullOrEmpty(EffectiveManifestUrlLocked()))
                    triggerCheck = true;
            }
            NotifyChanged();
            if (triggerCheck && NetworkEnabled)
                CheckForUpdatesAsync(false);
        }

        public void DismissAlert()
        {
            lock (gate)
            {
                dismissedError = errorMessage;
                statusMessage = "";
            }
            NotifyChanged();
        }

        public static string NormalizeMode(string raw)
        {
            if (String.Equals(raw, "manual", StringComparison.OrdinalIgnoreCase)) return "manual";
            if (String.Equals(raw, "off", StringComparison.OrdinalIgnoreCase)) return "off";
            return "auto";
        }

        public static string ModeDisplayLabel(string m)
        {
            if (m == "manual") return "仅提示新版本，手动更新";
            if (m == "off") return "关闭更新";
            return "自动更新";
        }

        void LoadSettings()
        {
            bool explicitMode = false;
            try
            {
                if (File.Exists(settingsPath))
                {
                    string raw = File.ReadAllText(settingsPath, Encoding.UTF8);
                    var map = json.DeserializeObject(raw) as Map;
                    if (map != null)
                    {
                        object rv;
                        if (map.TryGetValue("github_repo", out rv) && rv is string)
                            configuredRepo = SanitizeRepoSlug((string)rv);
                        object uv;
                        if (map.TryGetValue("manifest_url", out uv) && uv is string)
                            configuredManifestUrl = SanitizeManifestUrl((string)uv);
                        object mv;
                        if (map.TryGetValue("auto_update_mode", out mv) && mv is string)
                        {
                            mode = NormalizeMode((string)mv);
                            explicitMode = true;
                        }
                    }
                }
            }
            catch { }

            if (!explicitMode)
            {
                mode = String.IsNullOrEmpty(EffectiveManifestUrlLocked()) ? "off" : "auto";
            }
        }

        void SaveSettingsLocked()
        {
            try
            {
                Directory.CreateDirectory(dataDir);
                var map = new Dictionary<string, object>();
                if (File.Exists(settingsPath))
                {
                    try
                    {
                        var existing = json.DeserializeObject(File.ReadAllText(settingsPath, Encoding.UTF8)) as Map;
                        if (existing != null)
                            foreach (var kv in existing) map[kv.Key] = kv.Value;
                    }
                    catch { }
                }
                map["auto_update_mode"] = mode;
                map["updated_at"] = DateTime.Now.ToString("o");
                File.WriteAllText(settingsPath, json.Serialize(map), Encoding.UTF8);
            }
            catch { }
        }

        void CleanupOldBinaries()
        {
            try
            {
                foreach (string name in new[] { "ChatGPTPulse.exe.old", "PulseWatch.exe.old" })
                {
                    string oldPath = Path.Combine(installDir, name);
                    if (File.Exists(oldPath))
                    {
                        try { File.Delete(oldPath); }
                        catch { }
                    }
                }
            }
            catch { }
        }

        public static int CompareSemVer(string a, string b)
        {
            int[] pa = ParseVersionParts(a);
            int[] pb = ParseVersionParts(b);
            for (int i = 0; i < 4; i++)
            {
                if (pa[i] != pb[i])
                    return pa[i] > pb[i] ? 1 : -1;
            }
            return 0;
        }

        static int[] ParseVersionParts(string v)
        {
            var res = new int[4];
            if (String.IsNullOrWhiteSpace(v)) return res;
            string clean = v.Trim();
            if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(1);
            int dash = clean.IndexOf('-');
            if (dash >= 0) clean = clean.Substring(0, dash);
            string[] parts = clean.Split('.');
            for (int i = 0; i < Math.Min(4, parts.Length); i++)
            {
                int val;
                if (int.TryParse(parts[i].Trim(), out val) && val >= 0)
                    res[i] = val;
            }
            return res;
        }

        public static PulseReleaseManifest ParseManifestJson(string rawJson, string repoOverride = null)
        {
            if (String.IsNullOrWhiteSpace(rawJson)) return null;
            var serializer = new JavaScriptSerializer { MaxJsonLength = 2097152 };
            var root = serializer.DeserializeObject(rawJson) as Map;
            if (root == null) return null;
            object verObj;
            string ver = root.TryGetValue("version", out verObj) ? (verObj as string ?? "").Trim() : "";
            if (!IsValidSemVer(ver)) return null;

            var manifest = new PulseReleaseManifest
            {
                Version = ver,
                PublishedAt = root.ContainsKey("published_at") ? (root["published_at"] as string ?? "") : "",
                Notes = root.ContainsKey("notes") ? (root["notes"] as string ?? "") : ""
            };

            string assetBase = ReleaseAssetBaseUrl(repoOverride);
            object filesObj;
            if (root.TryGetValue("files", out filesObj) && filesObj is Map)
            {
                var filesMap = (Map)filesObj;
                foreach (var kv in filesMap)
                {
                    var fm = kv.Value as Map;
                    if (fm == null) continue;
                    string url = fm.ContainsKey("url") ? (fm["url"] as string ?? "").Trim() : "";
                    if (url.IndexOf('<') >= 0 || url.IndexOf('>') >= 0)
                        url = "";
                    string sha = fm.ContainsKey("sha256") ? (fm["sha256"] as string ?? "").Trim().ToLowerInvariant() : "";
                    if (String.IsNullOrEmpty(url) && !String.IsNullOrEmpty(assetBase))
                        url = assetBase + kv.Key;
                    manifest.Files[kv.Key] = new PulseUpdateFileInfo
                    {
                        Name = kv.Key,
                        Url = url,
                        Sha256 = sha
                    };
                }
            }
            if (!manifest.Files.ContainsKey("ChatGPTPulse.exe"))
            {
                manifest.Files["ChatGPTPulse.exe"] = new PulseUpdateFileInfo
                {
                    Name = "ChatGPTPulse.exe",
                    Url = String.IsNullOrEmpty(assetBase) ? "" : (assetBase + "ChatGPTPulse.exe"),
                    Sha256 = ""
                };
            }
            return manifest;
        }

        public void InjectManifestForTest(PulseReleaseManifest manifest)
        {
            lock (gate)
            {
                latestManifest = manifest;
                latestVersion = manifest != null && !String.IsNullOrEmpty(manifest.Version) ? manifest.Version : CurrentVersion;
                releaseNotes = manifest != null ? manifest.Notes : "";
                lastCheckedLocal = DateTime.Now;
                state = CompareSemVer(latestVersion, CurrentVersion) > 0 ? "available" : "up_to_date";
                errorMessage = "";
                dismissedError = "";
            }
            NotifyChanged();
        }

        public void CheckForUpdatesAsync(bool manualTrigger)
        {
            if (!NetworkEnabled)
            {
                if (manualTrigger)
                {
                    lock (gate)
                    {
                        statusMessage = "离线测试模式，当前已是 v" + CurrentVersion;
                        lastCheckedLocal = DateTime.Now;
                    }
                    NotifyChanged();
                }
                return;
            }
            string primaryUrl;
            string fallbackUrl;
            string repoSlug;
            lock (gate)
            {
                primaryUrl = EffectiveManifestUrlLocked();
                fallbackUrl = FallbackManifestUrlLocked();
                repoSlug = EffectiveGitHubRepoLocked();
                if (String.IsNullOrEmpty(primaryUrl))
                {
                    if (manualTrigger)
                    {
                        errorMessage = "";
                        dismissedError = "";
                        statusMessage = "尚未配置 GitHub 仓库更新源（可在 settings.json 设置 github_repo 或 manifest_url）";
                    }
                    return;
                }
                if (state == "checking" || state == "updating") return;
                state = "checking";
                if (manualTrigger)
                {
                    errorMessage = "";
                    dismissedError = "";
                    statusMessage = "正在检查 GitHub 最新发行版…";
                }
            }
            NotifyChanged();

            Task.Run(delegate
            {
                try
                {
                    PulseReleaseManifest manifest = FetchRemoteManifest(primaryUrl, fallbackUrl, repoSlug);
                    if (manifest == null || !IsValidSemVer(manifest.Version))
                        throw new Exception("未能解析 GitHub 远端版本清单 (release-manifest.json)");

                    bool shouldAutoInstall = false;
                    lock (gate)
                    {
                        latestManifest = manifest;
                        latestVersion = manifest.Version;
                        releaseNotes = manifest.Notes;
                        lastCheckedLocal = DateTime.Now;
                        errorMessage = "";
                        dismissedError = "";

                        if (CompareSemVer(manifest.Version, CurrentVersion) > 0)
                        {
                            state = "available";
                            if (mode == "auto" && !IsInsideGitWorktree(installDir))
                            {
                                shouldAutoInstall = true;
                            }
                            else if (mode == "auto" && IsInsideGitWorktree(installDir))
                            {
                                statusMessage = "检测到新版本 v" + manifest.Version + "（开发仓库目录已跳过静默覆盖，可手动点击升级）";
                            }
                            else
                            {
                                statusMessage = "发现新版本 v" + manifest.Version + (String.IsNullOrEmpty(manifest.Notes) ? "" : "：" + manifest.Notes);
                            }
                        }
                        else
                        {
                            state = "up_to_date";
                            if (manualTrigger)
                                statusMessage = "当前已是最新版本 v" + CurrentVersion;
                        }
                    }
                    NotifyChanged();

                    if (shouldAutoInstall)
                        PerformUpgradeAsync(false);
                }
                catch (Exception ex)
                {
                    lock (gate)
                    {
                        state = "error";
                        if (manualTrigger)
                        {
                            errorMessage = "检查 GitHub 更新失败：" + ex.Message;
                            dismissedError = "";
                        }
                        statusMessage = "";
                    }
                    NotifyChanged();
                }
            });
        }

        static PulseReleaseManifest FetchRemoteManifest(string primaryUrl, string fallbackUrl, string repoSlug)
        {
            if (!String.IsNullOrEmpty(primaryUrl))
            {
                string sep = primaryUrl.IndexOf('?') >= 0 ? "&" : "?";
                string body = HttpGetText(primaryUrl + sep + "t=" + DateTime.UtcNow.Ticks, 6000);
                if (!String.IsNullOrWhiteSpace(body))
                {
                    var parsed = ParseManifestJson(body, repoSlug);
                    if (parsed != null) return parsed;
                }
            }
            if (!String.IsNullOrEmpty(fallbackUrl) && !String.Equals(fallbackUrl, primaryUrl, StringComparison.OrdinalIgnoreCase))
            {
                string body = HttpGetText(fallbackUrl + "?t=" + DateTime.UtcNow.Ticks, 6000);
                if (!String.IsNullOrWhiteSpace(body))
                    return ParseManifestJson(body, repoSlug);
            }
            return null;
        }

        static string HttpGetText(string url, int timeoutMs)
        {
            try
            {
                Uri reqUri;
                if (!IsSafeHttpsUrl(url, out reqUri)) return null;
                var req = (HttpWebRequest)WebRequest.Create(reqUri);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "ChatGPTPulse-Updater/" + CurrentVersion;
                req.CachePolicy = new System.Net.Cache.HttpRequestCachePolicy(System.Net.Cache.HttpRequestCacheLevel.NoCacheNoStore);
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    if (resp.ResponseUri == null || resp.ResponseUri.Scheme != "https" || !String.IsNullOrEmpty(resp.ResponseUri.UserInfo))
                        return null;
                    if ((int)resp.StatusCode < 200 || (int)resp.StatusCode >= 300) return null;
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        return sr.ReadToEnd();
                }
            }
            catch
            {
                return null;
            }
        }

        static byte[] HttpGetBytes(string url, int timeoutMs)
        {
            Uri reqUri;
            if (!IsSafeHttpsUrl(url, out reqUri))
                throw new Exception("仅允许无内嵌凭据的 HTTPS 下载地址");
            var req = (HttpWebRequest)WebRequest.Create(reqUri);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "ChatGPTPulse-Updater/" + CurrentVersion;
            req.CachePolicy = new System.Net.Cache.HttpRequestCachePolicy(System.Net.Cache.HttpRequestCacheLevel.NoCacheNoStore);
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                if (resp.ResponseUri == null || resp.ResponseUri.Scheme != "https" || !String.IsNullOrEmpty(resp.ResponseUri.UserInfo))
                    throw new Exception("重定向目标非安全 HTTPS 地址");
                if ((int)resp.StatusCode < 200 || (int)resp.StatusCode >= 300)
                    throw new Exception("下载返回 HTTP " + (int)resp.StatusCode);
                using (var ms = new MemoryStream())
                {
                    var stream = resp.GetResponseStream();
                    byte[] buffer = new byte[16384];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        ms.Write(buffer, 0, read);
                    return ms.ToArray();
                }
            }
        }

        public static string ComputeSha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static void ValidateManifestForUpgrade(PulseReleaseManifest manifest)
        {
            if (manifest == null || !IsValidSemVer(manifest.Version))
                throw new Exception("远端清单版本号格式非法");
            if (manifest.Files == null || manifest.Files.Count == 0)
                throw new Exception("升级清单缺少文件条目");

            bool hasMainExe = false;
            foreach (var kv in manifest.Files)
            {
                var info = kv.Value;
                string keyName = kv.Key ?? "";
                string fileName = info != null ? (info.Name ?? "") : "";
                if (info == null || fileName.Length == 0 || keyName != fileName ||
                    Path.GetFileName(fileName) != fileName || !IsAllowedUpdateFileName(fileName))
                {
                    throw new Exception("升级清单包含未授权或非法路径文件名");
                }
                Uri fileUri;
                if (!IsSafeHttpsUrl(info.Url, out fileUri))
                    throw new Exception(fileName + " 未配置安全有效的 HTTPS 下载地址");
                if (!IsValidSha256Hex(info.Sha256))
                    throw new Exception(fileName + " 缺少有效的 64 位 SHA-256 校验值");
                if (fileName == "ChatGPTPulse.exe")
                    hasMainExe = true;
            }

            if (!hasMainExe)
                throw new Exception("升级包缺少主程序 ChatGPTPulse.exe");
        }

        public void PerformUpgradeAsync(bool allowDevWorktree, Action onFailureNavigate = null)
        {
            PulseReleaseManifest manifest;
            lock (gate)
            {
                if (state == "updating") return;
                manifest = latestManifest;
                if (manifest == null) return;
                if (IsValidSemVer(manifest.Version) && CompareSemVer(manifest.Version, CurrentVersion) <= 0)
                    return;
                if (!allowDevWorktree && IsInsideGitWorktree(installDir))
                    return;
                try
                {
                    ValidateManifestForUpgrade(manifest);
                    if (!NetworkEnabled)
                        throw new Exception("离线测试模式已拦截远端下载");
                }
                catch (Exception ex)
                {
                    state = "error";
                    errorMessage = "自动升级失败：" + ex.Message + "（原版本已安全保留）";
                    dismissedError = "";
                    statusMessage = "";
                    Monitor.Exit(gate);
                    try
                    {
                        NotifyChanged();
                        if (onFailureNavigate != null) onFailureNavigate();
                    }
                    finally
                    {
                        Monitor.Enter(gate);
                    }
                    return;
                }
                state = "updating";
                errorMessage = "";
                dismissedError = "";
                statusMessage = "正在从 GitHub 下载并校验 v" + manifest.Version.Trim() + " 升级包…";
            }
            NotifyChanged();

            Task.Run(delegate
            {
                string cleanVersion = manifest.Version.Trim();
                if (!IsValidSemVer(cleanVersion))
                    return;
                string stageDir = Path.Combine(dataDir, "stage-" + cleanVersion);
                string backupDir = Path.Combine(dataDir, "backup-v" + CurrentVersion);
                try
                {
                    ValidateManifestForUpgrade(manifest);
                    if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
                    Directory.CreateDirectory(stageDir);

                    var stagedFiles = new List<string>();
                    foreach (var kv in manifest.Files)
                    {
                        var info = kv.Value;
                        if (info == null)
                            throw new Exception("升级清单条目无效");
                        if (Path.GetFileName(info.Name) != info.Name || !IsAllowedUpdateFileName(info.Name))
                            throw new Exception("升级清单包含未授权或非法路径文件名");
                        Uri fileUri;
                        if (!IsSafeHttpsUrl(info.Url, out fileUri))
                            throw new Exception(info.Name + " 未配置安全有效的 HTTPS 下载地址");
                        if (!IsValidSha256Hex(info.Sha256))
                            throw new Exception(info.Name + " 缺少有效的 64 位 SHA-256 校验值");

                        string sep = info.Url.IndexOf('?') >= 0 ? "&" : "?";
                        byte[] data = HttpGetBytes(info.Url + sep + "t=" + DateTime.UtcNow.Ticks, 20000);
                        if (data == null || data.Length < 4096 || data[0] != (byte)'M' || data[1] != (byte)'Z')
                            throw new Exception(info.Name + " 文件格式校验失败（非有效 Windows PE 可执行文件）");

                        string actualSha = ComputeSha256Hex(data);
                        if (!String.Equals(actualSha, info.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new Exception(info.Name + " SHA-256 签名不匹配");

                        string stagedPath = Path.Combine(stageDir, info.Name);
                        File.WriteAllBytes(stagedPath, data);
                        stagedFiles.Add(info.Name);
                    }

                    if (!stagedFiles.Contains("ChatGPTPulse.exe"))
                        throw new Exception("升级包缺少主程序 ChatGPTPulse.exe");

                    Directory.CreateDirectory(backupDir);
                    foreach (string name in stagedFiles)
                    {
                        string targetPath = Path.Combine(installDir, name);
                        if (File.Exists(targetPath))
                            File.Copy(targetPath, Path.Combine(backupDir, name), true);
                    }

                    foreach (string name in stagedFiles)
                    {
                        string targetPath = Path.Combine(installDir, name);
                        string oldPath = targetPath + ".old";
                        string stagedPath = Path.Combine(stageDir, name);
                        if (File.Exists(oldPath))
                        {
                            try { File.Delete(oldPath); }
                            catch { }
                        }
                        if (File.Exists(targetPath))
                            File.Move(targetPath, oldPath);
                        File.Copy(stagedPath, targetPath, true);
                    }

                    lock (gate)
                    {
                        statusMessage = "已升级至 v" + manifest.Version + "，正在无缝重启…";
                    }
                    NotifyChanged();

                    RelaunchUpdatedProcess();
                }
                catch (Exception ex)
                {
                    lock (gate)
                    {
                        state = "error";
                        errorMessage = "自动升级失败：" + ex.Message + "（原版本已安全保留）";
                        dismissedError = "";
                        statusMessage = "";
                    }
                    NotifyChanged();
                    if (onFailureNavigate != null)
                        onFailureNavigate();
                }
            });
        }

        void RelaunchUpdatedProcess()
        {
            try
            {
                string exePath = Path.Combine(installDir, "ChatGPTPulse.exe");
                string watchPath = Path.Combine(installDir, "PulseWatch.exe");
                bool restartWatcher = false;
                try
                {
                    if (File.Exists(Host.Link) && File.Exists(watchPath))
                    {
                        restartWatcher = true;
                        EventWaitHandle watchStop;
                        if (EventWaitHandle.TryOpenExisting(Host.WatchEvent, out watchStop))
                        {
                            using (watchStop) watchStop.Set();
                        }
                    }
                }
                catch { }

                var argsList = new List<string>();
                foreach (string arg in Environment.GetCommandLineArgs())
                {
                    if (arg == "--follow" || arg == "--mini")
                        argsList.Add(arg);
                }
                string joinedArgs = String.Join(" ", argsList.ToArray());

                int selfPid = Process.GetCurrentProcess().Id;
                string psCmd = "Wait-Process -Id " + selfPid + " -Timeout 8 -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 250; ";
                if (restartWatcher)
                {
                    psCmd += "Start-Process -FilePath '" + watchPath.Replace("'", "''") + "'; ";
                }
                psCmd += "Start-Process -FilePath '" +
                    exePath.Replace("'", "''") + "'" +
                    (String.IsNullOrEmpty(joinedArgs) ? "" : (" -ArgumentList '" + joinedArgs + "'"));
                Process.Start(new ProcessStartInfo("powershell.exe",
                    "-NoProfile -WindowStyle Hidden -Command \"" + psCmd + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = installDir
                });
            }
            catch { }

            try
            {
                if (System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        System.Windows.Application.Current.Shutdown(0);
                    }));
                }
            }
            catch { }
        }

        void NotifyChanged()
        {
            var handler = Changed;
            if (handler != null) handler();
        }
    }
}
