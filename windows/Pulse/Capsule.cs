using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulse
{
    internal partial class PanelApp
    {
        sealed class CapsuleParts
        {
            internal TextBlock Count, Context, Speed, First;
            internal Ellipse Dot;
            internal Path Arc;
            internal Border Active;
            internal StackPanel Row;
            internal Grid Ring;
            internal Border Menu, Signal;
            internal TextBlock SignalText;
            internal Ellipse SignalDot;
            internal TextBlock[] Extra = new TextBlock[5];
        }
        readonly List<CapsuleParts> capsules = new List<CapsuleParts>();
        static readonly string[] SlotNames = { "上下文", "本步速度", "首字延迟", "缓存率", "会话均速", "本步耗时", "本步费用", "会话用量" };
        readonly List<int> slotOrder = new List<int> { 0, 1, 2 };

        void AssembleSlots(CapsuleParts v)
        {
            var row = v.Row;
            row.Children.Clear();
            row.Children.Add(v.Active);
            for (int i = 0; i < slotOrder.Count; i++)
            {
                if (i > 0) row.Children.Add(Divider());
                var k = slotOrder[i];
                if (k == 0) row.Children.Add(v.Ring);
                row.Children.Add(k == 0 ? v.Context : k == 1 ? v.Speed : k == 2 ? v.First : v.Extra[k - 3]);
            }
            row.Children.Add(v.Signal);
            row.Children.Add(v.Menu);
        }

        void CapsuleSettings()
        {
            body.Children.Add(new Border { Height = 1, Background = B("#32343C"), Margin = new Thickness(6, 12, 8, 12) });
            body.Children.Add(StatTitle("胶囊指标", "选择 1 至 5 项 · 按点击顺序排列"));
            var strip = new WrapPanel { Margin = new Thickness(5, 0, 6, 0) };
            Action update = () => { foreach (var v in capsules) AssembleSlots(v); SaveViewOptions(); Draw(); };
            for (int i = 0; i < SlotNames.Length; i++)
            {
                int k = i, index = slotOrder.IndexOf(i);
                var option = Choice((index < 0 ? "" : (index + 1) + "  ") + SlotNames[i], index >= 0, () =>
                {
                    if (!slotOrder.Remove(k)) slotOrder.Add(k);
                    update();
                });
                option.IsEnabled = index >= 0 ? slotOrder.Count > 1 : slotOrder.Count < 5;
                strip.Children.Add(option);
            }
            strip.Children.Add(Choice("恢复默认", false, () => { slotOrder.Clear(); slotOrder.AddRange(new[] { 0, 1, 2 }); update(); }));
            body.Children.Add(strip);
            StatNote("健康预警与探针验真徽章在触发时自动显示于胶囊右侧；满血正常状态下默认收起以保持界面清爽。");
        }

        static Border Divider()
        {
            return new Border { Height = 13, Width = 1, VerticalAlignment = VerticalAlignment.Center, Background = B("#44444A"), Margin = new Thickness(9, 0, 9, 0) };
        }

        static TextBlock Slot(string label)
        {
            return T(label, Text2, 14, true);
        }

        FrameworkElement CreateCapsule(bool follow)
        {
            var v = new CapsuleParts();
            var row = v.Row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                Height = 34,
                Margin = new Thickness(5, 0, 1, 0)
            };
            var active = new StackPanel { Orientation = Orientation.Horizontal };
            v.Dot = new Ellipse { Width = 9, Height = 9, Fill = B("#626269"), Margin = new Thickness(0, 0, 7, 0) };
            active.Children.Add(v.Dot); active.Children.Add(v.Count = Slot("0 运行中"));
            v.Active = new Border
            {
                Background = B("#1B1B1F"),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(10, 0, 10, 0),
                Height = 31,
                VerticalAlignment = VerticalAlignment.Center,
                Child = active,
                Margin = new Thickness(0, 0, 15, 0)
            };
            v.Active.MouseLeftButtonUp += (s, e) => { e.Handled = true; CapsuleMenu(v.Active, true); };
            var ring = v.Ring = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) };
            ring.Children.Add(new Ellipse { Width = 14, Height = 14, Stroke = B("#46464C"), StrokeThickness = 2.3 });
            ring.Children.Add(v.Arc = new Path { StrokeThickness = 2.3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            v.Context = Slot("—"); v.Speed = Slot("— t/s"); v.First = Slot("—");
            AttachSpeedTip(v.Speed, () =>
            {
                var call = data.Calls.LastOrDefault();
                return StepSpeedTip(call);
            });
            for (int i = 0; i < v.Extra.Length; i++) v.Extra[i] = Slot("—");
            var info = new StackPanel { Orientation = Orientation.Horizontal };
            v.SignalDot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            v.SignalText = T("", Muted, 13, true);
            info.Children.Add(v.SignalDot); info.Children.Add(v.SignalText);
            v.Signal = new Border
            {
                Child = info,
                Height = 27,
                Padding = new Thickness(9, 0, 10, 0),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(13, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            v.Signal.MouseLeftButtonUp += (s, e) => { e.Handled = true; OpenView(0); };
            ToolTipService.SetInitialShowDelay(v.Signal, 120);
            ToolTipService.SetShowDuration(v.Signal, 30000);
            ToolTipService.SetInitialShowDelay(v.First, 150);
            var dots = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 3; i++) dots.Children.Add(new Ellipse { Width = 2.5, Height = 2.5, Fill = B(Text2), Margin = new Thickness(0, 1.35, 0, 1.35) });
            var menu = v.Menu = new Border { Child = dots, Background = Brushes.Transparent, Width = 25, Margin = new Thickness(8, 0, 0, 0), ToolTip = "更多选项" };
            menu.MouseLeftButtonUp += (s, e) => { e.Handled = true; CapsuleMenu(menu, false); };
            AssembleSlots(v);
            ToolTipService.SetInitialShowDelay(row, 260);
            row.MouseRightButtonUp += (s, e) => { e.Handled = true; CapsuleMenu(row, false); };
            row.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (follow) OpenPanel(!expanded); else if (small) ToggleSmall(); };
            if (!follow) row.MouseLeftButtonDown += (s, e) => { if (e.ClickCount > 1) e.Handled = true; };
            capsules.Add(v);
            return row;
        }

        void OpenView(int next)
        {
            page = next;
            if (following) OpenPanel(true); else if (small) ToggleSmall();
            scroller.ScrollToHome(); Draw();
        }

        void CapsuleMenu(FrameworkElement target, bool running)
        {
            var m = new ContextMenu
            {
                PlacementTarget = target,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                Background = B("#1D1D22"),
                Foreground = B(Ink),
                BorderBrush = B("#35353D"),
                Padding = new Thickness(5),
                MaxHeight = 390
            };
            Action<string, Action> add = (label, action) =>
            {
                var item = new MenuItem { Header = label, Foreground = B(Ink), Padding = new Thickness(9, 6, 14, 6), FontSize = 14 };
                item.Click += delegate { m.IsOpen = false; action(); };
                m.Items.Add(item);
            };
            if (running)
            {
                foreach (var item in data.Sessions.Where(s => s.Active).OrderByDescending(s => s.Updated))
                {
                    var id = item.Id;
                    string caption = SessionCaption(item);
                    if (caption.Length > 33) caption = caption.Substring(0, 32) + "…";
                    add("●   " + caption, () => { SelectSession(id); OpenView(2); });
                }
                if (m.Items.Count == 0) m.Items.Add(new MenuItem { Header = "当前没有运行中的会话", IsEnabled = false });
                m.Items.Add(new Separator());
                add("所有会话…", () => { OpenView(2); Choose(); });
            }
            else
            {
                add("实时监控", () => OpenView(0));
                add("用量统计", () => OpenView(1));
                add("调用明细", () => OpenView(2));
                if (HasRichLocalDiagnostics()) add("查看本会话全部提醒", ShowAlertHistory);
                add("认知盲测与协议验真", () => OpenView(3));
                add("控制中心", () => OpenView(3));
                m.Items.Add(new Separator());
                add(paused ? "继续监控" : "暂停监控", TogglePause);
                add("立即刷新", () => Poll(true));
                if (preferred != null) add("恢复跟随", () => SelectSession(null));
                if (following) add("本次退出", ExitFollow); else add("关闭", () => w.Close());
            }
            m.IsOpen = true;
        }

        void ShowAlertHistory()
        {
            if (!HasRichLocalDiagnostics()) return;
            ResetSessionViews();
            viewSession = data.Id;
            mode = 1;
            quick = 8;
            showProtocol = true;
            searchVisible = true;
            OpenView(2);
        }

        string SignalHint(Call last, StepProtocolInfo p)
        {
            string scope = last == null ? "当前会话" : ("第 " + data.Calls.Length + " 步   ·   " + CallTime(last.Time, true));
            if (p == null) return scope + "\n等待有效的本地会话用量记录。";
            var text = scope + "\n" + p.FormatTooltip();
            if (last != null && last.FirstNote != null)
                text += "\n" + last.FirstNote;
            return text + "\n单击打开实时监控与提醒详情";
        }

        bool capsuleSignalVisible;

        StepProtocolInfo ResolveCapsuleSignal(Call last, StepProtocolInfo current, out string prefix, out string overrideTip)
        {
            prefix = "";
            overrideTip = null;
            if (current != null && (current.Level >= 1 || current.RecentProbeVerified))
                return current;

            // Carry forward an active-turn alert for up to 90s while a brief tool ping step is in flight.
            if (!paused && data.Active && last != null && !String.IsNullOrEmpty(data.ActiveTurn) && last.Turn == data.ActiveTurn)
            {
                var diagArr = GetLocalDiagnostics();
                for (int i = data.Calls.Length - 2; i >= 0 && i >= data.Calls.Length - 4; i--)
                {
                    var prior = data.Calls[i];
                    if (prior.Turn != last.Turn || (last.Time - prior.Time) > TimeSpan.FromSeconds(90)) break;
                    var old = i < diagArr.Length ? diagArr[i] : null;
                    if (old != null && old.Level >= 1)
                    {
                        prefix = "#" + (i + 1) + " ";
                        overrideTip = "当前步骤 #" + data.Calls.Length + " 正在继续执行工具链，以下保留同轮最近预警 #" + (i + 1) + "：\n" + old.FormatTooltip();
                        return old;
                    }
                }
            }
            return null;
        }

        void PaintSignal(CapsuleParts v, Call last, StepProtocolInfo shownSignal, string prefix, string overrideTip)
        {
            if (!capsuleSignalVisible || shownSignal == null)
            {
                v.Signal.Visibility = Visibility.Collapsed;
                v.Signal.ToolTip = null;
                v.SignalText.Text = "";
                return;
            }
            v.Signal.Visibility = Visibility.Visible;
            string color = shownSignal.ColorHex;
            v.SignalDot.Fill = v.SignalText.Foreground = B(color);
            v.SignalText.Text = prefix + shownSignal.CapsuleText;
            v.Signal.Background = B(shownSignal.Level == 3 ? "#381B25"
                : shownSignal.Level == 2 ? "#382414"
                : shownSignal.Level == 1 ? "#332A19"
                : color == "#1DC270" ? "#142A22" : "#24252B");
            v.Signal.ToolTip = new ToolTip
            {
                MaxWidth = 460,
                Background = B("#202127"),
                Foreground = B(Ink),
                BorderBrush = B("#40424A"),
                Content = new TextBlock
                {
                    Text = overrideTip ?? SignalHint(last, shownSignal),
                    Foreground = B(Ink),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 21
                },
                Padding = new Thickness(12, 8, 12, 8)
            };
        }

        void Meter()
        {
            var last = data.Calls.LastOrDefault();
            var rawSignal = CurrentSignal(last);
            string sigPrefix, sigOverrideTip;
            var shownSignal = ResolveCapsuleSignal(last, rawSignal, out sigPrefix, out sigOverrideTip);
            capsuleSignalVisible = shownSignal != null && (shownSignal.Level >= 1 || shownSignal.RecentProbeVerified);
            var timing = last == null ? null : new StepMeasurements(last);
            int n = data.Sessions.Count(x => x.Active && x.Id != data.Id) + (data.Active ? 1 : 0);
            double fraction = last == null || data.ContextLimit <= 0 ? -1 : (double)last.Input / data.ContextLimit;
            string caption = String.IsNullOrWhiteSpace(data.Title) ? "当前会话" : data.Title;
            string time = last == null ? "" : last.Time.ToString("HH:mm:ss");
            string speedMean = slotOrder.Contains(4) ? SpeedValue(WeightedSpeed(data.Calls)).Replace(" tok/s", " t/s") : "";
            string volume = slotOrder.Contains(7) && last != null ? Count(data.Calls.Sum(x => x.Input + x.Output)) : "—";
            foreach (var v in capsules)
            {
                v.Dot.Fill = B(paused ? "#F3A447" : n > 0 ? Green : "#606067");
                v.Active.Background = B(!paused && n > 0 ? "#142922" : "#1B1B1F");
                v.Active.ToolTip = "全部运行中的主会话，点击查看";
                v.Count.Text = paused ? "已暂停" : n + " 运行中";
                v.Count.Foreground = B(!paused && n > 0 ? Green : "#E2E2E5");
                v.Context.Text = fraction < 0 ? "—" : (fraction * 100).ToString("0") + "%";
                v.Arc.Stroke = v.Context.Foreground = B(fraction < 0 ? Muted : fraction >= .9 ? "#EF5055" : fraction >= .75 ? "#FFA323" : Text2);
                v.Arc.Data = null;
                if (fraction > 0)
                {
                    double sweep = Math.Min(.99999, fraction) * Math.PI * 2;
                    var fig = new PathFigure { StartPoint = new Point(8, 2), IsClosed = false };
                    fig.Segments.Add(new ArcSegment(new Point(8 + 6 * Math.Sin(sweep), 8 - 6 * Math.Cos(sweep)), new Size(6, 6), 0,
                        sweep > Math.PI, SweepDirection.Clockwise, true));
                    v.Arc.Data = new PathGeometry(new[] { fig });
                }
                double speed = StepAverage(last);
                v.Speed.Text = speed >= 0 ? SpeedValue(speed).Replace(" tok/s", " t/s") : "— t/s";
                v.Speed.Foreground = B(speed < 0 ? Muted : rawSignal != null && (rawSignal.SlowText || rawSignal.SlowReasoning) ? Warm : Text2);
                bool useResponse = timing != null && timing.Response.HasValue && !timing.Text.HasValue;
                bool useText = timing != null && timing.Text.HasValue;
                v.First.Text = useText ? timing.TextValue : useResponse ? timing.ResponseText : FirstDisplay(last);
                v.First.ToolTip = useText ? "本机首字" : useResponse ? timing.ResponseLabel : last == null ? null : last.FirstNote;
                double dispFirstVal = useText ? timing.Text.Value : useResponse ? timing.Response.Value : 0;
                v.First.Foreground = B(dispFirstVal > 10 ? "#FFAB2A" : dispFirstVal > 0 ? Text2 : Muted);
                PaintSignal(v, last, shownSignal, sigPrefix, sigOverrideTip);
                v.Extra[0].Text = last == null ? "—" : Cache(last.Cached, last.Input);
                v.Extra[0].Foreground = B(last == null || last.Input == 0 ? Muted : last.Cached >= .8 * last.Input ? Green : Text2);
                v.Extra[1].Text = speedMean;
                v.Extra[2].Text = last == null ? "—" : First(last.Seconds);
                v.Extra[3].Text = last == null ? "—" : Cost(new[] { last });
                v.Extra[4].Text = volume;
                v.Row.ToolTip = data.Error ?? (caption + "   " + time + "\n" + String.Join(" · ", slotOrder.Select(i => SlotNames[i])) +
                    (last == null ? "" : "\n" + last.Model + "    输入 " + last.Input.ToString("N0") + "    缓存 " + last.Cached.ToString("N0") + "    输出 " + last.Output.ToString("N0")) +
                    "\n本步均速含等待时间，悬停在速度上查看详情。\n点击展开或收起，右键查看更多操作");
            }
        }
    }
}
