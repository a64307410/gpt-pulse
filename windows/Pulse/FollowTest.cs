using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pulse
{
    // Model the window events here so the live client is never moved or minimized by a test.
    static class Host
    {
        internal struct Box { public int X, Y, Right, Bottom; }
        internal static int Self = 5;
        internal const string Link = "mock", StoredLink = "mock2", WatchEvent = "unused", PanelEvent = "unused";
        internal static IntPtr chat = new IntPtr(27), fg = chat;
        internal static bool minimized, visible = true;
        internal static Box box = new Box { X = 20, Y = 10, Right = 1270, Bottom = 720 };
        internal static bool IsIconic(IntPtr h) { return minimized; }
        internal static bool IsWindowVisible(IntPtr h) { return visible; }
        internal static int Pid(IntPtr h) { return h == chat ? 7 : (h == new IntPtr(5) ? 5 : 8); }
        internal static bool Matches(IntPtr h) { return h == chat && visible; }
        internal static IntPtr GetForegroundWindow() { return fg; }
        internal static bool Bounds(IntPtr h, out Box b) { b = box; return true; }
        internal static IntPtr Find() { return visible ? chat : IntPtr.Zero; }
    }

    internal partial class PanelApp
    {
        void Expect(bool ok, string note)
        {
            if (!ok) throw new Exception(note);
            Console.WriteLine("pass " + note);
        }

        public void Scenario()
        {
            Application.Current.MainWindow = w;
            Expect(updater.Mode == "off" && !updater.HasConfiguredSource, "fresh updater defaults to off with zero unsolicited network");

            // Verify stamped GitHubRepo behavior works cleanly alongside unconfigured default
            PulseUpdater.GitHubRepo = "example-org/gpt-pulse";
            try
            {
                var stampedUpdater = new PulseUpdater(false, Path.Combine(PulseUpdater.OverrideDataDir, "stamped_cfg"));
                Expect(stampedUpdater.Mode == "auto" && stampedUpdater.HasConfiguredSource &&
                       stampedUpdater.EffectiveGitHubRepo == "example-org/gpt-pulse",
                       "stamped GitHubRepo activates configured source without breaking isolated unit tests");
            }
            finally
            {
                PulseUpdater.GitHubRepo = "";
            }

            // Security hardening guards: repo slug traversal, SemVer validation, filename allowlist, mandatory 64-hex SHA-256, HTTPS & UserInfo
            Expect(PulseUpdater.SanitizeRepoSlug("../evil") == "" &&
                   PulseUpdater.SanitizeRepoSlug("./.") == "" &&
                   PulseUpdater.SanitizeRepoSlug("org/..") == "" &&
                   PulseUpdater.SanitizeRepoSlug("example-org/gpt-pulse") == "example-org/gpt-pulse",
                   "repo slug sanitizer blocks path traversal segments");
            Expect(PulseUpdater.SanitizeManifestUrl("http://github.com/example-org/gpt-pulse/release-manifest.json") == "" &&
                   PulseUpdater.SanitizeManifestUrl("https://user:pass@github.com/example-org/gpt-pulse/release-manifest.json") == "",
                   "manifest URL sanitizer rejects non-HTTPS and embedded UserInfo");
            Expect(PulseUpdater.ParseManifestJson("{\"version\":\"../9.9.1\",\"files\":{}}", "example-org/gpt-pulse") == null &&
                   PulseUpdater.ParseManifestJson("{\"version\":\"9.9.1-beta\",\"files\":{}}", "example-org/gpt-pulse") == null,
                   "ParseManifestJson enforces strict numeric SemVer");

            string validSha = new string('a', 64);
            var injected = PulseUpdater.ParseManifestJson("{\"version\":\"9.9.1\",\"notes\":\"GitHub release test\",\"files\":{\"ChatGPTPulse.exe\":{\"sha256\":\"abcd\"}}}", "example-org/gpt-pulse");
            Expect(injected != null && injected.Files["ChatGPTPulse.exe"].Url == "https://github.com/example-org/gpt-pulse/releases/latest/download/ChatGPTPulse.exe",
                "GitHub release asset URL synthesis");
            updater.InjectManifestForTest(injected);
            Expect(updater.HasUpdate && updater.LatestVersion == "9.9.1", "InjectManifestForTest works offline");

            // 1. Malformed / missing SHA-256 must fail closed in PerformUpgradeAsync
            updater.PerformUpgradeAsync(true);
            Expect(updater.State == "error" && updater.ErrorMessage.Contains("SHA-256"),
                "PerformUpgradeAsync rejects malformed/short SHA-256");

            var missingShaManifest = PulseUpdater.ParseManifestJson("{\"version\":\"9.9.2\",\"files\":{\"ChatGPTPulse.exe\":{\"sha256\":\"\"}}}", "example-org/gpt-pulse");
            updater.InjectManifestForTest(missingShaManifest);
            updater.PerformUpgradeAsync(true);
            Expect(updater.State == "error" && updater.ErrorMessage.Contains("SHA-256"),
                "PerformUpgradeAsync rejects missing/empty SHA-256");

            // 2. Path-traversal & non-allowlisted filenames must fail closed
            var traversalFileManifest = new PulseReleaseManifest { Version = "9.9.3" };
            traversalFileManifest.Files["..\\evil.exe"] = new PulseUpdateFileInfo
            {
                Name = "..\\evil.exe",
                Url = "https://github.com/example-org/gpt-pulse/releases/latest/download/evil.exe",
                Sha256 = validSha
            };
            traversalFileManifest.Files["ChatGPTPulse.exe"] = new PulseUpdateFileInfo
            {
                Name = "ChatGPTPulse.exe",
                Url = "https://github.com/example-org/gpt-pulse/releases/latest/download/ChatGPTPulse.exe",
                Sha256 = validSha
            };
            updater.InjectManifestForTest(traversalFileManifest);
            updater.PerformUpgradeAsync(true);
            Expect(updater.State == "error" && updater.ErrorMessage.Contains("未授权"),
                "PerformUpgradeAsync rejects path-traversal and non-allowlisted filenames");

            // 3. Path-traversal manifest.Version injected directly must fail closed before creating stageDir
            var traversalVerManifest = new PulseReleaseManifest { Version = "..\\9.9.4" };
            traversalVerManifest.Files["ChatGPTPulse.exe"] = new PulseUpdateFileInfo
            {
                Name = "ChatGPTPulse.exe",
                Url = "https://github.com/example-org/gpt-pulse/releases/latest/download/ChatGPTPulse.exe",
                Sha256 = validSha
            };
            updater.InjectManifestForTest(traversalVerManifest);
            updater.PerformUpgradeAsync(true);
            Expect(updater.State == "error" && updater.ErrorMessage.Contains("版本号"),
                "PerformUpgradeAsync rejects non-SemVer version before stageDir creation");

            // 4. Non-HTTPS and UserInfo download URLs must fail closed
            var httpUrlManifest = new PulseReleaseManifest { Version = "9.9.5" };
            httpUrlManifest.Files["ChatGPTPulse.exe"] = new PulseUpdateFileInfo
            {
                Name = "ChatGPTPulse.exe",
                Url = "http://github.com/example-org/gpt-pulse/releases/latest/download/ChatGPTPulse.exe",
                Sha256 = validSha
            };
            updater.InjectManifestForTest(httpUrlManifest);
            updater.PerformUpgradeAsync(true);
            Expect(updater.State == "error" && updater.ErrorMessage.Contains("HTTPS"),
                "PerformUpgradeAsync rejects non-HTTPS file URL");

            var userInfoUrlManifest = new PulseReleaseManifest { Version = "9.9.6" };
            userInfoUrlManifest.Files["ChatGPTPulse.exe"] = new PulseUpdateFileInfo
            {
                Name = "ChatGPTPulse.exe",
                Url = "https://token:secret@github.com/example-org/gpt-pulse/releases/latest/download/ChatGPTPulse.exe",
                Sha256 = validSha
            };
            updater.InjectManifestForTest(userInfoUrlManifest);
            updater.PerformUpgradeAsync(true);
            Expect(updater.State == "error" && updater.ErrorMessage.Contains("HTTPS"),
                "PerformUpgradeAsync rejects UserInfo in HTTPS file URL");

            updater.InjectManifestForTest(new PulseReleaseManifest { Version = PulseUpdater.CurrentVersion });
            Expect(!updater.HasUpdate, "reset updater version");

            var first = reader.Read(null);
            var target = first.Id;
            reader.WindowResolver = delegate(IntPtr ignored) { return target; };
            BeginFollow(Host.chat);
            track.Stop();
            Expect(badge.IsVisible && !w.IsVisible && timer.IsEnabled, "badge only");
            var frame = new System.Windows.Threading.DispatcherFrame();
            var delay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            int tries = 0;
            delay.Tick += delegate { if (data.Calls.Length > 0 || ++tries > 100) frame.Continue = false; };
            delay.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            delay.Stop();
            Expect(data.Calls.Length > 0 && capsules.Last().Speed.Text.Length > 0, "initial background refresh");
            Draw();
            var surface = (FrameworkElement)badge.Content;
            surface.UpdateLayout();
            var bmp = new RenderTargetBitmap(686, 68, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(surface);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            string badgeOut = Path.Combine(PulseUpdater.OverrideDataDir ?? ".", "badge.png");
            using (var f = File.Create(badgeOut)) png.Save(f);

            var oldId = data.Id;
            var other = first.Sessions.FirstOrDefault(otherSession => otherSession.Id != oldId);
            if (other != null)
            {
                target = other.Id;
                ClearSelection();
                Expect(data.Calls.Length == 0 && data.Id == null && !data.CustomProvider, "clear before selection");
                AcceptSnapshot(reader.Read(null, Host.chat), true);
                Expect(data.Id == target, "independent history");
                target = oldId;
                AcceptSnapshot(reader.Read(null, Host.chat), true);
                Expect(data.Id == oldId, "restore selected conversation");
            }
            if (other != null)
            {
                var prior = Host.chat;
                preferred = oldId; target = other.Id;
                Host.chat = Host.fg = new IntPtr(28);
                Sync();
                Expect(host == Host.chat && preferred == null && !data.CustomProvider && data.Calls.Length == 0, "new window drops previous pin and data");
                var ready = new System.Windows.Threading.DispatcherFrame();
                var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                int retry = 0;
                wait.Tick += delegate { if (data.Id == target || ++retry > 60) ready.Continue = false; };
                wait.Start(); System.Windows.Threading.Dispatcher.PushFrame(ready); wait.Stop();
                Expect(data.Id == target && data.Calls.All(c => c.ThreadId == target), "select idle session in other HWND");
                Host.chat = Host.fg = prior; target = oldId; Sync();
                Expect(host == prior && data.Calls.Length == 0 && !data.CustomProvider, "switch back clears second window");
            }
            var x = badge.Left;
            Host.box.Right -= 84;
            Sync();
            Expect(Math.Abs(badge.Left - x + 84 / scale) < 1.5, "resize");
            OpenPanel(true); Host.fg = new IntPtr(5); Sync();
            Expect(w.IsVisible && expanded && badge.IsVisible, "open");
            Host.fg = Host.chat; Sync();
            Expect(!w.IsVisible && !expanded && badge.IsVisible, "return to chat");
            Host.fg = new IntPtr(12); Sync();
            Expect(!w.IsVisible && !badge.IsVisible && !timer.IsEnabled, "hide when other app focused");
            Host.fg = Host.chat; Sync();
            Expect(badge.IsVisible && timer.IsEnabled, "restore");
            Host.minimized = true; Sync();
            Expect(!badge.IsVisible && !timer.IsEnabled, "minimize");
            Host.minimized = false; Sync();
            Expect(badge.IsVisible, "unminimize");
            Host.visible = false; Host.fg = IntPtr.Zero; Sync();
            Expect(!badge.IsVisible && !timer.IsEnabled, "close");
            missing = DateTime.UtcNow.AddSeconds(-4); Sync();
            Expect(closed, "exit");
        }
    }

    class TestFollow
    {
        [STAThread]
        static int Main()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ChatGPTPulseFollowTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string savedGitHubRepo = PulseUpdater.GitHubRepo;
            string savedEnvRepo = Environment.GetEnvironmentVariable("GPTPULSE_GITHUB_REPO");
            string savedEnvManifest = Environment.GetEnvironmentVariable("GPTPULSE_MANIFEST_URL");
            string savedCodexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            PulseUpdater.GitHubRepo = "";
            Environment.SetEnvironmentVariable("GPTPULSE_GITHUB_REPO", null);
            Environment.SetEnvironmentVariable("GPTPULSE_MANIFEST_URL", null);
            PulseUpdater.NetworkEnabled = false;
            PulseUpdater.OverrideDataDir = tempDir;
            Environment.SetEnvironmentVariable("CODEX_HOME", tempDir);
            Directory.CreateDirectory(Path.Combine(tempDir, "sessions"));
            for (int n = 1; n <= 2; n++)
            {
                string id = "12345678-0000-0000-0000-00000000000" + n;
                var json = new System.Web.Script.Serialization.JavaScriptSerializer();
                var origin = DateTimeOffset.UtcNow.AddSeconds(-100 - n * 15);
                Func<int, string, object, string> line = (i, type, p) => json.Serialize(new { timestamp = origin.UtcDateTime.AddSeconds(i).ToString("o"), type = type, payload = p }) + "\n";
                string log = line(0, "session_meta", new { id = id, source = "vscode", model_provider = "openai" }) +
                    line(1, "event_msg", new { type = "task_started", turn_id = "turn", model_context_window = 200000 }) +
                    line(10, "event_msg", new { type = "item_completed", item = new { type = "AgentMessage" }, content_token_count = 1, started_at_ms = origin.AddMilliseconds(9700).ToUnixTimeMilliseconds() }) +
                    line(11, "token_usage_record", new { thread_id = id, response_id = "resp_f" + n, turn_id = "turn", model = "gpt", usage = new { input_tokens = 198000, cached_input_tokens = 12000, output_tokens = 849, reasoning_output_tokens = 46 } }) +
                    line(12, "event_msg", new { type = "task_complete" });
                File.WriteAllText(Path.Combine(tempDir, "sessions", "rollout-test-" + id + ".jsonl"), log);
            }
            try
            {
                var app = new Application();
                app.Startup += delegate { new PanelApp().Scenario(); };
                return app.Run();
            }
            catch (Exception ex)
            {
                while (ex != null)
                {
                    Console.WriteLine(ex.GetType().Name);
                    try { Console.WriteLine(ex.Message); } catch { }
                    try { Console.WriteLine(ex.StackTrace); } catch { }
                    ex = ex.InnerException;
                }
                return 1;
            }
            finally
            {
                PulseUpdater.GitHubRepo = savedGitHubRepo;
                Environment.SetEnvironmentVariable("GPTPULSE_GITHUB_REPO", savedEnvRepo);
                Environment.SetEnvironmentVariable("GPTPULSE_MANIFEST_URL", savedEnvManifest);
                Environment.SetEnvironmentVariable("CODEX_HOME", savedCodexHome);
                PulseUpdater.OverrideDataDir = null;
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
