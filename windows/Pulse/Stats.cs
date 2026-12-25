using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulse
{
    internal partial class PanelApp
    {
        const string StatInk = "#F5F5FA", StatMuted = "#B5B5C0", StatBlue = "#438BFF", StatGreen = "#1CBA69";
        DateTime customStart = DateTime.Today.AddDays(-6), customEnd = DateTime.Today;

        static string StatRatio(long part, long total)
        {
            return total > 0 ? (100.0 * part / total).ToString("0.#") + "%" : "暂无";
        }

        static string StatTime(double seconds)
        {
            if (seconds <= 0) return "暂无";
            return seconds < 1 ? Math.Ceiling(seconds * 1000) + " ms" : seconds.ToString("0.0") + " s";
        }

        static DockPanel StatTitle(string title, string note)
        {
            var row = new DockPanel { Margin = new Thickness(6, 6, 6, 9) };
            var right = T(note, StatMuted, 14); right.MaxWidth = 445; right.ToolTip = note;
            DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);
            var left = T(title, StatInk, 17, true); left.ToolTip = title; row.Children.Add(left);
            return row;
        }

        static StackPanel StatPair(string label, string value, string color = StatInk, bool valueTip = true)
        {
            var cell = new StackPanel { Margin = new Thickness(6, 4, 5, 8) };
            cell.Children.Add(T(label, StatMuted, 15));
            var numeric = T(value, color, 23, true);
            cell.Children.Add(new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 0),
                Child = numeric,
                ToolTip = valueTip ? value : null
            });
            return cell;
        }

        void StatNote(string note)
        {
            var line = T(note, StatMuted, 13);
            line.Margin = new Thickness(6, 8, 6, 4); line.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(line);
        }

        static Border Surface(UIElement content, double inset = 11)
        {
            return new Border
            {
                Background = B("#1C1C21"),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(inset),
                Margin = new Thickness(1, 0, 5, 10),
                Child = content
            };
        }

        static Grid Fractions(double total, double[] portions, string[] colors)
        {
            var track = new Grid { Height = 8, Margin = new Thickness(6, 7, 6, 9), ClipToBounds = true };
            double remaining = Math.Max(0, total);
            for (int i = 0; i < portions.Length; i++)
            {
                double value = Math.Max(0, Math.Min(portions[i], remaining)); remaining -= value;
                if (value == 0) continue;
                int col = track.ColumnDefinitions.Count;
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(value, GridUnitType.Star) });
                var marker = new Border { Background = B(colors[i]) };
                Grid.SetColumn(marker, col); track.Children.Add(marker);
            }
            if (remaining > 0 || track.ColumnDefinitions.Count == 0)
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, remaining), GridUnitType.Star) });
            track.Background = B("#303037");
            return track;
        }

        Border ProtocolCard(StepProtocolInfo p)
        {
            var content = new StackPanel();
            var last = data.Calls.LastOrDefault();
            var top = new DockPanel { Margin = new Thickness(6, 2, 6, 4) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Choice("盲测 / 协议验真 ›", false, () => OpenView(3)));
            if (HasRichLocalDiagnostics())
                actions.Children.Add(Choice("提醒明细 ›", false, ShowAlertHistory));
            DockPanel.SetDock(actions, Dock.Right);
            top.Children.Add(actions);

            string stepTag = last == null ? "" : "#" + data.Calls.Length;
            string headTitle = (stepTag == "" ? "客户端健康取证" : ("步骤 " + stepTag)) + "   ·   " +
                (p == null ? "等待记录" : p.ExplainHeadlineBadge);
            string headColor = p == null ? Muted : p.ColorHex;
            top.Children.Add(T(headTitle, headColor, 15.5, true));
            content.Children.Add(top);

            string summaryLine = p == null ? "等待本地会话首条用量记录。" : p.ExplainHeadlineConclusion;
            var details = T(summaryLine, p != null && p.HasAlert ? Ink : Text2, 13, p != null && p.Level >= 2);
            details.TextWrapping = TextWrapping.Wrap;
            details.LineHeight = 19;
            details.Margin = new Thickness(6, 1, 6, 4);
            content.Children.Add(details);

            if (last != null && p != null)
            {
                var m = new StepMeasurements(last);
                string sourceMode = p.CustomProvider ? ("第三方反代 (" + p.Provider + ")") : "官方直连";
                string plan = LocalPlan(last);
                string tier = TierSummary(last, p);
                string cipher = "思考 " + last.Reasoning.ToString("N0") + " tok · 密文 " + StepProtocolInfo.FormatBytesShort(last.EncryptedReasoningBytes);
                string setup = JoinFields(sourceMode, plan, tier, cipher);
                if (setup != "")
                    content.Children.Add(ExplainRow("取证摘要", InlineSegments(setup, Text2)));

                string parts = JoinFields(
                    m.ReasoningRate.HasValue ? ("本机思考 " + SpeedValue(m.ReasoningRate.Value)) : "",
                    m.TextRate.HasValue ? ("本机正文 " + SpeedValue(m.TextRate.Value)) : "",
                    m.Response.HasValue ? ("本机首响 " + m.ResponseText) : "",
                    m.Text.HasValue ? ("本机首字 " + m.TextValue) : "");
                if (parts != "")
                    content.Children.Add(ExplainRow("分段计时", InlineSegments(parts, Text2)));
            }

            if (p != null && p.HasAlert)
            {
                var chips = p.BuildFocusHighlights();
                if (chips.Count > 0)
                {
                    var chipRow = new WrapPanel { Margin = new Thickness(6, 0, 6, 4) };
                    foreach (var kv in chips)
                    {
                        var tb = new TextBlock { FontSize = 12 };
                        tb.Inlines.Add(new System.Windows.Documents.Run(kv.Key + "：") { Foreground = B(p.ColorHex), FontWeight = FontWeights.SemiBold });
                        tb.Inlines.Add(new System.Windows.Documents.Run(" " + kv.Value) { Foreground = B(Ink) });
                        chipRow.Children.Add(new Border
                        {
                            Background = B(p.Level == 3 ? "#341722" : p.Level == 2 ? "#311F13" : "#2C2515"),
                            BorderBrush = B(p.Level == 3 ? "#7D283D" : p.Level == 2 ? "#75441D" : "#665220"),
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(6),
                            Padding = new Thickness(8, 2, 8, 2),
                            Margin = new Thickness(0, 2, 6, 2),
                            Child = tb
                        });
                    }
                    content.Children.Add(chipRow);
                }
            }

            int count = 0;
            var diagArr = GetLocalDiagnostics();
            for (int i = data.Calls.Length - 1; i >= 0 && count < 3; i--)
            {
                var signal = i < diagArr.Length ? diagArr[i] : null;
                if (signal == null || !signal.HasAlert) continue;
                if (++count == 1) content.Children.Add(new Border { Height = 1, Background = B("#2D2F37"), Margin = new Thickness(6, 5, 6, 4) });
                var call = data.Calls[i];
                var row = new DockPanel { Margin = new Thickness(6, 2, 6, 2), ToolTip = signal.FormatTooltip() };
                var right = T(CallTime(call.Time), Muted, 12); DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);
                string tag = signal.ShortTag;
                string rowDesc = signal.CapsuleText
                    + (signal.ReasoningTokPerSec > 0 ? " · 思考 " + SpeedValue(signal.ReasoningTokPerSec.Value) : "")
                    + (signal.StreamTokPerSec > 0 ? " · 正文 " + SpeedValue(signal.StreamTokPerSec.Value) : "")
                    + (signal.CacheHitPct.HasValue ? " · 缓存 " + signal.CacheHitPct.Value.ToString("0.#") + "%" : "");
                row.Children.Add(T("#" + (i + 1) + "  " + (tag.Length > 0 ? "[" + tag + "] " : "") + rowDesc, signal.ColorHex, 12.5, false));
                content.Children.Add(row);
            }
            var card = Surface(content, 10);
            card.ToolTip = p == null ? null : p.FormatTooltip();
            return card;
        }

        void RealTime()
        {
            var calls = data.Calls;
            var last = calls.LastOrDefault();
            var signal = CurrentSignal(last);
            if (last == null)
            {
                StatNote(data.Error ?? "等待本次会话的用量记录");
                return;
            }
            var metrics = new UniformGrid { Rows = 1, Columns = 4 };
            var speedCard = Surface(StatPair("本步均速", SpeedValue(StepAverage(last)), last.Seconds > 0 ? StatInk : Muted, false));
            AttachSpeedTip(speedCard, () => StepSpeedTip(last));
            metrics.Children.Add(speedCard);
            var timing = new StepMeasurements(last);
            string firstTitle = timing.Response.HasValue ? timing.ResponseLabel : timing.Text.HasValue ? "本机首字" : "首字延迟";
            string firstVal = timing.Response.HasValue ? timing.ResponseText : timing.Text.HasValue ? timing.TextValue : FirstDisplay(last);
            var firstCard = Surface(StatPair(firstTitle, firstVal, firstVal != Dash && firstVal != "工具" ? StatInk : StatMuted));
            firstCard.ToolTip = timing.Response.HasValue ? "根据本机请求派发与首个响应事件估算，包含网络与排队等待。" : last.FirstNote;
            metrics.Children.Add(firstCard);
            metrics.Children.Add(Surface(StatPair("会话均速", SpeedValue(WeightedSpeed(calls)), StatGreen)));
            var stepCostCard = Surface(StatPair("本步费用", Cost(new[] { last })));
            stepCostCard.ToolTip = CallCostSummary(last) + "\n按 OpenAI 官网 API 价格折算等值消耗（可在控制中心自定义覆盖）。";
            metrics.Children.Add(stepCostCard);
            body.Children.Add(metrics);

            if (signal != null && (StepHealth(signal) > 0 || HasLocalMetadata(last) || data.CustomProvider))
                body.Children.Add(ProtocolCard(signal));

            var context = new StackPanel();
            string fill = data.ContextLimit > 0 ? Count(last.Input) + " / " + Count(data.ContextLimit) + " (" + StatRatio(last.Input, data.ContextLimit) + ")" :
                Count(last.Input) + " 输入 · 上限未知";
            context.Children.Add(StatTitle("上下文窗口", fill));
            if (data.ContextLimit > 0) context.Children.Add(Fractions(data.ContextLimit, new double[] { last.Cached, last.Input - last.Cached },
                new[] { StatBlue, "#F57926" }));
            var rows = new UniformGrid { Columns = 4, Rows = 1 };
            rows.Children.Add(StatPair("缓存输入", last.Cached.ToString("N0"), StatBlue));
            rows.Children.Add(StatPair("新输入", (last.Input - last.Cached).ToString("N0"), "#FA8A3F"));
            rows.Children.Add(StatPair("思考", last.Reasoning.ToString("N0"), Good));
            rows.Children.Add(StatPair("正文与工具", (last.Output - last.Reasoning).ToString("N0"), "#30B5D4"));
            context.Children.Add(rows);
            var details = Surface(context); details.ToolTip = "上下文按最近一次输入量估算，比例以日志中的上下文上限为准。";
            body.Children.Add(details);

            int start = Math.Max(0, calls.Length - 40);
            var recent = calls.Skip(start).ToArray();
            var panel = new StackPanel();
            panel.Children.Add(StatTitle("输出速度", recent.Length + " 次调用 · 计时含等待"));
            panel.Children.Add(Chart(recent.Select(c => c.Seconds > 0 ? StepAverage(c) : Double.NaN).ToArray(),
                recent.Select((c, i) => "#" + (start + i + 1) + "  " + CallTime(c.Time)).ToArray(), v => SpeedValue(v), 145));
            body.Children.Add(Surface(panel));

            var current = new StackPanel();
            current.Children.Add(StatTitle(data.Active ? "当前会话 · 运行中" : "当前会话 · 最近调用", last.Model + "   " + CallTime(last.Time, true)));
            var actions = new UniformGrid { Rows = 1, Columns = 4 };
            actions.Children.Add(StatPair("执行步数", calls.Length.ToString("N0")));
            actions.Children.Add(StatPair("本步总耗时", First(last.Seconds)));
            actions.Children.Add(StatPair("本步缓存率", Cache(last.Cached, last.Input), StatGreen));
            actions.Children.Add(StatPair("会话费用", Cost(calls)));
            current.Children.Add(actions);
            body.Children.Add(Surface(current));
            StatNote("取最近有用量的调用，速度含等待时间。" + (last.FirstNote ?? "首字依据首条助手消息的开始时间估算。"));
        }

        static int[] Ticks(int count)
        {
            return Enumerable.Range(0, Math.Min(4, count)).Select(i => (int)Math.Round(i * (count - 1.0) / Math.Max(1, Math.Min(4, count) - 1))).ToArray();
        }

        static FrameworkElement Chart(double[] values, string[] labels, Func<double, string> fmt, double height, double[] fit = null)
        {
            var panel = new StackPanel();
            var points = Enumerable.Range(0, values.Length).Where(i => !Double.IsNaN(values[i]) && !Double.IsInfinity(values[i])).ToArray();
            if (points.Length == 0)
            {
                var missing = T("没有可用的观测数据", Muted, 15);
                missing.Margin = new Thickness(0, 19, 0, 24); missing.HorizontalAlignment = HorizontalAlignment.Center;
                panel.Children.Add(missing); return panel;
            }
            int peak = points.OrderByDescending(i => values[i]).First();
            double max = Math.Max(0.000000001, values[peak]);
            var label = T("峰值  " + labels[peak] + "  ·  " + fmt(values[peak]), StatInk, 14, true);
            var head = new Border
            {
                Background = B("#243149"),
                HorizontalAlignment = HorizontalAlignment.Center,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 5, 9, 5),
                Child = label
            };
            panel.Children.Add(head);
            var plot = new Canvas { Height = height, Margin = new Thickness(7, 9, 7, 2), Background = B(Clear), ClipToBounds = true };
            panel.Children.Add(plot);
            var times = new Grid { Height = 22, Margin = new Thickness(6, 0, 6, 2) };
            var ticks = Ticks(values.Length);
            for (int i = 0; i < ticks.Length; i++)
            {
                var text = T(labels[ticks[i]], Muted, 12); times.ColumnDefinitions.Add(new ColumnDefinition());
                text.HorizontalAlignment = ticks.Length == 1 ? HorizontalAlignment.Center : i == 0 ? HorizontalAlignment.Left : i == ticks.Length - 1 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
                Grid.SetColumn(text, i); times.Children.Add(text);
            }
            panel.Children.Add(times);
            var guide = new Border { Width = 1, Background = B("#5FA3FF"), Height = height, Visibility = Visibility.Collapsed };
            var dot = new Ellipse { Width = 8, Height = 8, Fill = B(StatBlue), Stroke = B(Ink), StrokeThickness = 1.5, Visibility = Visibility.Collapsed };
            Func<int, double> x = i => values.Length == 1 ? plot.ActualWidth / 2 : 4 + Math.Max(0, plot.ActualWidth - 8) * i / (values.Length - 1);
            Func<double, double> y = val => height - 6 - Math.Min(1, Math.Max(0, val / max)) * (height - 14);
            plot.SizeChanged += delegate
            {
                plot.Children.Clear();
                if (plot.ActualWidth <= 0) return;
                for (int i = 0; i <= 3; i++) plot.Children.Add(new Line
                {
                    X1 = 0,
                    X2 = plot.ActualWidth,
                    Y1 = y(max * i / 3),
                    Y2 = y(max * i / 3),
                    Stroke = B("#393A44"),
                    StrokeDashArray = new DoubleCollection { 3, 4 }
                });
                var line = new StreamGeometry();
                var area = new StreamGeometry();
                using (var stroke = line.Open())
                using (var fill = area.Open())
                {
                    int last = -2;
                    foreach (int i in points)
                    {
                        var pt = new Point(x(i), y(values[i]));
                        if (last != i - 1)
                        {
                            if (last >= 0) fill.LineTo(new Point(x(last), height - 6), false, false);
                            stroke.BeginFigure(pt, false, false);
                            fill.BeginFigure(new Point(pt.X, height - 6), true, true);
                        }
                        else stroke.LineTo(pt, true, false);
                        fill.LineTo(pt, false, false);
                        last = i;
                    }
                    fill.LineTo(new Point(x(last), height - 6), false, false);
                }
                area.Freeze(); line.Freeze();
                if (fit == null) plot.Children.Add(new Path { Data = area, Fill = new LinearGradientBrush(Color.FromArgb(93, 58, 133, 255), Color.FromArgb(4, 58, 133, 255), 90) });
                if (fit == null) plot.Children.Add(new Path { Data = line, Stroke = B(StatBlue), StrokeThickness = 2.6, StrokeLineJoin = PenLineJoin.Round });
                if (fit != null)
                {
                    var curve = new Polyline { Stroke = B(StatBlue), StrokeThickness = 2.6, StrokeLineJoin = PenLineJoin.Round };
                    foreach (int i in points) if (!Double.IsNaN(fit[i])) curve.Points.Add(new Point(x(i), y(fit[i])));
                    plot.Children.Add(curve);
                }
                if (points.Length < 110 || fit != null)
                {
                    foreach (int i in points)
                    {
                        var spot = new Ellipse { Width = 5, Height = 5, Fill = B(fit == null ? StatBlue : "#7197CB") };
                        Canvas.SetLeft(spot, x(i) - 2.5); Canvas.SetTop(spot, y(values[i]) - 2.5); plot.Children.Add(spot);
                    }
                }
                plot.Children.Add(guide); plot.Children.Add(dot);
            };
            plot.MouseMove += (s, e) =>
            {
                int i = (int)Math.Max(0, Math.Min(values.Length - 1, Math.Round((e.GetPosition(plot).X - 4) * (values.Length - 1) / Math.Max(1, plot.ActualWidth - 8))));
                Canvas.SetLeft(guide, x(i)); guide.Visibility = Visibility.Visible;
                bool valid = !Double.IsNaN(values[i]);
                label.Text = labels[i] + "  ·  " + (valid ? fmt(values[i]) : Dash) + (valid && fit != null ? "   拟合 " + fmt(fit[i]) : "");
                dot.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
                if (valid) { Canvas.SetLeft(dot, x(i) - 4); Canvas.SetTop(dot, y(values[i]) - 4); }
            };
            plot.MouseLeave += delegate { guide.Visibility = dot.Visibility = Visibility.Collapsed; label.Text = "峰值  " + labels[peak] + "  ·  " + fmt(values[peak]); };
            return panel;
        }

        static double[] Smooth(double[] values)
        {
            int window = Math.Max(3, (int)Math.Ceiling(.22 * values.Length));
            var fit = new double[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                if (Double.IsNaN(values[i])) { fit[i] = Double.NaN; continue; }
                double sw = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
                for (int j = Math.Max(0, i - window); j < Math.Min(values.Length, i + window + 1); j++)
                {
                    if (Double.IsNaN(values[j])) continue;
                    double x = j - i, t = Math.Abs(x) / window;
                    double u = 1 - t * t * t, weight = u * u * u;
                    sw += weight; sx += weight * x; sy += weight * values[j]; sxx += weight * x * x; sxy += weight * x * values[j];
                }
                double d = sw * sxx - sx * sx;
                fit[i] = d < 1e-9 ? values[i] : Math.Max(0, (sxx * sy - sx * sxy) / d);
            }
            return fit;
        }

        static string TrendValue(int metric, double value)
        {
            if (metric == 2) return SpeedValue(value);
            if (metric == 3) return First(value);
            if (metric == 4) return Money((decimal)value);
            if (metric == 5) return value.ToString("0.#") + "%";
            return Count((long)value);
        }

        void Trend(List<DetailRow> items, bool fitting)
        {
            var block = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(6, 1, 6, 7) };
            var metric = fitting ? new[] { 2, 3, 5, 4 }[fitMetric] : trendMetric;
            var controls = Segments(fitting ? new[] { "速度", "首字", "缓存", "费用" } : new[] { "总 Token", "上下文", "速度", "首字", "费用" },
                fitting ? fitMetric : trendMetric, k => { if (fitting) fitMetric = k; else trendMetric = k; Draw(); });
            DockPanel.SetDock(controls, Dock.Right); head.Children.Add(controls);
            var selected = fitting && items.Count > 300 ? items.Skip(items.Count - 300).ToList() : items;
            head.Children.Add(T(fitting ? "趋势拟合  ·  最近 " + selected.Count + " 步" : "会话走势  ·  " + items.Count + " 步", Ink, 17, true));
            block.Children.Add(head);
            long sum = 0; decimal? cost = 0;
            var values = selected.Select(r =>
            {
                switch (metric)
                {
                    case 1: return (double)r.Input;
                    case 2: return r.Speed >= 0 ? r.Speed : Double.NaN;
                    case 3: return r.First > 0 ? r.First : Double.NaN;
                    case 4: cost = fitting ? r.Price : cost + r.Price; return cost.HasValue ? (double)cost.Value : Double.NaN;
                    case 5: return r.Ratio >= 0 ? r.Ratio : Double.NaN;
                    default: sum += r.Input + r.Output; return (double)sum;
                }
            }).ToArray();
            var labels = selected.Select(r => "#" + r.Number + "  " + CallTime(r.Time)).ToArray();
            block.Children.Add(Chart(values, labels, v => TrendValue(metric, v), 137, fitting ? Smooth(values) : null));
            if (fitting) block.Children.Add(T("  圆点为观测值，蓝线为局部加权回归拟合。缺失值不参与计算。", Muted, 12));
            body.Children.Add(Surface(block));
        }

        bool allHistory, historyLoading;
        Snapshot historyData;
        DateTime historyAsOf;
        int rankingScope, rankLimit = 25;
        string projectFilter, modelFilter, historyError;
        readonly Dictionary<string, Session> historySessions = new Dictionary<string, Session>(StringComparer.OrdinalIgnoreCase);
        List<DetailRow> historyRows;

        List<DetailRow> UsageRows(Call[] calls)
        {
            var turns = new Dictionary<string, int>();
            return calls.Select((c, i) =>
            {
                string key = String.IsNullOrEmpty(c.Turn) ? "step/" + i : "turn/" + c.ThreadId + "/" + c.Turn;
                int n;
                if (!turns.TryGetValue(key, out n)) turns[key] = n = turns.Count + 1;
                return Compose(new[] { c }, i + 1, n);
            }).ToList();
        }

        void SetHistoryData(Snapshot snapshot)
        {
            historyData = snapshot; historyAsOf = DateTime.Now;
            historySessions.Clear();
            foreach (var s in snapshot.Sessions) if (!String.IsNullOrEmpty(s.Id)) historySessions[s.Id] = s;
            historyRows = UsageRows(snapshot.Calls);
            historyError = snapshot.Error;
        }

        async void RefreshHistory()
        {
            if (historyLoading || closed) return;
            historyLoading = true; historyError = null;
            Draw();
            try
            {
                var snapshot = await System.Threading.Tasks.Task.Run(() => new Reader().ReadAllHistory());
                if (!closed) SetHistoryData(snapshot);
            }
            catch (Exception) { historyError = "读取本机历史记录失败。请重试。"; }
            finally { historyLoading = false; }
            if (!closed && page == 1 && allHistory)
            {
                if (ViewEditing) deferredView = true;
                else Draw();
            }
        }

        void ClearUsageFilters()
        {
            rankingScope = 0; rankLimit = 25; projectFilter = null; modelFilter = null;
        }

        Session HistoricSession(DetailRow r)
        {
            Session found;
            return historySessions.TryGetValue(r.Calls[0].ThreadId ?? "", out found) ? found : null;
        }

        string ProjectGroup(DetailRow r)
        {
            var s = HistoricSession(r);
            return s == null ? "" : s.ProjectKey ?? "";
        }

        static string ProjectLabel(Session s)
        {
            return s == null || String.IsNullOrWhiteSpace(s.Project) ? "未记录项目" : s.Project;
        }

        UIElement HistoryControls()
        {
            var line = new DockPanel { Margin = new Thickness(0, 0, 5, 8) };
            if (allHistory)
            {
                var refresh = Btn(Caption("refresh-cw", historyLoading ? "读取中…" : "刷新统计", Text2, 14), RefreshHistory, SelectSurface);
                refresh.IsEnabled = !historyLoading;
                DockPanel.SetDock(refresh, Dock.Right); line.Children.Add(refresh);
            }
            var tabs = Segments(new[] { "当前会话", "本机全部会话" }, allHistory ? 1 : 0, selected =>
            {
                allHistory = selected == 1; ClearUsageFilters(); scroller.ScrollToHome();
                if (allHistory && historyData == null && !historyLoading) RefreshHistory(); else Draw();
            }, 15);
            DockPanel.SetDock(tabs, Dock.Left); line.Children.Add(tabs);
            string status = allHistory && historyData != null ? "更新于 " + historyAsOf.ToString("MM-dd HH:mm:ss") : "";
            if (allHistory && (projectFilter != null || modelFilter != null))
            {
                var session = historySessions.Values.FirstOrDefault(s => String.Equals(s.ProjectKey ?? "", projectFilter, StringComparison.OrdinalIgnoreCase));
                string filter = (projectFilter == null ? "" : ProjectLabel(session)) + (modelFilter == null ? "" : "  " + modelFilter);
                var clear = Choice(filter.Trim() + "  ×", true, () => { ClearUsageFilters(); ResetRows(); });
                clear.ToolTip = "清除项目与模型筛选"; clear.Margin = new Thickness(8, 0, 6, 0); clear.HorizontalAlignment = HorizontalAlignment.Left;
                line.Children.Add(clear);
            }
            else
            {
                var stamp = T(status, Muted, 13); stamp.Margin = new Thickness(12, 0, 8, 0); line.Children.Add(stamp);
            }
            return line;
        }

        void Rankings(List<DetailRow> items, bool controls)
        {
            var sum = items.Sum(r => r.Input + r.Output);
            var title = new DockPanel { Margin = new Thickness(5, 0, 7, 8) };
            if (controls)
            {
                var selector = Segments(new[] { "Token", "费用", "均速", "调用" }, rankOrder, k => { rankOrder = k; Draw(); });
                DockPanel.SetDock(selector, Dock.Right); title.Children.Add(selector);
            }
            int scope = controls && allHistory ? rankingScope : 0;
            if (controls && allHistory) title.Children.Add(Segments(new[] { "模型排行", "项目排行", "会话排行" }, scope,
                i => { rankingScope = i; rankLimit = 25; Draw(); }));
            else title.Children.Add(T((controls ? "模型排行" : "模型总览") + "    " + items.Count + " 次 · " + Count(sum) + " tokens", StatInk, 17, true));
            var stack = new StackPanel();
            stack.Children.Add(title);
            var groups = items.GroupBy(r => scope == 0 ? r.Model : scope == 1 ? ProjectGroup(r) : r.Calls[0].ThreadId)
                .Select(g => new { key = g.Key, session = HistoricSession(g.First()), row = Compose(g.SelectMany(r => r.Calls).ToArray(), 0, 0) })
                .OrderByDescending(g => !controls || rankOrder == 0 ? g.row.Input + g.row.Output :
                    rankOrder == 1 ? (double)(g.row.Price ?? -1m) : rankOrder == 2 ? g.row.Speed : g.row.Calls.Length).ToArray();
            int cap = controls && allHistory ? rankLimit : groups.Length;
            foreach (var group in groups.Take(cap))
            {
                var r = group.row;
                string caption = scope == 0 ? r.Model : scope == 1 ? ProjectLabel(group.session) :
                    group.session == null ? "未命名会话" : SessionCaption(group.session);
                var card = new StackPanel { Margin = new Thickness(0, 4, 0, 7), Background = B(Clear) };
                card.Children.Add(StatTitle(caption, Cache(r.Input + r.Output, sum) + "    " + Count(r.Input + r.Output) + "    " + Money(r.Price)));
                card.Children.Add(Fractions(sum, new double[] { r.Input - r.Cached, r.Cached, r.Reasoning, r.Other }, new[] { "#FF751D", StatBlue, StatGreen, "#18ACCB" }));
                var breakdown = new UniformGrid { Columns = 5, Rows = 1, Margin = new Thickness(6, 1, 6, 5) };
                string[] names = { "新输入", "缓存", "思考", "其余输出", "调用" };
                string[] colors = { "#FF9137", "#72A6FF", "#43D38D", "#3ACBDD", Text2 };
                string[] parts = { Count(r.Input - r.Cached), Count(r.Cached), Count(r.Reasoning), Count(r.Other), r.Calls.Length.ToString("N0") };
                for (int i = 0; i < 5; i++) breakdown.Children.Add(T(names[i] + "  " + parts[i], colors[i], 14, true));
                card.Children.Add(breakdown);
                var note = T("均速  " + SpeedValue(r.Speed) + "      首字  " + First(r.First) + "      缓存  " + Cache(r.Cached, r.Input), Muted, 13);
                note.Margin = new Thickness(6, 0, 6, 2); card.Children.Add(note);
                card.Cursor = System.Windows.Input.Cursors.Hand;
                card.ToolTip = scope == 2 ? "打开会话明细" : controls && allHistory ? "筛选相关会话" : "查看 " + r.Model + " 的调用明细";
                string chosen = group.key;
                card.MouseLeftButtonUp += delegate
                {
                    if (controls && allHistory)
                    {
                        if (scope == 2) { mode = 1; SelectSession(chosen); OpenView(2); return; }
                        if (scope == 0) modelFilter = chosen; else projectFilter = chosen;
                        rankingScope = 2; rankLimit = 25; ResetRows(); return;
                    }
                    if (controls) ResetSessionViews();
                    viewSession = data.Id; models.Clear(); models.Add(chosen); page = 2; mode = 1; ResetRows();
                };
                card.MouseEnter += delegate { card.Background = B("#232F43"); };
                card.MouseLeave += delegate { card.Background = B(Clear); };
                stack.Children.Add(card);
            }
            if (groups.Length > cap) stack.Children.Add(Choice("加载更多 · 还剩 " + (groups.Length - cap) + " 条", true, () => { rankLimit += 25; Draw(); }));
            body.Children.Add(Surface(stack));
        }

        void DetailSummary(List<DetailRow> selected)
        {
            Trend(selected, false);
            Trend(selected, true);
            Rankings(selected, false);
        }

        void ChooseDates(FrameworkElement anchor)
        {
            var box = new StackPanel { Margin = new Thickness(8) };
            var begin = new DatePicker { SelectedDate = customStart, Margin = new Thickness(0, 4, 0, 7) };
            var end = new DatePicker { SelectedDate = customEnd, Margin = new Thickness(0, 4, 0, 7) };
            box.Children.Add(T("开始日期", Text2)); box.Children.Add(begin);
            box.Children.Add(T("结束日期", Text2)); box.Children.Add(end);
            var error = T("", Bad, 13);
            box.Children.Add(error);
            box.Children.Add(Choice("应用日期", true, () =>
            {
                if (!begin.SelectedDate.HasValue || !end.SelectedDate.HasValue || begin.SelectedDate > end.SelectedDate)
                {
                    error.Text = "请选择有效的起止日期"; return;
                }
                customStart = begin.SelectedDate.Value.Date; customEnd = end.SelectedDate.Value.Date;
                usagePeriod = 6; detailPopup.IsOpen = false; ResetRows();
            }));
            Pop(anchor, box);
        }

        sealed class UsageBucket
        {
            internal long Fresh, Cached, Output;
            internal int Steps;
            internal long Total { get { return Fresh + Cached + Output; } }
            internal UsageBucket(IEnumerable<Call> calls)
            {
                foreach (var c in calls) { Fresh += c.Input - c.Cached; Cached += c.Cached; Output += c.Output; Steps++; }
            }
            internal string Info(string date)
            {
                if (Steps == 0) return date + "   ·   无调用记录";
                return date + "   ·   " + Steps.ToString("N0") + " 次   ·   " + Total.ToString("N0") + " tokens" +
                    "   ·   新输入 " + Fresh.ToString("N0") + "   缓存 " + Cached.ToString("N0") + "   输出 " + Output.ToString("N0");
            }
        }

        static FrameworkElement Heatmap(Call[] calls, DateTime first, DateTime last, TextBlock hover)
        {
            int weekday = ((int)first.DayOfWeek + 6) % 7, days = (last - first).Days + 1;
            int columns = (days + weekday + 6) / 7;
            var totals = calls.GroupBy(c => c.Time.Date).ToDictionary(g => g.Key, g => new UsageBucket(g));
            var empty = new UsageBucket(new Call[0]);
            long peak = Math.Max(1, totals.Values.Select(v => v.Total).DefaultIfEmpty(0).Max());
            var colors = new[] { "#303038", "#223B63", "#275695", "#2F73C8", "#438BFF", "#89B8FF" };
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, columns * 14, 98));
                for (int i = 0; i < days; i++)
                {
                    UsageBucket value;
                    int shade = totals.TryGetValue(first.AddDays(i), out value) && value.Total > 0 ?
                        (int)Math.Ceiling(5 * Math.Sqrt((double)value.Total / peak)) : 0;
                    dc.DrawRoundedRectangle(B(colors[shade]), null, new Rect((i + weekday) / 7 * 14 + 1, (i + weekday) % 7 * 14 + 1, 12, 12), 2, 2);
                }
            }
            group.Freeze();
            var picture = new Image
            {
                Source = new DrawingImage(group),
                Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 98
            };
            string hint = hover.Text;
            picture.MouseMove += (s, e) =>
            {
                if (picture.ActualWidth <= 0 || picture.ActualHeight <= 0) return;
                var pt = e.GetPosition(picture);
                int day = 7 * (int)(pt.X / picture.ActualWidth * columns) + (int)(pt.Y / picture.ActualHeight * 7) - weekday;
                if (day < 0 || day >= days) { hover.Text = hint; return; }
                var date = first.AddDays(day);
                UsageBucket value;
                hover.Text = (totals.TryGetValue(date, out value) ? value : empty).Info(date.ToString("yyyy-MM-dd ddd"));
            };
            picture.MouseLeave += delegate { hover.Text = hint; };
            var grid = new DockPanel { Margin = new Thickness(6, 0, 6, 4) };
            var labels = new UniformGrid { Columns = 1, Rows = 7, Width = 25 };
            foreach (char c in "一二三四五六日") labels.Children.Add(T(c.ToString(), Muted, 11));
            DockPanel.SetDock(labels, Dock.Left); grid.Children.Add(labels); grid.Children.Add(picture);
            return grid;
        }

        void CalendarUsage(Call[] timed, DateTime begin, DateTime end)
        {
            var panel = new StackPanel();
            var firstMonth = new DateTime(begin.Year, begin.Month, 1);
            var lastMonth = new DateTime(end.Year, end.Month, 1);
            var cursor = lastMonth;
            Action render = null;
            render = () =>
            {
                panel.Children.Clear();
                int n = Math.Min(12, 1 + (cursor.Year - firstMonth.Year) * 12 + cursor.Month - firstMonth.Month);
                var month = cursor.AddMonths(1 - n);
                var first = month == firstMonth ? begin : month;
                var last = cursor == lastMonth ? end : cursor.AddMonths(1).AddDays(-1);
                var slice = timed.Where(c => c.Time.Date >= first && c.Time.Date <= last).ToArray();
                var title = new DockPanel { Margin = new Thickness(6, 1, 6, 8) };
                if (firstMonth < month || cursor < lastMonth)
                {
                    var nav = new StackPanel { Orientation = Orientation.Horizontal };
                    if (firstMonth < month) nav.Children.Add(Choice("‹ 更早", false, () => { cursor = cursor.AddMonths(-12); render(); }));
                    if (cursor < lastMonth) nav.Children.Add(Choice("更近 ›", false, () => { cursor = cursor.AddMonths(12); render(); }));
                    DockPanel.SetDock(nav, Dock.Right); title.Children.Add(nav);
                }
                title.Children.Add(T("每日用量    " + first.ToString("yyyy-MM-dd") + "  –  " + last.ToString("yyyy-MM-dd"), Ink, 16, true));
                panel.Children.Add(title);
                var hover = T("悬停查看每日或每月明细   ·   颜色越浅，用量越高   ·   灰色为无记录", Muted, 13);
                panel.Children.Add(Heatmap(slice, first, last, hover));
                panel.Children.Add(new Viewbox
                {
                    Height = 24,
                    StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(6, 0, 6, 0),
                    Child = hover
                });
                var months = slice.GroupBy(c => new DateTime(c.Time.Year, c.Time.Month, 1)).ToDictionary(g => g.Key, g => new UsageBucket(g));
                long peak = Math.Max(1, months.Values.Select(v => v.Total).DefaultIfEmpty(0).Max());
                var heading = new DockPanel { Margin = new Thickness(6, 9, 6, 6) };
                var legend = new StackPanel { Orientation = Orientation.Horizontal };
                legend.Children.Add(T("● 新输入    ", "#FF9137", 13));
                legend.Children.Add(T("● 缓存读取    ", "#72A6FF", 13));
                legend.Children.Add(T("● 输出用量", "#40C7DF", 13));
                DockPanel.SetDock(legend, Dock.Right); heading.Children.Add(legend);
                heading.Children.Add(T("每月用量", Ink, 16, true)); panel.Children.Add(heading);
                var chart = new UniformGrid { Columns = n, Rows = 1, Margin = new Thickness(5, 0, 5, 0) };
                string hint = hover.Text;
                for (int i = 0; i < n; i++)
                {
                    var date = month.AddMonths(i);
                    UsageBucket value;
                    if (!months.TryGetValue(date, out value)) value = new UsageBucket(new Call[0]);
                    var bar = new StackPanel { Background = B(Clear) };
                    var track = new StackPanel { Width = 28, VerticalAlignment = VerticalAlignment.Bottom };
                    var area = new Grid { Height = 80 };
                    area.Children.Add(track); bar.Children.Add(area);
                    track.Children.Add(new Border { Background = B("#18ACCB"), Height = 80.0 * value.Output / peak });
                    track.Children.Add(new Border { Background = B(StatBlue), Height = 80.0 * value.Cached / peak });
                    track.Children.Add(new Border { Background = B("#FF751D"), Height = 80.0 * value.Fresh / peak });
                    var label = T(date.ToString("MM月"), Muted, 12); label.HorizontalAlignment = HorizontalAlignment.Center;
                    label.Margin = new Thickness(0, 4, 0, 0); bar.Children.Add(label);
                    string info = value.Info(date.ToString("yyyy-MM"));
                    bar.MouseEnter += delegate { hover.Text = info; }; bar.MouseLeave += delegate { hover.Text = hint; };
                    chart.Children.Add(bar);
                }
                panel.Children.Add(chart);
            };
            render(); body.Children.Add(Surface(panel));
        }

        void Usage()
        {
            body.Children.Add(HistoryControls());
            if (allHistory && !String.IsNullOrEmpty(historyError)) StatNote(historyError);
            if (allHistory && historyData == null) { if (historyLoading) StatNote("正在读取本机会话历史…"); return; }
            var now = DateTime.Now;
            var start = usagePeriod == 0 ? now.Date : usagePeriod == 5 ? DateTime.MinValue : usagePeriod == 6 ? customStart :
                now.AddDays(-new[] { 0, 1, 7, 14, 30 }[usagePeriod]);
            var source = allHistory ? (historyRows ?? (historyRows = UsageRows(historyData.Calls))) : UsageRows(data.Calls);
            var rows = source.Where(r => (!allHistory || (projectFilter == null || ProjectGroup(r) == projectFilter) && (modelFilter == null || modelFilter == r.Model)) &&
                (usagePeriod == 5 || r.Time >= start && (usagePeriod == 6 ? r.Time.Date <= customEnd : r.Time <= now))).ToList();
            var panel = new StackPanel();
            var filterLine = new DockPanel { Margin = new Thickness(6, 0, 0, 7) };
            var more = DotsButton();
            more.Click += delegate { var menu = new StackPanel(); AddExports(menu, rows); Pop(more, menu); };
            more.IsEnabled = rows.Count > 0; DockPanel.SetDock(more, Dock.Right); filterLine.Children.Add(more);
            var selector = Segments(new[] { "今天", "1 天", "7 天", "14 天", "30 天", "全部", "自定义" }, usagePeriod,
                k => { if (k == 6) { ChooseDates(more); return; } usagePeriod = k; ResetRows(); }, 14);
            DockPanel.SetDock(selector, Dock.Right); filterLine.Children.Add(selector);
            var timed = rows.Select(r => r.Calls[0]).Where(c => c.Time != DateTime.MinValue).OrderBy(c => c.Time).ToArray();
            var from = usagePeriod == 6 ? customStart : timed.Length == 0 ? now.Date : timed.First().Time.Date;
            var through = usagePeriod == 6 ? customEnd : timed.Length == 0 ? now.Date : timed.Last().Time.Date;
            var format = from.Year != through.Year || through.Year != now.Year ? "yyyy/MM/dd" : "MM月dd日";
            var range = usagePeriod != 6 && timed.Length == 0 ? "" : from.ToString(format) + (from == through ? "" : " – " + through.ToString(format));
            filterLine.Children.Add(new Viewbox
            {
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 6, 0),
                Child = T(range, Text2, 16, true),
                ToolTip = range
            });
            panel.Children.Add(filterLine);
            if (rows.Count == 0)
            {
                panel.Children.Add(T("当前范围在这个时段没有调用记录", Muted, 15)); body.Children.Add(Surface(panel)); return;
            }
            var calls = rows.Select(x => x.Calls[0]).ToArray();
            long input = rows.Sum(r => r.Input), output = rows.Sum(r => r.Output), cached = rows.Sum(r => r.Cached), total = input + output;
            var metrics = new UniformGrid { Rows = 2, Columns = 3 };
            metrics.Children.Add(StatPair("总 Token  ·  " + rows.Count + " 次", Count(total)));
            metrics.Children.Add(StatPair("预估费用", Cost(calls), StatBlue));
            metrics.Children.Add(StatPair("缓存命中率", Cache(cached, input), StatBlue));
            metrics.Children.Add(StatPair("新输入", Count(input - cached), "#FF8A3E"));
            metrics.Children.Add(StatPair("缓存读取", Count(cached), "#73A8FF"));
            metrics.Children.Add(StatPair("输出用量", Count(output), "#40C7DF"));
            panel.Children.Add(metrics);
            panel.Children.Add(Fractions(total, new double[] { input - cached, cached, output }, new[] { "#FF751D", StatBlue, "#18ACCB" }));
            panel.ToolTip = "输入 " + input.ToString("N0") + "  ·  缓存 " + cached.ToString("N0") + "  ·  输出 " + output.ToString("N0");
            body.Children.Add(Surface(panel));
            if (timed.Length > 0 && (through - from).Days >= 90) CalendarUsage(timed, from, through);
            else if (timed.Length > 0)
            {
                var plot = new StackPanel();
                var duration = timed.Last().Time - timed.First().Time;
                int minutes = duration.TotalHours < 1 ? 5 : duration.TotalDays <= 2 ? 60 : 1440;
                Func<DateTime, DateTime> bucket = t => new DateTime(t.Ticks - t.Ticks % TimeSpan.FromMinutes(minutes).Ticks);
                var amounts = timed.GroupBy(c => bucket(c.Time)).ToDictionary(g => g.Key, g => g.Sum(c => c.Input + c.Output));
                var points = new List<DateTime>();
                var end = amounts.Keys.Max();
                for (var t = amounts.Keys.Min(); t <= end;)
                {
                    points.Add(t);
                    if (t >= end) break;
                    t = t.AddMinutes(minutes);
                }
                plot.Children.Add(StatTitle("用量趋势", (minutes == 5 ? "每 5 分钟" : minutes == 60 ? "按小时" : "按天") + "  ·  悬停查看"));
                plot.Children.Add(Chart(points.Select(t => amounts.ContainsKey(t) ? (double)amounts[t] : 0).ToArray(),
                    points.Select(t => t.ToString(minutes == 1440 ? "MM/dd" : "MM/dd HH:mm")).ToArray(),
                    value => Count((long)value) + " tokens", 174));
                body.Children.Add(Surface(plot));
            }
            Rankings(rows, true);
            StatNote("汇总按本地时间计算。输入含缓存读取，未配置完整单价时费用留空。");
        }
    }
}
