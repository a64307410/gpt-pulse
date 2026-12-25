using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

[assembly: AssemblyTitle("ChatGPT 性能监测")]
[assembly: AssemblyDescription("本地会话性能与健康取证小窗")]
[assembly: AssemblyVersion("1.3.7.0")]

namespace Pulse
{
    internal partial class PanelApp
    {
        const string Ink = "#F3F5FA", Text2 = "#BDBDC6", Muted = "#A5A9B5", Blue = "#5995FF",
            Green = "#15BE68", BlueBg = "#212D46", GreenBg = "#142922", Clear = "#00000000";
        static readonly Dictionary<string, Brush> brushes = new Dictionary<string, Brush>();
        static Brush B(string hex)
        {
            Brush b;
            if (!brushes.TryGetValue(hex, out b))
            {
                b = (Brush)new BrushConverter().ConvertFromString(hex);
                b.Freeze();
                brushes[hex] = b;
            }
            return b;
        }
        static TextBlock T(string text, string hex, double size = 14, bool bold = false)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = size,
                Foreground = B(hex),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
        }
        static StackPanel Caption(string icon, string title, string color, double size = 14, bool bold = false)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (icon != null) p.Children.Add(Icons.Make(icon, size + 2, B(color)));
            if (title != null)
            {
                var t = T(title, color, size, bold);
                if (icon != null) t.Margin = new Thickness(7, 0, 0, 0);
                p.Children.Add(t);
            }
            return p;
        }
        static Button Btn(object content, Action act, string bg = Clear)
        {
            var b = new Button { Content = content, Background = B(bg) };
            b.Click += delegate { act(); };
            return b;
        }

        internal Window w;
        StackPanel body;
        DockPanel bar;
        ContentControl heading;
        ScrollViewer scroller;
        Popup picker;
        Reader reader = new Reader();
        internal HealthEngine health = new HealthEngine();
        internal PulseUpdater updater = new PulseUpdater(true);
        Snapshot data = new Snapshot();

        string preferred;
        int selectionGeneration;
        bool deferredView, panelDirty;
        bool fullPin, busy, pending, paused, small, closed;
        int page = 2, interval = 1, mode = 1, shown = 100;
        double priorW, priorH;
        DispatcherTimer timer = new DispatcherTimer();
        E El<E>(string name) where E : FrameworkElement { return (E)w.FindName(name); }
        Button Cmd(string name) { return El<Button>(name); }
        void Tool(string name, string glyph, Action a)
        {
            var b = Cmd(name);
            b.Content = Icons.Make(glyph, 16, B(Text2));
            b.Click += delegate { a(); };
        }

        internal PanelApp()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Shell.xaml"))
                w = (Window)XamlReader.Load(stream);
            w.Language = XmlLanguage.GetLanguage("zh-CN");
            body = El<StackPanel>("Body");
            bar = El<DockPanel>("Bar");
            heading = El<ContentControl>("Heading");
            scroller = El<ScrollViewer>("Scroll");
            picker = El<Popup>("Picker");
            El<TextBox>("SessionQuery").TextChanged += (s, e) => FillChoices();
            El<TextBox>("SessionQuery").KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { picker.IsOpen = false; e.Handled = true; }
                if (e.Key == Key.Enter)
                {
                    var first = El<StackPanel>("Options").Children.OfType<Button>().FirstOrDefault();
                    if (first != null) first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    e.Handled = true;
                }
            };
            El<Viewbox>("MiniView").Child = CreateCapsule(false);

            var desk = SystemParameters.WorkArea;
            w.Width = Math.Min(w.Width, desk.Width - 28);
            w.Height = Math.Min(w.Height, desk.Height - 28);
            w.Left = Math.Max(desk.Left, desk.Right - w.Width - 22);
            w.Top = Math.Max(desk.Top, desk.Top + Math.Min(74, (desk.Height - w.Height) / 2));
            El<Grid>("TitleBar").MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    if (following) { if (e.ClickCount == 2) OpenPanel(false); return; }
                    if (e.ClickCount == 2) ToggleSmall();
                    else try { w.DragMove(); } catch (InvalidOperationException) { }
                }
            };
            Tool("Refresh", "refresh-cw", () =>
            {
                if (page == 1 && allHistory) { if (!historyLoading) RefreshHistory(); return; }
                Poll(true);
            });
            Tool("Pin", "pin", () => { w.Topmost = !w.Topmost; Status(); if (page == 3) Draw(); });
            Tool("Mini", "panel-top-close", ToggleSmall);
            Tool("Minimize", "minus", () => w.WindowState = WindowState.Minimized);
            Tool("Quit", "x", () => { if (following) OpenPanel(false); else w.Close(); });
            Cmd("Pause").Click += (s, e) => TogglePause();
            Cmd("UpdateBadge").Click += (s, e) => OnTopUpdateBadgeClick();
            Cmd("Choose").Click += (s, e) => Choose();
            w.Closing += (s, e) => { if (following && !closed && expanded) { e.Cancel = true; OpenPanel(false); } };
            w.Closed += (s, e) => { closed = true; updater.StopBackgroundSchedule(); timer.Stop(); track.Stop(); };
            timer.Tick += (s, e) => Poll(false);
            timer.Interval = TimeSpan.FromSeconds(interval);
            updater.Changed += () =>
            {
                if (closed) return;
                Action refresh = () =>
                {
                    if (closed) return;
                    if (page == 3 && !small && !ViewEditing) Draw();
                    else Status();
                };
                if (w.Dispatcher.CheckAccess()) refresh();
                else w.Dispatcher.BeginInvoke(refresh);
            };
            w.Loaded += (s, e) =>
            {
                updater.StartBackgroundSchedule();
                if (!following) { Poll(true); timer.Start(); }
            };
            LoadPrices();
            Draw();
        }

        void ToggleSmall()
        {
            if (following) { OpenPanel(false); return; }
            double rightEdge = w.Left + w.Width;
            small = !small;
            if (small) { fullPin = w.Topmost; w.Topmost = true; }
            else w.Topmost = fullPin;
            var desk = SystemParameters.WorkArea;
            if (small)
            {
                priorW = w.Width; priorH = w.Height;
                El<DockPanel>("Full").Visibility = Visibility.Collapsed;
                w.MinHeight = 39; w.MinWidth = 343;
                w.Width = 343; w.Height = 39;
                w.MaxWidth = 343; w.MaxHeight = 39;
            }
            else
            {
                w.MaxWidth = w.MaxHeight = Double.PositiveInfinity;
                w.MinHeight = 358; w.MinWidth = 692;
                w.Width = priorW; w.Height = priorH;
                w.Left = rightEdge - w.Width;
                if (w.Left >= desk.Left && w.Left < desk.Right && w.Top >= desk.Top && w.Top < desk.Bottom)
                {
                    w.Left = Math.Max(desk.Left, Math.Min(w.Left, desk.Right - w.Width - 8));
                    w.Top = Math.Max(desk.Top, Math.Min(w.Top, desk.Bottom - w.Height - 8));
                }
                El<DockPanel>("Full").Visibility = Visibility.Visible;
            }
            if (small) w.Left = rightEdge - w.Width;
            if (rightEdge >= desk.Left && rightEdge <= desk.Right) w.Left = Math.Max(desk.Left, w.Left);
            El<DockPanel>("TopControls").Visibility = small ? Visibility.Collapsed : Visibility.Visible;
            El<Viewbox>("MiniView").Visibility = small ? Visibility.Visible : Visibility.Collapsed;
            Draw();
        }

        void TogglePause()
        {
            paused = !paused;
            if (page == 0) Draw(); else Status();
            if (!paused) Poll(true);
        }

        static string SessionCaption(Session item)
        {
            if (item == null) return "";
            if (!String.IsNullOrWhiteSpace(item.Title)) return item.Title;
            return String.IsNullOrWhiteSpace(item.Label) ? item.Id : item.Label;
        }

        void Choose()
        {
            if (picker.IsOpen) { picker.IsOpen = false; return; }
            El<TextBox>("SessionQuery").Clear();
            FillChoices();
            picker.IsOpen = true;
            El<TextBox>("SessionQuery").Focus();
        }

        void FillChoices()
        {
            var options = El<StackPanel>("Options");
            var q = El<TextBox>("SessionQuery").Text.Trim();
            El<TextBlock>("SearchHint").Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            options.Children.Clear();
            El<ScrollViewer>("SessionScroll").ScrollToHome();
            var sessions = data.Sessions.Where(x => q.Length == 0 ||
                (x.Title + " " + x.Id + " " + x.Label + " " + x.Updated.ToString("yyyy-MM-dd HH:mm")).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(x => x.Active).ThenByDescending(x => x.Updated).ToArray();
            if (q.Length == 0) AddOption(new Session { Label = following ? "跟随当前窗口" : "跟随当前会话" }, options);
            AddOptions(sessions, 0, options);
            if (sessions.Length == 0) options.Children.Add(T("  没有匹配的会话", Muted, 14));
        }

        void AddOptions(Session[] sessions, int start, StackPanel options)
        {
            int end = Math.Min(sessions.Length, start + 70);
            for (int i = start; i < end; i++) AddOption(sessions[i], options);
            if (end < sessions.Length)
            {
                Button more = null;
                more = Btn(T("再显示 " + Math.Min(70, sessions.Length - end) + " 个会话", Blue, 14), () =>
                {
                    options.Children.Remove(more); AddOptions(sessions, end, options);
                });
                options.Children.Add(more);
            }
        }

        void AddOption(Session item, StackPanel options)
        {
            string id = item.Id;
            bool sel = preferred == id;
            var row = new DockPanel();
            var icon = Icons.Make(sel ? "check" : item.Active || id == null ? "activity" : "clock-3", 16, B(sel ? Blue : item.Active ? Green : Muted));
            icon.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(icon);
            if (id != null)
            {
                var time = T(item.Active ? "运行中" : item.Updated.ToString("MM-dd HH:mm"), item.Active ? Green : Muted, 12);
                time.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(time, Dock.Right); row.Children.Add(time);
            }
            row.Children.Add(T(SessionCaption(item), sel ? Blue : Ink, 14, sel));
            var b = Btn(row, () => SelectSession(id), sel ? BlueBg : Clear);
            b.ToolTip = id == null ? SessionCaption(item) : SessionCaption(item) + "\n" + item.Label + "  ·  " + item.Id;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = new Thickness(10, 5, 10, 5); b.MinHeight = 36;
            options.Children.Add(b);
        }

        void SelectSession(string id)
        {
            picker.IsOpen = false;
            preferred = id;
            ClearSelection();
            Poll(true);
        }

        void ClearSelection()
        {
            ++selectionGeneration;
            latestWireReport = null;
            data = new Snapshot { Sessions = data.Sessions, Error = "正在读取会话…" };
            InvalidateDiagnosticsCache();
            ResetSessionViews();
            shown = 100;
            scroller.ScrollToHome();
            Draw();
        }

        void AcceptSnapshot(Snapshot next, bool force)
        {
            bool switched = next.Id != data.Id || next.CustomProvider != data.CustomProvider || next.Provider != data.Provider;
            bool probeMatched = AutoMatchActiveBlindProbe(next.Calls);
            next.ProbeVersion = health.Version;
            bool changed = force || switched || probeMatched || next.Calls.Length != data.Calls.Length ||
                next.Updated != data.Updated || next.Active != data.Active || data.Error != next.Error ||
                next.ProbeVersion != data.ProbeVersion || next.Title != data.Title ||
                next.ContextLimit != data.ContextLimit || next.ActiveTurn != data.ActiveTurn ||
                next.ActiveModel != data.ActiveModel || next.ActiveStartMs != data.ActiveStartMs ||
                (next.Calls.Length > 0 && data.Calls.Length > 0 && (
                    next.Calls.Last().ResponseId != data.Calls.Last().ResponseId ||
                    next.Calls.Last().PlanType != data.Calls.Last().PlanType ||
                    next.Calls.Last().PrimaryUsedPct != data.Calls.Last().PrimaryUsedPct ||
                    next.Calls.Last().DetectedProbeReply != data.Calls.Last().DetectedProbeReply));
            if (switched)
            {
                selectionGeneration++;
                latestWireReport = null;
                ResetSessionViews();
                shown = 100;
                scroller.ScrollToHome();
            }
            bool runningChanged = next.Sessions.Count(x => x.Active) != data.Sessions.Count(x => x.Active);
            data = next;
            if (!switched && !force && !probeMatched && ViewEditing)
            {
                deferredView |= changed;
                if (changed || runningChanged) Status();
                return;
            }
            if (changed || deferredView)
            {
                deferredView = false;
                if (!switched && !force && !probeMatched && (page == 3 || (page == 1 && allHistory))) Status();
                else Draw();
            }
            else if (runningChanged) Meter();
            if (switched && picker.IsOpen) FillChoices();
        }

        async void Poll(bool force)
        {
            if (closed || (!force && paused)) return;
            if (!(SynchronizationContext.Current is DispatcherSynchronizationContext))
            {
                await w.Dispatcher.InvokeAsync(new Action(() => Poll(force)));
                return;
            }
            if (busy) { pending |= force; return; }
            busy = true;
            string id = preferred;
            IntPtr target = following ? host : IntPtr.Zero;
            int gen = selectionGeneration;
            Snapshot next;
            try
            {
                next = await Task.Run(() => reader.Read(id, target));
                next.ProbeVersion = health.Version;
            }
            catch (Exception)
            {
                next = new Snapshot { Error = "读取失败，请稍后刷新", Sessions = data.Sessions };
            }
            finally { busy = false; }
            if (closed) return;
            if (gen == selectionGeneration && preferred == id && target == (following ? host : IntPtr.Zero) && (force || !paused))
            {
                AcceptSnapshot(next, force);
            }
            if (pending) { pending = false; Poll(true); }
        }

        void OnTopUpdateBadgeClick()
        {
            if (!String.IsNullOrEmpty(updater.ErrorMessage))
            {
                if (small) ToggleSmall();
                page = 3;
                scroller.ScrollToHome();
                Draw();
                return;
            }
            if (updater.HasUpdate && !updater.IsBusy)
            {
                updater.PerformUpgradeAsync(true, delegate
                {
                    w.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (closed) return;
                        if (small) ToggleSmall();
                        page = 3;
                        scroller.ScrollToHome();
                        Draw();
                    }));
                });
            }
        }

        void UpdateHeaderBadgeButton()
        {
            var ub = Cmd("UpdateBadge");
            if (small)
            {
                ub.Visibility = Visibility.Collapsed;
                return;
            }
            if (updater.State == "updating")
            {
                ub.Content = Caption("refresh-cw", "升级中…", Blue, 12.5, true);
                ub.Background = B(BlueBg);
                ub.IsEnabled = false;
                ub.ToolTip = "正在下载并校验最新版本…";
                ub.Visibility = Visibility.Visible;
            }
            else if (!String.IsNullOrEmpty(updater.ErrorMessage))
            {
                ub.Content = Caption("info", "升级异常", "#FF8C42", 12.5, true);
                ub.Background = B("#352116");
                ub.IsEnabled = true;
                ub.ToolTip = updater.ErrorMessage + "\n点击跳转至控制中心查看详情";
                ub.Visibility = Visibility.Visible;
            }
            else if (updater.HasUpdate)
            {
                ub.Content = Caption("download", "升级 v" + updater.LatestVersion, Green, 12.5, true);
                ub.Background = B(GreenBg);
                ub.IsEnabled = true;
                ub.ToolTip = "点击一键升级至 v" + updater.LatestVersion + (String.IsNullOrEmpty(updater.ReleaseNotes) ? "" : ("\n" + updater.ReleaseNotes));
                ub.Visibility = Visibility.Visible;
            }
            else
            {
                ub.Visibility = Visibility.Collapsed;
            }
        }

        void Status()
        {
            Meter();
            if (small)
            {
                double width = Math.Max(343, 343 + (slotOrder.Count - 3) * 77 + (capsuleSignalVisible ? 132 : 0));
                if (w.Width != width) { double edge = w.Left + w.Width; w.MaxWidth = width; w.Width = width; w.Left = edge - width; }
            }
            UpdateHeaderBadgeButton();
            var last = data.Calls.LastOrDefault();
            var latestSignal = CurrentSignal(last);
            var p = Cmd("Pause");
            p.Content = Caption(paused ? "play" : "activity", paused ? "已暂停" : "监测中", paused ? "#F2BA67" : Green, 16, true);
            p.Background = B(paused ? "#392E22" : GreenBg);
            p.ToolTip = paused ? "继续刷新" : "暂停刷新";
            Cmd("Pin").Content = Icons.Make(w.Topmost ? "pin-off" : "pin", 16, B(w.Topmost ? Blue : Text2));
            Cmd("Pin").Background = B(w.Topmost ? BlueBg : Clear);
            Cmd("Pin").ToolTip = w.Topmost ? "取消置顶" : "窗口置顶";
            var chosen = data.Sessions.FirstOrDefault(s => s.Id == data.Id);
            var caption = String.IsNullOrEmpty(data.Title) ? SessionCaption(chosen) : data.Title;
            var title = (preferred != null ? "已固定" : following ? "当前窗口" : "当前会话") +
                (String.IsNullOrWhiteSpace(caption) ? (data.Error == null ? "" : " · " + data.Error) : " (" + caption + ")");
            var selectRow = new DockPanel();
            var arrow = Icons.Make("chevron-down", 17, B(Muted));
            arrow.Margin = new Thickness(10, 0, 0, 0); DockPanel.SetDock(arrow, Dock.Right); selectRow.Children.Add(arrow);
            selectRow.Children.Add(T(title, Ink, w.Width < 780 ? 15 : 17, true));
            Cmd("Choose").Content = selectRow;
            Cmd("Choose").ToolTip = title + "\n点击查找历史会话，选择第一项恢复跟随";
            var left = El<TextBlock>("FootLeft");
            var right = El<TextBlock>("FootRight");
            string modeLabel = data.CustomProvider ? ("第三方反代 (" + data.Provider + ")") : "官方直连";
            left.Text = data.Error ?? (page == 2 ? (modeLabel + " · 均速包含等待时间，悬停在速度上查看详情") : (modeLabel + "  ·  " + data.Calls.Length + " 次调用"));
            left.Foreground = B(Muted);
            left.ToolTip = null;
            if (latestSignal != null && (latestSignal.HasAlert || latestSignal.RecentProbeVerified) && data.Error == null && last != null)
            {
                left.Text = latestSignal.TableCellText + "   ·   最近调用 " + last.Time.ToString("HH:mm:ss");
                left.Foreground = B(latestSignal.ColorHex);
                left.ToolTip = latestSignal.FormatTooltip();
            }
            if (paused) { left.Text = "自动刷新已暂停"; left.ToolTip = null; left.Foreground = B(Muted); }
            right.Text = last == null ? "" : ("上下文  " + Count(last.Input) + (data.ContextLimit > 0 ? " / " + Count(data.ContextLimit) : "") + "  Token");
            right.ToolTip = "本次请求的输入 token 数和日志中声明的上下文上限";
            if (page == 1 && allHistory)
            {
                left.Text = "本机全部会话 · 仅本地统计"; left.ToolTip = null; left.Foreground = B(Muted);
                right.Text = historyData == null ? "" : "统计快照  " + historyAsOf.ToString("MM-dd HH:mm:ss"); right.ToolTip = null;
            }
        }

        internal void Draw()
        {
            if (page < 0 || page > 3) page = 2;
            Status();
            if (small) return;
            if (following && badge != null && !expanded) { panelDirty = true; return; }
            panelDirty = false;
            var nav = El<UniformGrid>("Nav");
            nav.Children.Clear();
            var nameList = new List<string> { "实时监控", "用量统计", "调用明细" + (data.Calls.Length == 0 ? "" : " (" + data.Calls.Length + ")"), "控制中心" };
            var iconList = new List<string> { "activity", "chart-no-axes-column", "table-2", "settings-2" };
            nav.Columns = nameList.Count;
            for (int i = 0; i < nameList.Count; i++)
            {
                int tab = i;
                bool current = page == i;
                nav.Children.Add(Btn(new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = Caption(iconList[i], nameList[i], current ? Blue : Text2, 18, current) },
                    () => { page = tab; scroller.ScrollToHome(); Draw(); }, current ? BlueBg : Clear));
            }
            body.Children.Clear();
            bar.Children.Clear();
            bar.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
            heading.Content = null;
            if (page == 3)
            {
                Settings();
                return;
            }
            if (page != 1 && data.Calls.Length == 0)
            {
                var msg = T(data.Error ?? "等待本地会话的首条用量记录", Muted, 15);
                msg.Margin = new Thickness(10, 50, 10, 0); msg.HorizontalAlignment = HorizontalAlignment.Center;
                body.Children.Add(msg); return;
            }
            if (page == 0) RealTime();
            if (page == 1) Usage();
            if (page == 2) Details();
        }

        [STAThread]
        public static void Main()
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("zh-CN");
            bool automatic = Environment.GetCommandLineArgs().Contains("--follow");
            bool created;
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, Host.PanelEvent, out created))
            {
                if (!created) { if (!automatic) signal.Set(); return; }
                var target = Host.Find();
                if (automatic && target == IntPtr.Zero) return;
                var app = new Application();
                var main = new PanelApp();
                bool attach = target != IntPtr.Zero && (automatic || !Host.IsIconic(target));
                if (attach)
                {
                    app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                    app.MainWindow = main.w;
                    app.Startup += delegate
                    {
                        main.BeginFollow(target);
                        if (!automatic) main.OpenPanel(true);
                    };
                }
                else if (Environment.GetCommandLineArgs().Contains("--mini"))
                {
                    main.ToggleSmall();
                    main.w.Top = SystemParameters.WorkArea.Top + 12;
                    main.w.Left = Math.Max(SystemParameters.WorkArea.Left, SystemParameters.WorkArea.Right - main.w.Width - 135);
                    main.w.ShowActivated = false;
                }
                var waiter = ThreadPool.RegisterWaitForSingleObject(signal, delegate
                {
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (main.following) { main.OpenPanel(true); return; }
                        main.w.WindowState = WindowState.Normal; if (main.small) main.ToggleSmall(); main.w.Activate();
                    }));
                }, null, -1, false);
                Environment.ExitCode = attach ? app.Run() : app.Run(main.w);
                waiter.Unregister(null);
            }
        }
    }
}
