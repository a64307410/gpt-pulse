using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Pulse
{
    internal partial class PanelApp
    {
        const string Dash = "—";
        string editing;
        string stepQuery = "", viewSession;
        int quick, sortKey = -1, themeSize = 1, tokenFormat, usagePeriod = 5, rankOrder, trendMetric, fitMetric, healthFilter, selectedStepNumber = -1;
        bool descending = true, searchVisible, rails = true, hideZero, expandedRows, showProtocol = true;
        readonly HashSet<string> models = new HashSet<string>();
        readonly HashSet<int> expandedTurns = new HashSet<int>();
        readonly HashSet<int> hiddenColumns = new HashSet<int>();
        Popup detailPopup;
        TextBox queryBox;

        bool ViewEditing
        {
            get
            {
                return detailPopup != null && detailPopup.IsOpen ||
                    System.Windows.Input.Keyboard.FocusedElement is TextBox && w.IsKeyboardFocusWithin;
            }
        }

        void ResetSessionViews()
        {
            if (detailPopup != null) detailPopup.IsOpen = false;
            viewSession = null;
            models.Clear(); stepQuery = ""; quick = 0; healthFilter = 0; selectedStepNumber = -1; searchVisible = false; expandedRows = false;
            allHistory = false; usagePeriod = 5; ClearUsageFilters();
            sortKey = -1; descending = true; expandedTurns.Clear(); showProtocol = true;
            queryBox = null; shown = 100;
        }

        readonly Dictionary<string, decimal[]> prices = new Dictionary<string, decimal[]>();
        readonly string priceFile = Path.Combine(PulseUpdater.OverrideDataDir ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatGPTPulse"), "rates.tsv");

        static string Count(long n)
        {
            if (n >= 1000000) return (n / 1000000.0).ToString("0.##") + "M";
            return n >= 1000 ? (n / 1000.0).ToString("0.#") + "k" : n.ToString();
        }
        static string Cache(long n, long total) { return total > 0 ? StatRatio(n, total) : Dash; }
        static string First(double t) { return t <= 0 ? Dash : StatTime(t).Replace(" ", ""); }
        static string FirstDisplay(Call c)
        {
            if (c == null) return Dash;
            return c.FirstMessageSeconds > 0 ? First(c.FirstMessageSeconds) : String.IsNullOrEmpty(c.FirstLabel) ? Dash : c.FirstLabel;
        }
        static string FirstExplanation(DetailRow r)
        {
            if (r.Calls.Length == 1)
            {
                var c = r.Calls[0];
                return !String.IsNullOrEmpty(c.FirstNote) ? c.FirstNote :
                    c.FirstMessageSeconds > 0 ? "本机首条助手消息时间估算。" : "无可验证的首字计时。";
            }
            int n = r.Calls.Count(c => c.FirstMessageSeconds > 0);
            return n == 0 ? "该组调用均无可用的首字计时。" : "仅对 " + n + " / " + r.Calls.Length + " 次有首字记录的调用取平均值。";
        }
        static decimal[] ParsePrices(string[] fields)
        {
            var v = new decimal[3];
            if (fields.Length != 3) return null;
            for (int i = 0; i < 3; i++)
                if (!decimal.TryParse(fields[i].Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v[i]) || v[i] > 1000000) return null;
            return v;
        }
        void LoadPrices()
        {
            LoadViewOptions();
            try
            {
                if (File.Exists(priceFile)) foreach (var line in File.ReadLines(priceFile))
                    {
                        var parts = line.Split('\t');
                        var p = ParsePrices(parts.Skip(1).ToArray());
                        if (p != null) prices[parts[0]] = p;
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        const string TableSurface = "#1A1A1E", SelectSurface = "#1F1F23", SelectActive = "#273754",
            Accent = "#4B91FF", Good = "#17B765", Warm = "#FF9900", Bad = "#FF4848";
        Button detailMore;

        internal sealed class OfficialModelRate
        {
            public string CanonicalId;
            public decimal StdIn, StdCached, StdCacheWrite, StdOut;
            public decimal PrioIn, PrioCached, PrioCacheWrite, PrioOut;
            public int LongThreshold;
            public decimal LongInMult, LongOutMult, UltrafastMult;
        }

        static OfficialModelRate RateEntry(string id, decimal sIn, decimal sCache, decimal sOut,
            decimal pIn = 0m, decimal pCache = 0m, decimal pOut = 0m, decimal sCw = -1m, decimal pCw = -1m,
            bool long272k = false, decimal ultraMult = 2m)
        {
            decimal cw = sCw >= 0m ? sCw : sIn;
            decimal pcw = pCw >= 0m ? pCw : (pIn > 0m ? pIn : cw * 2m);
            return new OfficialModelRate
            {
                CanonicalId = id,
                StdIn = sIn,
                StdCached = sCache,
                StdCacheWrite = cw,
                StdOut = sOut,
                PrioIn = pIn,
                PrioCached = pCache,
                PrioCacheWrite = pcw,
                PrioOut = pOut,
                LongThreshold = long272k ? 272000 : 0,
                LongInMult = long272k ? 2.0m : 1.0m,
                LongOutMult = long272k ? 1.5m : 1.0m,
                UltrafastMult = ultraMult
            };
        }

        static readonly Dictionary<string, OfficialModelRate> OfficialRates = BuildOfficialRates();
        static readonly System.Text.RegularExpressions.Regex TrailingModelDate =
            new System.Text.RegularExpressions.Regex(@"-(?:20\d{6}|20\d{2}-\d{2}-\d{2}|20\d{2}-\d{2})$");

        static Dictionary<string, OfficialModelRate> BuildOfficialRates()
        {
            var d = new Dictionary<string, OfficialModelRate>(StringComparer.OrdinalIgnoreCase);
            Action<OfficialModelRate, string[]> reg = (rate, aliases) =>
            {
                d[rate.CanonicalId] = rate;
                if (aliases != null) foreach (var a in aliases) d[a] = rate;
            };
            // GPT-6 family (OpenAI official pricing: <=272K short vs >272K long 2x input / 1.5x output; Fast=2x)
            reg(RateEntry("gpt-6.3-astra", 8.0m, 0.40m, 40.0m, 16.0m, 0.80m, 80.0m, 10.0m, 20.0m, true, 6.0m), new[] { "gpt-6.3" });
            reg(RateEntry("gpt-6.2-astra", 8.0m, 0.40m, 40.0m, 16.0m, 0.80m, 80.0m, 10.0m, 20.0m, true, 6.0m), new[] { "gpt-6.2" });
            reg(RateEntry("gpt-6.2-sol", 2.0m, 0.10m, 10.0m, 4.0m, 0.20m, 20.0m, 2.5m, 5.0m, true), null);
            reg(RateEntry("gpt-6.1-sol", 2.0m, 0.10m, 10.0m, 4.0m, 0.20m, 20.0m, 2.5m, 5.0m, true), null);
            reg(RateEntry("gpt-6.1-terra", 1.0m, 0.05m, 5.0m, 2.0m, 0.10m, 10.0m, 1.25m, 2.5m, true), new[] { "gpt-6.1" });
            reg(RateEntry("gpt-6-astra", 10.0m, 1.00m, 50.0m, 20.0m, 2.00m, 100.0m, 12.5m, 25.0m, true, 6.0m), new[] { "gpt-6" });
            reg(RateEntry("gpt-6-sol", 2.0m, 0.20m, 10.0m, 4.0m, 0.40m, 20.0m, 2.5m, 5.0m, true), null);
            reg(RateEntry("gpt-6-luna", 0.10m, 0.01m, 0.50m, 0.20m, 0.02m, 1.00m, 0.125m, 0.25m, true), null);

            // GPT-5.6 / 5.5 / 5.4 family
            reg(RateEntry("gpt-5.6-sol", 5.0m, 0.50m, 30.0m, 10.0m, 1.00m, 60.0m, 6.25m, 12.5m, true), new[] { "gpt-5.6", "gpt-5.6-max", "gpt-5.6-codex" });
            reg(RateEntry("gpt-5.6-terra", 2.0m, 0.20m, 12.0m, 4.0m, 0.40m, 24.0m, 2.5m, 5.0m, true), null);
            reg(RateEntry("gpt-5.6-luna", 0.20m, 0.02m, 1.20m, 0.40m, 0.04m, 2.40m, 0.25m, 0.50m, true), null);
            reg(RateEntry("gpt-5.4", 2.50m, 0.25m, 15.0m, 5.00m, 0.50m, 30.0m, 2.50m, 5.00m, true), new[] { "gpt-5.5", "gpt-5.5-pro" });
            reg(RateEntry("gpt-5.4-mini", 0.75m, 0.075m, 4.50m, 1.50m, 0.15m, 9.00m), null);
            reg(RateEntry("gpt-5.4-nano", 0.20m, 0.02m, 1.25m), null);

            // GPT-5.3 / 5.2 / 5.1 / 5.0 & Codex family
            reg(RateEntry("gpt-5.3-codex", 1.75m, 0.175m, 14.0m, 3.50m, 0.35m, 28.0m), new[] { "gpt-5.2", "gpt-5.2-codex" });
            reg(RateEntry("gpt-5.2-pro", 21.0m, 21.0m, 168.0m), null);
            reg(RateEntry("gpt-5.1-codex", 1.25m, 0.125m, 10.0m, 2.50m, 0.25m, 20.0m),
                new[] { "gpt-5.1", "gpt-5.1-codex-max", "gpt-5.3-codex-spark", "gpt-5", "gpt-5-codex" });
            reg(RateEntry("gpt-5-pro", 15.0m, 15.0m, 120.0m), null);
            reg(RateEntry("gpt-5-mini", 0.25m, 0.025m, 2.0m, 0.45m, 0.045m, 3.60m), new[] { "gpt-5.1-codex-mini" });
            reg(RateEntry("gpt-5-nano", 0.05m, 0.005m, 0.40m), null);
            reg(RateEntry("codex-auto-review", 0.20m, 0.02m, 1.20m), null);
            reg(RateEntry("codex-mini-latest", 1.10m, 0.275m, 4.40m, 2.00m, 0.50m, 8.00m), null);

            // o-series & GPT-4.1 / GPT-4o official pricing
            reg(RateEntry("o4-mini", 1.10m, 0.275m, 4.40m, 2.00m, 0.50m, 8.00m), null);
            reg(RateEntry("o3", 2.00m, 0.50m, 8.00m, 3.50m, 0.875m, 14.0m), null);
            reg(RateEntry("o3-pro", 20.0m, 20.0m, 80.0m), null);
            reg(RateEntry("o3-mini", 1.10m, 0.55m, 4.40m), new[] { "o1-mini" });
            reg(RateEntry("o1", 15.0m, 7.50m, 60.0m), null);
            reg(RateEntry("o1-pro", 150.0m, 150.0m, 600.0m), null);
            reg(RateEntry("gpt-4.1", 2.00m, 0.50m, 8.00m, 3.50m, 0.875m, 14.0m), null);
            reg(RateEntry("gpt-4.1-mini", 0.40m, 0.10m, 1.60m, 0.70m, 0.175m, 2.80m), null);
            reg(RateEntry("gpt-4.1-nano", 0.10m, 0.025m, 0.40m, 0.20m, 0.05m, 0.80m), null);
            reg(RateEntry("gpt-4o", 2.50m, 1.25m, 10.0m, 4.25m, 2.125m, 17.0m), new[] { "chatgpt-4o-latest" });
            reg(RateEntry("gpt-4o-mini", 0.15m, 0.075m, 0.60m, 0.25m, 0.125m, 1.0m), null);
            return d;
        }

        internal static OfficialModelRate ResolveOfficialRate(string rawModel)
        {
            if (String.IsNullOrWhiteSpace(rawModel)) return null;
            string m = rawModel.Trim().ToLowerInvariant();
            int slash = m.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < m.Length) m = m.Substring(slash + 1);
            m = m.Replace('_', '-');
            OfficialModelRate exact;
            if (OfficialRates.TryGetValue(m, out exact)) return exact;
            string stripped = TrailingModelDate.Replace(m, "");
            if (OfficialRates.TryGetValue(stripped, out exact)) return exact;

            if (stripped.StartsWith("gpt-6.3", StringComparison.Ordinal)) return OfficialRates["gpt-6.3-astra"];
            if (stripped.StartsWith("gpt-6.2-sol", StringComparison.Ordinal)) return OfficialRates["gpt-6.2-sol"];
            if (stripped.StartsWith("gpt-6.2", StringComparison.Ordinal)) return OfficialRates["gpt-6.2-astra"];
            if (stripped.StartsWith("gpt-6.1-sol", StringComparison.Ordinal)) return OfficialRates["gpt-6.1-sol"];
            if (stripped.StartsWith("gpt-6.1", StringComparison.Ordinal)) return OfficialRates["gpt-6.1-terra"];
            if (stripped.StartsWith("gpt-6-luna", StringComparison.Ordinal)) return OfficialRates["gpt-6-luna"];
            if (stripped.StartsWith("gpt-6-sol", StringComparison.Ordinal)) return OfficialRates["gpt-6-sol"];
            if (stripped.StartsWith("gpt-6-astra", StringComparison.Ordinal)) return OfficialRates["gpt-6-astra"];
            if (stripped.StartsWith("gpt-5.6-terra", StringComparison.Ordinal)) return OfficialRates["gpt-5.6-terra"];
            if (stripped.StartsWith("gpt-5.6-luna", StringComparison.Ordinal)) return OfficialRates["gpt-5.6-luna"];
            if (stripped.StartsWith("gpt-5.6", StringComparison.Ordinal)) return OfficialRates["gpt-5.6-sol"];
            if (stripped.StartsWith("gpt-5.5", StringComparison.Ordinal)) return OfficialRates["gpt-5.4"];
            if (stripped.StartsWith("gpt-5.4-mini", StringComparison.Ordinal)) return OfficialRates["gpt-5.4-mini"];
            if (stripped.StartsWith("gpt-5.4-nano", StringComparison.Ordinal)) return OfficialRates["gpt-5.4-nano"];
            if (stripped.StartsWith("gpt-5.4", StringComparison.Ordinal)) return OfficialRates["gpt-5.4"];
            if (stripped.StartsWith("gpt-5.3-codex-spark", StringComparison.Ordinal)) return OfficialRates["gpt-5.1-codex"];
            if (stripped.StartsWith("gpt-5.3-codex", StringComparison.Ordinal)) return OfficialRates["gpt-5.3-codex"];
            if (stripped.StartsWith("gpt-5.2-pro", StringComparison.Ordinal)) return OfficialRates["gpt-5.2-pro"];
            if (stripped.StartsWith("gpt-5.2", StringComparison.Ordinal)) return OfficialRates["gpt-5.2"];
            if (stripped.StartsWith("gpt-5.1-codex-mini", StringComparison.Ordinal)) return OfficialRates["gpt-5-mini"];
            if (stripped.StartsWith("gpt-5.1", StringComparison.Ordinal)) return OfficialRates["gpt-5.1-codex"];
            if (stripped.StartsWith("gpt-5-pro", StringComparison.Ordinal)) return OfficialRates["gpt-5-pro"];
            if (stripped.StartsWith("gpt-5-mini", StringComparison.Ordinal)) return OfficialRates["gpt-5-mini"];
            if (stripped.StartsWith("gpt-5-nano", StringComparison.Ordinal)) return OfficialRates["gpt-5-nano"];
            if (stripped.StartsWith("gpt-5-codex", StringComparison.Ordinal)) return OfficialRates["gpt-5.1-codex"];
            if (stripped.StartsWith("gpt-4.1-mini", StringComparison.Ordinal)) return OfficialRates["gpt-4.1-mini"];
            if (stripped.StartsWith("gpt-4.1-nano", StringComparison.Ordinal)) return OfficialRates["gpt-4.1-nano"];
            if (stripped.StartsWith("gpt-4.1", StringComparison.Ordinal)) return OfficialRates["gpt-4.1"];
            if (stripped.StartsWith("gpt-4o-mini", StringComparison.Ordinal)) return OfficialRates["gpt-4o-mini"];
            if (stripped.StartsWith("gpt-4o", StringComparison.Ordinal)) return OfficialRates["gpt-4o"];
            return null;
        }

        string EffectiveBillingTier(Call c)
        {
            if (c == null) return "default";
            if (!String.IsNullOrEmpty(c.ReportedServiceTier))
                return c.ReportedServiceTier.Trim().ToLowerInvariant();
            string wireTier = health.GetVerifiedWireTier(c.Provider, !String.IsNullOrEmpty(c.RequestedModel) ? c.RequestedModel : c.Model);
            if (!String.IsNullOrEmpty(wireTier))
                return wireTier.Trim().ToLowerInvariant();
            return String.IsNullOrEmpty(c.ServiceTier) ? "default" : c.ServiceTier.Trim().ToLowerInvariant();
        }

        static void ResolveEffectiveUnitRates(OfficialModelRate rate, string tier, long totalInput,
            out decimal inRate, out decimal cachedRate, out decimal cwRate, out decimal outRate, out string tierNote)
        {
            string t = (tier ?? "default").Trim().ToLowerInvariant();
            bool isFast = t == "priority" || t == "fast";
            bool isUltra = t == "ultrafast";
            bool isFlex = t == "flex" || t == "batch";
            if (isFast && rate.PrioIn > 0m)
            {
                inRate = rate.PrioIn; cachedRate = rate.PrioCached; cwRate = rate.PrioCacheWrite; outRate = rate.PrioOut;
                tierNote = "Fast 2×";
            }
            else
            {
                decimal mult = isUltra ? rate.UltrafastMult : isFast ? 2.0m : isFlex ? 0.5m : 1.0m;
                inRate = rate.StdIn * mult; cachedRate = rate.StdCached * mult; cwRate = rate.StdCacheWrite * mult; outRate = rate.StdOut * mult;
                tierNote = isUltra ? ("Ultrafast " + mult.ToString("0.#", CultureInfo.InvariantCulture) + "×")
                    : isFast ? "Fast 2×" : isFlex ? "Flex 0.5×" : "标准档";
            }
            if (rate.LongThreshold > 0 && totalInput > rate.LongThreshold)
            {
                inRate *= rate.LongInMult;
                cachedRate *= rate.LongInMult;
                cwRate *= rate.LongInMult;
                outRate *= rate.LongOutMult;
                tierNote += " · >272K长上下文";
            }
        }

        decimal? CallPrice(Call c, out string formulaNote)
        {
            formulaNote = null;
            if (c == null || String.IsNullOrEmpty(c.Model)) return null;
            decimal[] custom;
            if (prices.TryGetValue(c.Model, out custom))
            {
                decimal val = (Math.Max(0, c.Input - c.Cached) * custom[0] + Math.Max(0, c.Cached) * custom[1] + Math.Max(0, c.Output) * custom[2]) / 1000000m;
                formulaNote = "自定义单价 ($" + custom[0].ToString("0.##", CultureInfo.InvariantCulture) + "/$" +
                    custom[1].ToString("0.###", CultureInfo.InvariantCulture) + "/$" + custom[2].ToString("0.##", CultureInfo.InvariantCulture) + " /M)";
                return val;
            }
            var rate = ResolveOfficialRate(c.Model);
            if (rate == null) return null;
            decimal inR, caR, cwR, outR;
            string tierNote;
            ResolveEffectiveUnitRates(rate, EffectiveBillingTier(c), c.Input, out inR, out caR, out cwR, out outR, out tierNote);
            long cached = Math.Max(0, Math.Min(c.Input, c.Cached));
            long cw = Math.Max(0, Math.Min(c.Input - cached, c.CacheWrite));
            long uncached = Math.Max(0, c.Input - cached - cw);
            decimal total = (uncached * inR + cached * caR + cw * cwR + Math.Max(0, c.Output) * outR) / 1000000m;
            formulaNote = "官网 " + tierNote + " ($" + inR.ToString("0.##", CultureInfo.InvariantCulture) +
                "/$" + caR.ToString("0.###", CultureInfo.InvariantCulture) +
                "/$" + outR.ToString("0.##", CultureInfo.InvariantCulture) + " /M)";
            return total;
        }

        string CallCostSummary(Call c)
        {
            string note;
            var amount = CallPrice(c, out note);
            return amount.HasValue ? (Money(amount) + "（" + note + "）") : "未匹配官网模型单价";
        }

        decimal? Price(IEnumerable<Call> list)
        {
            decimal cost = 0;
            bool any = false;
            foreach (var c in list)
            {
                string note;
                var stepCost = CallPrice(c, out note);
                if (!stepCost.HasValue) return null;
                cost += stepCost.Value;
                any = true;
            }
            return any ? (decimal?)cost : 0m;
        }

        static string Money(decimal? amount)
        {
            if (!amount.HasValue) return Dash;
            return amount > 0 && amount < .001m ? "<$0.001" : "$" + amount.Value.ToString("0.000", CultureInfo.InvariantCulture);
        }
        string Cost(IEnumerable<Call> list) { return Money(Price(list)); }

        Button Choice(string name, bool selected, Action click)
        {
            var btn = Btn(T(name, selected ? Accent : Text2, 14, selected), click, selected ? SelectActive : Clear);
            btn.Padding = new Thickness(10, 4, 10, 4);
            return btn;
        }

        Border Segments(string[] labels, int selected, Action<int> choose, double font = 14)
        {
            var group = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < labels.Length; i++)
            {
                int j = i;
                var b = Choice(labels[i], i == selected, () => choose(j));
                ((TextBlock)b.Content).FontSize = font;
                b.Padding = new Thickness(font > 16 ? 11 : 8, 3, font > 16 ? 11 : 8, 3);
                b.MinHeight = font > 16 ? 33 : 29;
                group.Children.Add(b);
            }
            return new Border
            {
                Background = B(SelectSurface),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = group
            };
        }

        static Button DotsButton()
        {
            var dots = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 3; i++) dots.Children.Add(new Border
            {
                Width = 3,
                Height = 3,
                Background = B("#9C9CA6"),
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 2, 0, 2)
            });
            var b = Btn(dots, delegate { }); b.Width = 32; b.MinHeight = 34; b.ToolTip = "更多操作";
            System.Windows.Automation.AutomationProperties.SetName(b, "更多操作");
            return b;
        }

        Button PopItem(string title, bool selected, Action onPick)
        {
            var b = Choice((selected ? "✓   " : "     ") + title, selected, delegate
            {
                if (detailPopup != null) detailPopup.IsOpen = false;
                onPick();
            });
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 1, 0, 1);
            b.MinHeight = 32;
            ((TextBlock)b.Content).MaxWidth = 360;
            return b;
        }

        void Pop(FrameworkElement anchor, UIElement items)
        {
            if (detailPopup != null) detailPopup.IsOpen = false;
            var scroll = new ScrollViewer
            {
                MaxHeight = Math.Max(170, Math.Min(w.Height * .7, 510)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = items
            };
            var shell = new Border
            {
                MinWidth = 190,
                MaxWidth = 420,
                BorderBrush = B("#424249"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Background = B("#222226"),
                Padding = new Thickness(6),
                Child = scroll
            };
            detailPopup = new Popup
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
                AllowsTransparency = true,
                VerticalOffset = 4,
                StaysOpen = false,
                Child = shell
            };
            shell.PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; detailPopup.IsOpen = false; } };
            detailPopup.IsOpen = true;
        }

        Button Models(string selected, Action<string> change, bool all)
        {
            var label = all ? (models.Count == 0 ? "全部模型" : models.Count == 1 ? models.First() : models.Count + " 个模型") : selected;
            var content = Caption(null, label, Ink, all ? 17 : 14);
            ((TextBlock)content.Children[0]).MaxWidth = all ? 166 : 270;
            var arrow = Icons.Make("chevron-down", 16, B(Muted));
            arrow.Margin = new Thickness(12, 0, 0, 0); content.Children.Add(arrow);
            var b = Btn(content, delegate { }, "#212125");
            b.Padding = new Thickness(15, 4, 13, 4); b.MinHeight = all ? 37 : 32;
            b.ToolTip = all ? "选择一个或多个模型" : selected;
            b.Click += (s, e) =>
            {
                var menu = new StackPanel();
                if (all) menu.Children.Add(PopItem("全部模型", models.Count == 0, () => change(null)));
                foreach (var model in data.Calls.Select(c => c.Model).Where(m => !String.IsNullOrWhiteSpace(m)).Distinct())
                {
                    string m = model;
                    menu.Children.Add(PopItem(m, all ? models.Contains(m) : m == selected, () => change(m)));
                }
                Pop(b, menu);
            };
            return b;
        }

        sealed class DetailRow
        {
            internal Call[] Calls;
            internal StepProtocolInfo LocalInfo;
            internal int Number, Turn;
            internal long Input, Output, Cached, Reasoning;
            internal double Seconds, First, Speed;
            internal decimal? Price;
            internal DateTime Time;
            internal string Model;
            internal double Ratio { get { return Input > 0 ? 100.0 * Cached / Input : -1; } }
            internal long Other { get { return Math.Max(0, Output - Reasoning); } }
            internal StepProtocolInfo EffectiveInfo { get { return LocalInfo; } }
        }

        string cachedLocalDiagSession, cachedLocalProvider;
        Call cachedTail;
        long cachedProbeVersion = -1;
        bool hasLocalSignals, hasStatusRows, textTimesOnly;
        StepProtocolInfo[] cachedLocalDiagnostics = new StepProtocolInfo[0];

        void InvalidateDiagnosticsCache()
        {
            cachedLocalDiagSession = null;
            cachedLocalProvider = null;
            cachedTail = null;
            cachedProbeVersion = -1;
            cachedLocalDiagnostics = new StepProtocolInfo[0];
        }

        StepProtocolInfo[] GetLocalDiagnostics()
        {
            var calls = data == null ? null : data.Calls;
            if (calls == null || calls.Length == 0) return new StepProtocolInfo[0];
            var tail = calls[calls.Length - 1];
            long pv = health.Version;
            if (cachedLocalDiagSession == data.Id && cachedLocalProvider == data.Provider &&
                cachedTail == tail && cachedProbeVersion == pv &&
                cachedLocalDiagnostics.Length == calls.Length &&
                cachedLocalDiagnostics.Last().PlanType == (tail.PlanType ?? "") &&
                cachedLocalDiagnostics.Last().PrimaryUsedPct == tail.PrimaryUsedPct)
                return cachedLocalDiagnostics;

            cachedLocalDiagnostics = health.Evaluate(calls);
            cachedLocalDiagSession = data.Id;
            cachedLocalProvider = data.Provider;
            cachedTail = tail;
            cachedProbeVersion = pv;
            hasLocalSignals = cachedLocalDiagnostics.Any(p => StepHealth(p) > 0);
            return cachedLocalDiagnostics;
        }

        bool HasRichLocalDiagnostics()
        {
            return GetLocalDiagnostics().Length > 0 && hasLocalSignals;
        }

        StepProtocolInfo CurrentSignal(Call last)
        {
            if (last == null) return null;
            if (data.Active && !String.IsNullOrEmpty(data.ActiveTurn) && last.Turn != data.ActiveTurn)
                return null;
            return GetLocalDiagnostics().LastOrDefault();
        }

        static double StepAverage(Call call)
        {
            return call != null && call.Seconds > 0 ? call.Output / call.Seconds : -1;
        }
        static double WeightedSpeed(IEnumerable<Call> calls)
        {
            double seconds = 0; long output = 0;
            foreach (var c in calls) if (c.Seconds > 0) { seconds += c.Seconds; output += c.Output; }
            return seconds > 0 ? output / seconds : -1;
        }

        DetailRow Compose(Call[] calls, int number, int turn)
        {
            var end = calls.Last();
            if (calls.Length == 1) return new DetailRow
            {
                Calls = calls,
                Number = number,
                Turn = turn,
                Time = end.Time,
                Model = end.Model,
                Input = end.Input,
                Output = end.Output,
                Cached = end.Cached,
                Reasoning = end.Reasoning,
                Seconds = end.Seconds,
                First = end.FirstMessageSeconds,
                Speed = StepAverage(end),
                Price = Price(calls)
            };
            return new DetailRow
            {
                Calls = calls,
                Number = number,
                Turn = turn,
                Time = end.Time,
                Model = calls.Length == 1 ? end.Model : String.Join("、", calls.Select(c => c.Model).Distinct()),
                Input = calls.Sum(c => c.Input),
                Output = calls.Sum(c => c.Output),
                Cached = calls.Sum(c => c.Cached),
                Reasoning = calls.Sum(c => c.Reasoning),
                Seconds = calls.Sum(c => c.Seconds > 0 ? c.Seconds : 0),
                First = calls.Where(c => c.FirstMessageSeconds > 0).Select(c => c.FirstMessageSeconds).DefaultIfEmpty(0).Average(),
                Speed = WeightedSpeed(calls),
                Price = Price(calls)
            };
        }

        static string CallTime(DateTime time, bool full = false)
        {
            return time == DateTime.MinValue ? Dash : time.ToString(full ? "yyyy-MM-dd HH:mm:ss" : "HH:mm:ss", CultureInfo.InvariantCulture);
        }
        static string SpeedValue(double speed)
        {
            return speed >= 0 ? speed.ToString("0.#", CultureInfo.InvariantCulture) + " tok/s" : Dash;
        }

        static readonly string[] QuickLabels = { "全部", "首响/首字 > 10s", "缓存 < 50%", "未命中", "用时 > 30s", "无计时", "有思考", "高费用", "异常提醒" };

        bool MatchesQuick(DetailRow r)
        {
            switch (quick)
            {
                case 1:
                    double? fSec = EffectiveFirstSeconds(r);
                    return (fSec ?? r.First) > 10;
                case 2: return r.Input > 0 && r.Ratio < 50;
                case 3: return r.Input > 0 && r.Cached == 0;
                case 4: return r.Seconds > 30;
                case 5: return r.Seconds <= 0;
                case 6: return r.Reasoning > 0;
                case 7: return r.Price >= 1;
                case 8:
                    var info = r.EffectiveInfo;
                    return info != null && info.HasAlert;
                default: return true;
            }
        }

        // Unified 5-tier health index:
        // 0 = 未判定 (Unscored), 1 = 满血 (L0), 2 = 单步异动 (L1), 3 = 残血 (L2), 4 = 硬降智 (L3)
        static int StepHealth(StepProtocolInfo p)
        {
            if (p == null || p.Status != "completed") return 0;
            if (p.Level == 3) return 4;
            if (p.Level == 2) return 3;
            if (p.Level == 1) return 2;
            return (p.Bucket == 1 || p.Verdict == "healthy") ? 1 : 0;
        }

        bool MatchesHealthFilter(DetailRow r)
        {
            return healthFilter == 0 || StepHealth(r.EffectiveInfo) == healthFilter;
        }

        List<DetailRow> FilteredDetailsBase()
        {
            var result = new List<DetailRow>();
            var turns = new Dictionary<string, int>();
            string query = stepQuery.Trim();
            var localArr = GetLocalDiagnostics();
            for (int i = 0; i < data.Calls.Length; i++)
            {
                var c = data.Calls[i];
                string key = String.IsNullOrEmpty(c.Turn) ? "step/" + i : "turn/" + c.Turn;
                int turn;
                if (!turns.TryGetValue(key, out turn)) turns[key] = turn = turns.Count + 1;
                if (models.Count > 0 && !models.Contains(c.Model) || hideZero && c.Input == 0 && c.Output == 0) continue;
                var loc = i < localArr.Length ? localArr[i] : null;
                var r = Compose(new[] { c }, i + 1, turn);
                r.LocalInfo = loc;
                if (query.Length > 0)
                {
                    string extra = (c.RequestedModel + " " + c.ResponseModel + " " + (loc != null ? loc.SubKind : ""));
                    if (("#" + (i + 1) + " " + CallTime(c.Time, true) + " " + c.Model + " " + StatusTextForRow(r) + " " + extra +
                        " " + LocalPlan(c) + " " + TierSummary(c, loc)).IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }
                if (MatchesQuick(r)) result.Add(r);
            }
            return result;
        }

        List<DetailRow> FilteredDetails()
        {
            var baseRows = FilteredDetailsBase();
            bool hasDiagBar = HasRichLocalDiagnostics();
            return (!hasDiagBar || healthFilter == 0) ? baseRows : baseRows.Where(MatchesHealthFilter).ToList();
        }

        string[] ColumnNames(bool byTurn)
        {
            return new[]{byTurn?"轮次":"步序","时间","模型","速度",byTurn || textTimesOnly?"首字":"首响",
                tokenFormat==1?"输入 / 缓存 / 输出":tokenFormat==2?"未缓存 / 缓存 / 思考":byTurn?"输入 / 思考 / 其余":"上下文 / 思考 / 其余",
                "缓存","费用","耗时","总用量","状态 / 档位"};
        }
        static readonly int[] ColWidths = { 74, 80, 142, 102, 62, 176, 66, 68, 72, 74, 174 };
        static string DetailQuantity(long n)
        {
            if (n >= 1000000) return (n / 1000000.0).ToString("0.##", CultureInfo.InvariantCulture) + "M";
            return n >= 1000 ? (n / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "k" : n.ToString();
        }

        const int SortReasoning = 11, SortText = 12, SortQueue = 13;

        sealed class StepMeasurements
        {
            internal readonly double? Response, Text, ReasoningRate, TextRate;
            internal readonly bool LocalResponse, LocalText, LocalReasoningRate, LocalTextRate;
            internal readonly long? ReasoningMs, TextMs;
            internal readonly int? TextTokens;
            internal string ResponseLabel { get { return "本机首响"; } }
            internal string ResponseText { get { return !Response.HasValue ? Dash : (Response == 0 ? "0ms" : First(Response.Value)); } }
            internal string TextValue { get { return !Text.HasValue ? Dash : (Text == 0 ? "0ms" : First(Text.Value)); } }

            internal StepMeasurements(Call c)
            {
                if (c == null) return;
                if (!c.FirstResponseFromTool && c.FirstResponseSeconds > 0)
                {
                    Response = c.FirstResponseSeconds;
                    LocalResponse = true;
                }
                if (c.FirstLabel != "工具" && c.FirstLabel != "思考" && c.FirstMessageSeconds > 0)
                {
                    Text = c.FirstMessageSeconds;
                    LocalText = true;
                }
                if (c.LocalReasoningTokPerSec > 0)
                {
                    LocalReasoningRate = true;
                    ReasoningRate = c.LocalReasoningTokPerSec;
                    ReasoningMs = c.LocalThinkingMs;
                }
                if (c.LocalStreamTokPerSec > 0)
                {
                    LocalTextRate = true;
                    TextRate = c.LocalStreamTokPerSec;
                    TextMs = c.LocalStreamSpanMs;
                    TextTokens = c.LocalStreamTokens;
                }
            }
        }

        static double? EffectiveFirstSeconds(DetailRow row)
        {
            if (row.Calls.Length == 1)
            {
                var m = new StepMeasurements(row.Calls[0]);
                return m.Response ?? m.Text;
            }
            return row.First > 0 ? (double?)row.First : null;
        }

        static double? TimingMetric(DetailRow row, int key)
        {
            if (key == 3) return row.Speed >= 0 ? (double?)row.Speed : null;
            if (key == 4) return EffectiveFirstSeconds(row);
            if (row.Calls.Length != 1) return null;
            var m = new StepMeasurements(row.Calls[0]);
            if (key == SortQueue) return m.Response * 1000.0;
            return key == SortReasoning ? m.ReasoningRate : m.TextRate;
        }

        static int CompareMetric(DetailRow a, DetailRow b, int key)
        {
            switch (key)
            {
                case 1: return a.Time.CompareTo(b.Time);
                case 2: return String.Compare(a.Model, b.Model, StringComparison.CurrentCultureIgnoreCase);
                case 5: return a.Input.CompareTo(b.Input);
                case 6: return a.Ratio.CompareTo(b.Ratio);
                case 7: return Nullable.Compare(a.Price, b.Price);
                case 8: return a.Seconds.CompareTo(b.Seconds);
                case 9: return (a.Input + a.Output).CompareTo(b.Input + b.Output);
                default: return a.Number.CompareTo(b.Number);
            }
        }

        int DetailOrder(DetailRow a, DetailRow b)
        {
            int c;
            if (sortKey == 3 || sortKey == 4 || sortKey == SortReasoning || sortKey == SortText || sortKey == SortQueue)
            {
                var x = TimingMetric(a, sortKey);
                var y = TimingMetric(b, sortKey);
                if (x.HasValue != y.HasValue) return x.HasValue ? -1 : 1;
                c = Nullable.Compare(x, y);
            }
            else c = CompareMetric(a, b, sortKey);
            if (c == 0) c = a.Number.CompareTo(b.Number);
            return descending ? -c : c;
        }

        void SortDetails(int key)
        {
            if (sortKey == key && !descending) { sortKey = -1; descending = true; }
            else { descending = sortKey != key; sortKey = key; }
            ResetRows();
        }

        void ResetRows()
        {
            shown = 100; scroller.ScrollToHome(); Draw();
        }

        Grid Timeline(bool prev, bool next, bool recent, bool enabled)
        {
            var rail = new Grid { Width = 22, HorizontalAlignment = HorizontalAlignment.Left };
            if (!enabled) return rail;
            string line = recent ? "#365983" : "#4A4A50";
            var track = new UniformGrid { Columns = 1, Rows = 2 };
            foreach (bool draw in new[] { prev, next }) track.Children.Add(new Border { Width = 2, Background = B(draw ? line : Clear) });
            rail.Children.Add(track);
            bool mid = prev && next;
            double diameter = mid ? 5 : recent ? 9 : 8;
            rail.Children.Add(new Border
            {
                VerticalAlignment = VerticalAlignment.Center,
                Width = diameter,
                Height = diameter,
                CornerRadius = new CornerRadius(6),
                Background = B(mid ? line : recent ? Accent : TableSurface),
                BorderBrush = B(mid ? line : recent ? Accent : "#7898BD"),
                BorderThickness = new Thickness(mid ? 0 : 1.5)
            });
            return rail;
        }

        string Description(DetailRow r)
        {
            string header = CallTime(r.Time, true) + "   " + r.Model + "   第 " + r.Turn + " 轮   " + r.Calls.Length + " 次调用";
            string token = "输入 " + r.Input.ToString("N0") + "（缓存 " + r.Cached.ToString("N0") + "）   思考 " + r.Reasoning.ToString("N0") + "   其余输出 " + r.Other.ToString("N0");
            string firstText = r.Calls.Length == 1 ? FirstDisplay(r.Calls[0]) : First(r.First);
            string costDesc = r.Calls.Length == 1 ? CallCostSummary(r.Calls[0]) : (r.Price.HasValue ? "官网折算 " + Money(r.Price) : "未匹配模型单价");
            string timing = "本机均速（含等待） " + SpeedValue(r.Speed) + "   首字 " + firstText + "   有记录的耗时 " + First(r.Seconds) + "   费用 " + costDesc;
            string text = header + "\n" + token + "\n" + timing + "\n" + FirstExplanation(r) + "\n扣除思考后的输出可能包含工具参数。";
            if (r.LocalInfo != null && r.Calls.Length == 1)
                text += "\n\n" + r.LocalInfo.FormatTooltip();
            return text;
        }

        string TokenTriple(DetailRow r)
        {
            long a = tokenFormat == 2 ? r.Input - r.Cached : r.Input;
            return DetailQuantity(a) + " / " + DetailQuantity(tokenFormat == 0 ? r.Reasoning : r.Cached) + " / " +
                DetailQuantity(tokenFormat == 0 ? r.Other : tokenFormat == 1 ? r.Output : r.Reasoning);
        }

        static Border PillBadge(string text, string fgHex, string bgHex, string borderHex, double fontSize = 12.5, bool bold = true)
        {
            var tb = T(text, fgHex, fontSize, bold);
            return new Border
            {
                Background = B(bgHex),
                BorderBrush = B(borderHex),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(2, 0, 3, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = tb }
            };
        }

        // Unified 5-Pill Step Health Bar for all sessions: 全部 / 满血 / 单步异动 / 残血 / 硬降智
        FrameworkElement BuildStepHealthSummaryBar(List<DetailRow> allBase)
        {
            int[] counts = new int[5];
            int memCrippled = 0, cacheCrippled = 0, computeCrippled = 0;
            foreach (var row in allBase)
            {
                var info = row.EffectiveInfo;
                int b = StepHealth(info);
                counts[b]++;
                if (b == 3 && info != null)
                {
                    if (info.SubKind == "记忆残血") memCrippled++;
                    else if (info.SubKind == "缓存失锁") cacheCrippled++;
                    else computeCrippled++;
                }
            }

            var barPanel = new DockPanel();
            var rightHint = T(counts[0] > 0 ? ("未判定 " + counts[0]) : "点击任意行展开取证详情", Muted, 12);
            rightHint.VerticalAlignment = VerticalAlignment.Center;
            rightHint.ToolTip = "缺少分段计时与密文证据的步骤（如极短工具探测或未完成调用）归为未判定，仅计入全部。";
            DockPanel.SetDock(rightHint, Dock.Right);
            barPanel.Children.Add(rightHint);

            var pills = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            string[] titles = { "全部", "满血", "单步异动", "残血", "硬降智" };
            string[] colors = { Ink, "#22C974", "#F2BE46", "#FF9238", "#FF5D73" };
            string[] bgs = { "#232630", "#132820", "#2D2514", "#311F14", "#351722" };
            string[] tips = {
                "显示当前筛选范围内的全部调用步骤",
                "本机日志取证正常；未执行探针时，服务档位与隐藏思考强度为客户端请求值。",
                "单步指标波动、本地压缩 (/compact) 或首步观察期，尚未达到连续残血或硬降智阈值。",
                "记忆残血 " + memCrippled + " · 缓存失锁 " + cacheCrippled + " · 算力残血 " + computeCrippled,
                "模型失配、伪造 Responses / 密文剥离、连续多轮零思考降级或主动探针验真未通过。"
            };

            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                bool active = healthFilter == idx;
                bool zero = i > 0 && counts[i] == 0;
                string fg = active ? Ink : (zero ? "#7D818E" : colors[i]);
                var dotAndText = new StackPanel { Orientation = Orientation.Horizontal };
                if (i > 0)
                {
                    dotAndText.Children.Add(new Border
                    {
                        Width = 5.5,
                        Height = 5.5,
                        CornerRadius = new CornerRadius(3),
                        Background = B(zero ? "#555863" : colors[i]),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0)
                    });
                }
                dotAndText.Children.Add(T(titles[i] + " " + (i == 0 ? allBase.Count : counts[i]), fg, 12.5, active || (!zero && i > 0)));
                var btn = Btn(dotAndText, delegate
                {
                    healthFilter = (healthFilter == idx ? 0 : idx);
                    selectedStepNumber = -1;
                    ResetRows();
                }, active ? (i == 0 ? SelectActive : bgs[i]) : "#191A20");
                btn.ToolTip = tips[i];
                btn.Padding = new Thickness(9, 3, 9, 3);
                btn.MinHeight = 25;
                btn.Margin = new Thickness(0, 0, 5, 0);
                pills.Children.Add(btn);
            }
            barPanel.Children.Add(pills);
            return new Border
            {
                Background = B(Clear),
                Padding = new Thickness(2, 0, 4, 6),
                Margin = new Thickness(0, 0, 2, 2),
                Child = barPanel
            };
        }

        static FrameworkElement ExplainRow(string label, UIElement valueContent)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5) };
            var lb = T(label, Muted, 12, false);
            lb.Width = 78;
            lb.VerticalAlignment = VerticalAlignment.Top;
            lb.Margin = new Thickness(0, 1, 6, 0);
            DockPanel.SetDock(lb, Dock.Left);
            dp.Children.Add(lb);
            dp.Children.Add(valueContent);
            return dp;
        }

        static TextBlock InlineSegments(params string[] pairs)
        {
            var tb = new TextBlock
            {
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                VerticalAlignment = VerticalAlignment.Center
            };
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                string txt = pairs[i];
                string col = pairs[i + 1];
                if (String.IsNullOrEmpty(txt)) continue;
                bool bold = col != Muted && col != Text2;
                var run = new System.Windows.Documents.Run(txt) { Foreground = B(col) };
                if (bold) run.FontWeight = FontWeights.SemiBold;
                tb.Inlines.Add(run);
            }
            return tb;
        }

        static string FormatSpanMs(double ms)
        {
            if (ms <= 0) return "0 ms";
            return ms >= 1000.0
                ? (ms / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " s"
                : ms.ToString("0", CultureInfo.InvariantCulture) + " ms";
        }

        static FrameworkElement SegmentRow(string name, double? rate, long? ms, long? tokens, bool slow)
        {
            string note = JoinFields(tokens > 0 ? tokens.Value.ToString("N0") + " tok" : "", ms > 0 ? FormatSpanMs(ms.Value) : "");
            return ExplainRow(name, InlineSegments(
                rate.HasValue ? SpeedValue(rate.Value) : "未测到", !rate.HasValue ? Muted : slow ? Warm : Ink,
                rate.HasValue ? "  本机" : "", Text2,
                note.Length > 0 ? "  ·  " + note : "", Muted));
        }

        FrameworkElement BuildStepExplanationCore(DetailRow r, bool withActions)
        {
            var p = r.EffectiveInfo;
            bool neutral = p == null || (!p.HasAlert && StepHealth(p) == 0);

            string accent = neutral ? Accent : p.Level == 3 ? "#FF5D73" : p.Level == 2 ? "#FF9238" : p.Level == 1 ? "#F5C249" : "#2AC779";
            string bannerBg = neutral ? "#1B2230" : p.Level == 3 ? "#2D151E" : p.Level == 2 ? "#2B1D13" : p.Level == 1 ? "#282315" : "#13261E";
            string bannerBd = neutral ? "#314363" : p.Level == 3 ? "#78263B" : p.Level == 2 ? "#73421C" : p.Level == 1 ? "#665220" : "#21523C";

            var root = new StackPanel();

            var banner = new StackPanel();
            var headRow = new DockPanel();
            if (withActions)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
                var copyBtn = Choice("复制", false, delegate { CopyReport(Description(r)); });
                copyBtn.MinHeight = 23; copyBtn.Padding = new Thickness(8, 1, 8, 1);
                actions.Children.Add(copyBtn);
                var closeBtn = Choice("收起 ▲", false, delegate { selectedStepNumber = -1; Draw(); });
                closeBtn.MinHeight = 23; closeBtn.Padding = new Thickness(8, 1, 8, 1);
                closeBtn.Margin = new Thickness(4, 0, 0, 0);
                actions.Children.Add(closeBtn);
                DockPanel.SetDock(actions, Dock.Right);
                headRow.Children.Add(actions);
            }

            var titleWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            string badgeTitle = p == null ? ("步骤 #" + r.Number + " · 本机记录") : p.ExplainHeadlineBadge;
            titleWrap.Children.Add(PillBadge("● " + badgeTitle, accent, "#14161C", accent, 12.5, true));
            string headlineText = p == null
                ? "当前步骤仅记录到基础用量数据，以下为本机 Codex 日志统计。"
                : p.ExplainHeadlineConclusion;
            var conclusionTb = T("  " + headlineText, Ink, 13, true);
            conclusionTb.TextWrapping = TextWrapping.Wrap;
            conclusionTb.Margin = new Thickness(2, 1, 4, 1);
            titleWrap.Children.Add(conclusionTb);
            headRow.Children.Add(titleWrap);
            banner.Children.Add(headRow);

            if (p != null && p.HasAlert)
            {
                var highlights = p.BuildFocusHighlights();
                if (highlights.Count > 0)
                {
                    var chipWrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 1) };
                    foreach (var kv in highlights)
                    {
                        string chipFg = p.Level == 3 ? "#FF96A5" : p.Level == 2 ? "#FFC18C" : "#F8D889";
                        string chipBg = p.Level == 3 ? "#3A1824" : p.Level == 2 ? "#362113" : "#312915";
                        string chipBd = p.Level == 3 ? "#8A2C44" : p.Level == 2 ? "#804A1F" : "#6E5822";
                        var chipContent = InlineSegments(kv.Key + "：", chipFg, " " + kv.Value, Ink);
                        chipContent.FontSize = 12;
                        chipWrap.Children.Add(new Border
                        {
                            Background = B(chipBg),
                            BorderBrush = B(chipBd),
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(6),
                            Padding = new Thickness(8, 3, 9, 3),
                            Margin = new Thickness(0, 2, 6, 2),
                            Child = chipContent
                        });
                    }
                    banner.Children.Add(chipWrap);
                }
            }

            root.Children.Add(new Border
            {
                Background = B(bannerBg),
                BorderBrush = B(bannerBd),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 7),
                Child = banner
            });

            Call singleCall = r.Calls != null && r.Calls.Length == 1 ? r.Calls[0] : null;
            string rawFirstText = singleCall != null ? FirstDisplay(singleCall) : First(r.First);
            if (singleCall != null && p != null)
            {
                var twoCols = new UniformGrid { Columns = 2, Rows = 1 };
                var leftCol = new StackPanel { Margin = new Thickness(2, 0, 10, 0) };
                var rightCol = new StackPanel { Margin = new Thickness(10, 0, 2, 0) };
                var m = new StepMeasurements(singleCall);
                string plan = LocalPlan(singleCall);
                string tier = TierSummary(singleCall, p);

                leftCol.Children.Add(T("协议与上下文取证", Accent, 12, true));
                leftCol.Children.Add(ExplainRow("连接来源", InlineSegments(
                    p.CustomProvider ? ("第三方反代 · " + p.Provider) : "官方订阅直连", Ink)));

                if (!String.IsNullOrEmpty(p.RequestedModel) && !String.IsNullOrEmpty(p.ResponseModel) &&
                    !String.Equals(p.RequestedModel, p.ResponseModel, StringComparison.OrdinalIgnoreCase))
                {
                    leftCol.Children.Add(ExplainRow("模型核对", InlineSegments(
                        p.RequestedModel + " → " + p.ResponseModel, p.ModelMismatch ? Bad : Text2)));
                }

                if (plan.Length > 0)
                    leftCol.Children.Add(ExplainRow("订阅 / 额度", InlineSegments(plan, Ink)));

                if (tier.Length > 0)
                    leftCol.Children.Add(ExplainRow("档位与强度", InlineSegments(tier, p.TierBadge.EndsWith("→Std", StringComparison.Ordinal) ? Warm : Ink)));

                string idTag = String.IsNullOrEmpty(singleCall.ResponseId) ? "无 ID"
                    : singleCall.ResponseId.StartsWith("resp_", StringComparison.OrdinalIgnoreCase) ? "resp_ 原生标识"
                    : ("非 resp_ (" + (singleCall.ResponseId.Length <= 14 ? singleCall.ResponseId : singleCall.ResponseId.Substring(0, 12) + "…") + ")");
                string cipherCol = p.NonResponsesId ? Bad
                    : (singleCall.EncryptedReasoningBytes > 0 ? Good : (r.Reasoning >= 64 && singleCall.SawResponseItems ? Warm : Text2));
                leftCol.Children.Add(ExplainRow("推理与密文", InlineSegments(
                    "思考 " + r.Reasoning.ToString("N0") + " tok  ·  密文 " + StepProtocolInfo.FormatBytesShort(singleCall.EncryptedReasoningBytes) + "  ·  " + idTag,
                    cipherCol)));

                string cacheStr = Cache(r.Cached, r.Input) + "  (" + DetailQuantity(r.Cached) + " / " + DetailQuantity(r.Input) + ")";
                leftCol.Children.Add(ExplainRow("前缀缓存", InlineSegments(cacheStr, r.Input <= 0 ? Muted : r.Ratio >= 50 ? Good : Warm)));

                if (p.HasPrevStep)
                {
                    string deltaPrefix = p.InputDeltaFromPrev >= 0 ? "+" : "";
                    string deltaText = (p.SameTurnAsPrev ? "同轮较上步 " : "跨轮较上步 ") +
                        deltaPrefix + p.InputDeltaFromPrev.ToString("N0", CultureInfo.InvariantCulture) + " tok" +
                        (singleCall.ContextCompacted ? "（已压缩）" : "");
                    bool badDrop = !singleCall.ContextCompacted && p.SameTurnAsPrev && p.InputDeltaFromPrev <= -256 && p.SubKind == "记忆残血";
                    leftCol.Children.Add(ExplainRow("上下文变化", InlineSegments(deltaText, badDrop ? Bad : singleCall.ContextCompacted ? Warm : Text2)));
                }
                else if (singleCall.ContextCompacted)
                {
                    leftCol.Children.Add(ExplainRow("上下文变化", InlineSegments("本步前已执行本地压缩 (/compact)", Warm)));
                }

                leftCol.Children.Add(ExplainRow("取证边界", InlineSegments(
                    p.RecentProbeVerified ? "已关联主动探针验真结果" : "本机日志取证（未执行探针时档位为请求值）", Muted)));

                rightCol.Children.Add(T("本机速度与耗时", Accent, 12, true));
                string firstNote = m.LocalResponse && p.LocalFirstBaselineMs > 0 ? "  ·  会话中位 " + FormatSpanMs(p.LocalFirstBaselineMs.Value) : "";
                if (m.Response.HasValue)
                    rightCol.Children.Add(ExplainRow(m.ResponseLabel, InlineSegments(
                        FormatSpanMs(m.Response.Value * 1000), m.Response > 5 ? Warm : Ink, firstNote, Text2)));
                if (m.Text.HasValue)
                    rightCol.Children.Add(ExplainRow("本机首字", InlineSegments(FormatSpanMs(m.Text.Value * 1000), Ink)));
                else if (singleCall.FirstLabel == "工具" || singleCall.FirstLabel == "思考")
                    rightCol.Children.Add(ExplainRow("首字", InlineSegments(singleCall.FirstLabel == "工具" ? "工具调用，无正文" : "本步仅思考", Text2)));
                else if (!m.Response.HasValue)
                    rightCol.Children.Add(ExplainRow("首响 / 首字", InlineSegments("未测到", Muted)));

                if (m.ReasoningRate.HasValue || r.Reasoning > 0)
                    rightCol.Children.Add(SegmentRow("思考速率", m.ReasoningRate, m.ReasoningMs, r.Reasoning, p.SlowReasoning));
                if (m.TextRate.HasValue || (singleCall.FirstLabel != "工具" && singleCall.FirstLabel != "思考"))
                    rightCol.Children.Add(SegmentRow("正文流速", m.TextRate, m.TextMs, m.TextTokens, p.SlowText));

                string costNote = null;
                CallPrice(singleCall, out costNote);
                string totalTxt = First(r.Seconds) + "  ·  本步均速 " + SpeedValue(r.Speed) +
                    (r.Price.HasValue ? ("  ·  折算 " + Money(r.Price)) : "") +
                    (p.RecentWindowSteps >= 2 && p.RecentAbnormalSteps > 0 ? ("  ·  近窗掉速 " + p.RecentAbnormalSteps + "/" + p.RecentWindowSteps) : "");
                var total = ExplainRow("步骤总计", InlineSegments(totalTxt, Ink));
                total.ToolTip = costNote;
                rightCol.Children.Add(total);

                twoCols.Children.Add(leftCol);
                twoCols.Children.Add(rightCol);
                root.Children.Add(twoCols);
            }
            else
            {
                var fallbackInfo = T(p != null ? p.FormatTooltip() : (
                    "输入 " + r.Input.ToString("N0") + "（缓存 " + r.Cached.ToString("N0") + "）  ·  思考 " + r.Reasoning.ToString("N0") +
                    "  ·  其余输出 " + r.Other.ToString("N0") + "\n耗时 " + First(r.Seconds) + "  ·  首字 " + rawFirstText +
                    "  ·  本机含等待均速 " + SpeedValue(r.Speed) + "  ·  " + FirstExplanation(r)), Text2, 12.5);
                fallbackInfo.TextWrapping = TextWrapping.Wrap;
                fallbackInfo.LineHeight = 19;
                root.Children.Add(fallbackInfo);
            }

            return root;
        }

        ToolTip BuildStepRichToolTip(DetailRow r)
        {
            var eff = r.EffectiveInfo;
            var card = BuildStepExplanationCore(r, false);
            var footerHint = T(mode == 1 ? "单击该行可在表格内固定展开 / 复制完整数据" : "单击该轮可展开包含的各个步骤", Muted, 11.5);
            footerHint.Margin = new Thickness(2, 6, 0, 0);
            var wrap = new StackPanel { Width = 640 };
            wrap.Children.Add(card);
            wrap.Children.Add(footerHint);
            return new ToolTip
            {
                Background = B("#161820"),
                BorderBrush = B(eff != null && eff.HasAlert ? eff.ColorHex : "#3A3F4D"),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(11, 9, 11, 9),
                Content = wrap
            };
        }

        FrameworkElement BuildStepForensicDrawer(DetailRow r)
        {
            var eff = r.EffectiveInfo;
            bool hasRich = eff != null && (StepHealth(eff) > 0 || eff.HasAlert);
            string accent = !hasRich ? Accent : (eff.HasAlert ? eff.ColorHex : "#2AC779");
            var root = BuildStepExplanationCore(r, true);
            return new Border
            {
                Background = B("#15171E"),
                BorderBrush = B(accent),
                BorderThickness = new Thickness(3, 1, 1, 1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(11, 8, 11, 9),
                Margin = new Thickness(20, 2, 6, 7),
                Child = root
            };
        }

        static void AttachSpeedTip(FrameworkElement target, Func<FrameworkElement> content)
        {
            var tip = new ToolTip
            {
                Background = B("#1B1D24"),
                Foreground = B(Ink),
                BorderBrush = B("#3B404D"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 11, 14, 12)
            };
            target.ToolTip = tip;
            target.ToolTipOpening += delegate { tip.Content = content(); };
            ToolTipService.SetInitialShowDelay(target, 180);
            ToolTipService.SetShowDuration(target, 30000);
        }

        static DockPanel SpeedTipLine(string label, string value, bool title = false)
        {
            var line = new DockPanel { Margin = new Thickness(0, title ? 0 : 5, 0, 0) };
            var number = T(value, title ? "#8FBEFF" : value == "未测到" ? Muted : Ink, title ? 18 : 13.5, true);
            DockPanel.SetDock(number, Dock.Right);
            line.Children.Add(number);
            line.Children.Add(T(label, title ? Ink : Text2, title ? 14 : 13, title));
            return line;
        }

        static string SpeedSeconds(double seconds)
        {
            if (seconds > 0 && seconds < 0.01) return (seconds * 1000).ToString("0.#", CultureInfo.InvariantCulture) + " 毫秒";
            return seconds.ToString("0.00", CultureInfo.InvariantCulture) + " 秒";
        }

        static StackPanel AverageTip(string title, long output, double seconds, double average)
        {
            var body = new StackPanel { Width = 268 };
            body.Children.Add(SpeedTipLine(title, SpeedValue(average), true));
            var note = T(seconds > 0 ? "输出 " + output.ToString("N0", CultureInfo.InvariantCulture) + " 个 Token · 用时 " + SpeedSeconds(seconds) + "（含等待）"
                : "未记录有效耗时，无法计算均速。", Text2, 12);
            note.Margin = new Thickness(0, 4, 0, 0);
            note.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(note);
            return body;
        }

        static void AddSpeedPart(Panel panel, string name, double? value, bool local, bool isRate)
        {
            string text = !value.HasValue ? "未测到" : isRate ? SpeedValue(value.Value) : SpeedSeconds(value.Value);
            panel.Children.Add(SpeedTipLine(name + (local ? "（本机）" : ""), text));
        }

        internal static FrameworkElement StepSpeedTip(Call c)
        {
            if (c == null) return T("完成一次调用后，这里会显示本步均速。", Text2, 13);
            var m = new StepMeasurements(c);
            var body = AverageTip("本步均速", c.Output, c.Seconds, StepAverage(c));
            body.Children.Add(new Border { Height = 1, Background = B("#363A44"), Margin = new Thickness(0, 10, 0, 3) });
            AddSpeedPart(body, "正文流速", m.TextRate, m.LocalTextRate, true);
            AddSpeedPart(body, "思考速率", m.ReasoningRate, m.LocalReasoningRate, true);
            AddSpeedPart(body, "首响", m.Response, m.LocalResponse, false);
            AddSpeedPart(body, "首字", m.Text, m.LocalText, false);
            return body;
        }

        static FrameworkElement TurnSpeedTip(DetailRow row)
        {
            var timed = row.Calls.Where(c => c.Seconds > 0).ToArray();
            var body = AverageTip("本轮均速", timed.Sum(c => c.Output), row.Seconds, row.Speed);
            body.Children.Add(SpeedTipLine("已计时步骤", timed.Length + " / " + row.Calls.Length));
            return body;
        }

        string CleanRowFirst(DetailRow r)
        {
            var c = r.Calls[0];
            var m = new StepMeasurements(c);
            if (m.Response.HasValue) return m.ResponseText;
            if (m.Text.HasValue) return (textTimesOnly ? "" : "首字 ") + m.TextValue;
            return c.FirstResponseFromTool ? "工具" : String.IsNullOrEmpty(c.FirstLabel) ? Dash : c.FirstLabel;
        }

        static bool HasLocalMetadata(Call c)
        {
            return !String.IsNullOrWhiteSpace(c.PlanType) || c.PrimaryUsedPct.HasValue ||
                !String.IsNullOrWhiteSpace(c.ServiceTier) || !String.IsNullOrWhiteSpace(c.Effort);
        }

        static string TierName(string tier)
        {
            switch ((tier ?? "").Trim().ToLowerInvariant())
            {
                case "priority": case "fast": return "Fast";
                case "standard": case "default": return "Std";
                case "ultrafast": return "Ultrafast";
                default: return (tier ?? "").Trim();
            }
        }

        static string JoinFields(params string[] fields)
        {
            return String.Join(" · ", fields.Where(v => !String.IsNullOrWhiteSpace(v)));
        }

        static string LocalPlan(Call c)
        {
            return JoinFields(
                (c.PlanType ?? "").ToUpperInvariant(),
                c.PrimaryUsedPct.HasValue
                    ? ("窗口额度已用 " + c.PrimaryUsedPct.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%")
                    : "");
        }

        static string TierSummary(Call c, StepProtocolInfo p)
        {
            string requested = TierName(p != null && !String.IsNullOrEmpty(p.ClientTier) ? p.ClientTier : c.ServiceTier);
            string reported = TierName(p == null ? c.ReportedServiceTier : p.ReportedTier);
            string effort = p != null && !String.IsNullOrEmpty(p.RequestedEffort) ? p.RequestedEffort : c.Effort;
            return JoinFields(
                requested == "" ? "" : ("请求 " + requested),
                reported == "" || reported == requested ? "" : ("实测 " + reported),
                String.IsNullOrEmpty(effort) ? "" : ("思考强度 " + effort));
        }

        string StatusTextForRow(DetailRow row)
        {
            var signal = row.EffectiveInfo;
            if (signal == null) return Dash;
            var c = row.Calls[0];
            if (signal.HasAlert) return signal.CapsuleText;
            string head = StepHealth(signal) == 1 ? signal.CapsuleText : "";
            string text = JoinFields(head, (c.PlanType ?? "").ToUpperInvariant(), signal.TierBadge, c.Effort);
            return text.Length == 0 ? "本机记录" : text;
        }

        FrameworkElement DetailLine(DetailRow r, int n, bool byTurn, bool prev, bool next, int newest, bool nested = false)
        {
            bool header = r == null;
            bool rail = !byTurn && rails && (nested || sortKey <= 1);
            bool showStatusCol = showProtocol && !byTurn && hasStatusRows;
            var activeP = header || byTurn ? null : r.EffectiveInfo;
            var names = ColumnNames(byTurn);
            string modelCell = header ? "" : r.Model;
            if (!header && !byTurn && activeP != null && activeP.ModelMismatch && !String.IsNullOrEmpty(activeP.ResponseModel))
                modelCell = activeP.RequestedModel + " → " + activeP.ResponseModel;
            string rawFirst = header ? "" : (byTurn ? First(r.First) : CleanRowFirst(r));
            string speedCell = header ? "" : SpeedValue(r.Speed);
            string protoCell = header || byTurn ? "" : StatusTextForRow(r);
            string[] values = header ? names : new[]{
                byTurn?"第 "+r.Turn+" 轮":"#"+r.Number, CallTime(r.Time),modelCell,speedCell,rawFirst,TokenTriple(r),
                Cache(r.Cached,r.Input),Money(r.Price),First(r.Seconds),Count(r.Input+r.Output), protoCell};
            bool isSelected = !header && !byTurn && selectedStepNumber == r.Number;
            string fill = header ? "#16171B" : isSelected ? "#1F2736" : nested ? "#171B23" : n % 2 == 0 ? "#1A1B20" : "#1E2026";
            double? effFirstSec = header ? null : EffectiveFirstSeconds(r);
            bool firstAlert = !header && activeP != null && activeP.Warnings != null && activeP.Warnings.Any(w => w.Code == "local_high_ttfe");
            string firstColor = header ? Ink : (firstAlert || effFirstSec > 5.0 ? Warm : (rawFirst == "工具" || rawFirst == "思考" || rawFirst == "缺计时" || rawFirst == Dash ? "#9A9EAA" : "#EAECEF"));
            string speedCol = (!header && activeP != null && (activeP.SlowReasoning || activeP.SlowText)) ? Warm : Ink;
            string[] colors = header ? null : new[]{
                Ink,
                "#AFB3C0",
                (activeP != null && activeP.ModelMismatch) ? Bad : ((activeP != null && activeP.TierBadge.EndsWith("→Std", StringComparison.Ordinal)) ? Warm : Ink),
                speedCol,
                firstColor,
                "#ECEEF5",
                r.Input<=0?Muted:r.Ratio==0?Bad:r.Ratio<50?Warm:r.Ratio<80?"#38BCED":"#1FC772",
                r.Price>=1?Bad:r.Price>=.1m?Warm:Ink,
                Ink,
                Ink,
                activeP==null?Muted:(activeP.HasAlert?activeP.ColorHex:(StepHealth(activeP)==1?"#66C992":Muted))};
            if (activeP != null && activeP.HasAlert) colors[0] = activeP.ColorHex;
            var row = new Grid { Height = header ? 36 : new[] { 33, 38, 43 }[themeSize], Background = B(fill), SnapsToDevicePixels = true };
            double font = header ? 13.5 : new[] { 13, 14.5, 16 }[themeSize];
            for (int i = 0; i < names.Length; i++)
            {
                if (i < 10 && hiddenColumns.Contains(i)) continue;
                if (i == 10 && !showStatusCol) continue;
                int key = i, column = row.ColumnDefinitions.Count;
                int width = ColWidths[i] + (i == 0 && !rail && !byTurn ? -12 : 0);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
                var wrap = new Grid { Background = B(Clear) };
                if (i == 0 && !header && rail) wrap.Children.Add(Timeline(prev, next, r.Turn == newest, true));
                if (i == 0 && activeP != null && activeP.HasAlert)
                    wrap.Children.Add(new Border { Background = B(activeP.ColorHex), Width = 3, Height = 18, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left });
                if (i == 0 && !header && byTurn)
                {
                    var arrow = Icons.Make("chevron-down", 14, B(Text2));
                    arrow.HorizontalAlignment = HorizontalAlignment.Left; arrow.Margin = new Thickness(4, 0, 0, 0);
                    if (!expandedTurns.Contains(r.Turn)) arrow.LayoutTransform = new RotateTransform(-90);
                    wrap.Children.Add(arrow);
                }
                if (!header && i == 10 && activeP != null && activeP.HasAlert)
                {
                    string stBg = activeP.Level == 3 ? "#361823" : activeP.Level == 2 ? "#321F13" : "#2C2414";
                    string stBd = activeP.Level == 3 ? "#822940" : activeP.Level == 2 ? "#78451D" : "#685220";
                    var pill = PillBadge("● " + values[i], activeP.ColorHex, stBg, stBd, 12.5, true);
                    pill.Margin = new Thickness(8, 0, 4, 0);
                    wrap.Children.Add(pill);
                }
                else
                {
                    string hover = header ? "#C2C6D2" : colors[i];
                    bool highlighted = header && sortKey == key;
                    bool semiBold = header || i == 2 || i == 10;
                    var t = T(values[i] + (highlighted ? (descending ? " ↓" : " ↑") : ""), highlighted ? Accent : hover, i == 10 && !header ? 13.5 : (i == 1 && !header ? font - 0.5 : font), semiBold);
                    if (!header && (i == 3 || i == 6 || i == 7)) t.FontWeight = FontWeights.Bold;
                    if (header) t.FontWeight = FontWeights.SemiBold;
                    if (!header && values[i] == Dash) t.Foreground = B(Muted);
                    Thickness cellPad = i == 0 && (rail || byTurn) ? new Thickness(23, 0, 6, 0) :
                        i == 7 ? new Thickness(4, 0, 12, 0) :
                        i == 10 ? new Thickness(8, 0, 6, 0) :
                        new Thickness(5, 0, 6, 0);
                    var fitted = new Viewbox
                    {
                        Stretch = Stretch.Uniform,
                        StretchDirection = StretchDirection.DownOnly,
                        Margin = cellPad,
                        HorizontalAlignment = i == 7 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    fitted.Child = t;
                    wrap.Children.Add(fitted);
                }
                if (!header && i == 3)
                    AttachSpeedTip(wrap, () => byTurn ? TurnSpeedTip(r) : StepSpeedTip(r.Calls[0]));
                if (header)
                {
                    wrap.ToolTip = new[]{
                        "原始日志顺序（点击行展开取证详情）",
                        "本机调用时间",
                        "请求模型（若发生模型失配将显示 请求 → 响应）",
                        byTurn?"本轮均速按已计时步骤的总输出和总耗时计算，包含等待时间。":"本步均速包含等待时间。悬停在数字上，可查看正文流速、思考速率、首响和首字。",
                        byTurn?"本轮已记录首字的平均时间":textTimesOnly?"本步到第一条正文的时间。工具步骤没有正文首字。":"优先显示本机首响，仅有首字时单独标明。悬停速度可查看分段计时。",
                        "上下文按本步输入估算，包含缓存。其余为扣除思考后的输出。",
                        "缓存输入 ÷ 全部输入",
                        "默认按 OpenAI 官网 API 价格（含缓存折扣、Fast 2× 与 >272K 长上下文阶梯）自动折算；可在控制中心自定义覆盖",
                        "已计时的调用耗时之和",
                        "输入与输出合计",
                        "客户端日志健康取证结论、套餐与档位标记"}[i];
                    if (i < 10)
                    {
                        wrap.Cursor = System.Windows.Input.Cursors.Hand;
                        wrap.MouseLeftButtonUp += (s, e) => SortDetails(key);
                    }
                }
                Grid.SetColumn(wrap, column); row.Children.Add(wrap);
            }
            if (header) return row;
            row.Cursor = System.Windows.Input.Cursors.Hand;
            row.MouseEnter += delegate { row.Background = B("#232D3F"); };
            row.MouseLeave += delegate { row.Background = B(fill); };
            row.ToolTip = BuildStepRichToolTip(r);
            ToolTipService.SetInitialShowDelay(row, 240);
            ToolTipService.SetShowDuration(row, 30000);
            row.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (byTurn)
                {
                    if (!expandedTurns.Remove(r.Turn)) expandedTurns.Add(r.Turn);
                    Draw();
                }
                else
                {
                    selectedStepNumber = (selectedStepNumber == r.Number ? -1 : r.Number);
                    Draw();
                }
            };
            return row;
        }

        void OpenColumnMenu(Button button)
        {
            var content = new StackPanel();
            var names = ColumnNames(mode == 0);
            bool hasDiag = hasStatusRows;
            for (int i = 1; i < names.Length; i++)
            {
                if (i == 10 && !hasDiag) continue;
                int k = i;
                bool on = i == 10 ? showProtocol : !hiddenColumns.Contains(i);
                var item = PopItem(names[i], on, delegate
                {
                    if (k == 10) showProtocol = !showProtocol;
                    else if (!hiddenColumns.Remove(k) && hiddenColumns.Count < 8) hiddenColumns.Add(k);
                    int sortedColumn = sortKey == SortQueue ? 4 : sortKey == SortText || sortKey == SortReasoning ? 3 : sortKey;
                    if (sortedColumn == k || k == 10 && sortedColumn == 3) { sortKey = -1; descending = true; }
                    SaveViewOptions(); Draw();
                });
                if (on && i != 10 && hiddenColumns.Count >= 8) item.IsEnabled = false;
                content.Children.Add(item);
            }
            content.Children.Add(PopItem("切换 Token 组合", false, delegate { tokenFormat = (tokenFormat + 1) % 3; SaveViewOptions(); Draw(); }));
            content.Children.Add(PopItem("恢复默认列", false, delegate { hiddenColumns.Clear(); hiddenColumns.Add(8); hiddenColumns.Add(9); tokenFormat = 0; showProtocol = true; sortKey = -1; descending = true; SaveViewOptions(); Draw(); }));
            Pop(button, content);
        }

        void OpenDetailMenu(Button button, List<DetailRow> selected)
        {
            var menu = new StackPanel();
            menu.Children.Add(PopItem("搜索与筛选", searchVisible, () =>
            {
                searchVisible = !searchVisible;
                if (!searchVisible) { stepQuery = ""; quick = 0; }
                ResetRows();
                if (searchVisible && queryBox != null) queryBox.Focus();
            }));
            menu.Children.Add(PopItem("自定义列…", false, () => OpenColumnMenu(button)));
            menu.Children.Add(PopItem("轮次时间线", rails, () => { rails = !rails; SaveViewOptions(); Draw(); }));
            if (mode == 0) menu.Children.Add(PopItem("展开全部轮次", expandedRows, () =>
            {
                expandedRows = !expandedRows; expandedTurns.Clear();
                if (expandedRows) foreach (var item in selected) expandedTurns.Add(item.Turn);
                Draw();
            }));
            menu.Children.Add(PopItem("重置排序与筛选", false, () => { ResetSessionViews(); ResetRows(); }));
            AddExports(menu, selected);
            Pop(button, menu);
        }

        void StepSearch(StackPanel host)
        {
            var line = new DockPanel { Margin = new Thickness(1, 0, 5, 7) };
            var clear = Choice("清除筛选", false, () => { stepQuery = ""; quick = 0; healthFilter = 0; models.Clear(); selectedStepNumber = -1; searchVisible = false; ResetRows(); });
            DockPanel.SetDock(clear, Dock.Right); line.Children.Add(clear);
            var current = Choice("筛选 · " + QuickLabels[quick], quick != 0, delegate { });
            current.Click += delegate
            {
                var menu = new StackPanel();
                bool hasAlertsFilter = HasRichLocalDiagnostics();
                for (int i = 0; i < QuickLabels.Length - (hasAlertsFilter ? 0 : 1); i++)
                {
                    int index = i;
                    menu.Children.Add(PopItem(QuickLabels[i], quick == i, () => { quick = index; ResetRows(); }));
                }
                Pop(current, menu);
            };
            DockPanel.SetDock(current, Dock.Right); line.Children.Add(current);
            queryBox = new TextBox
            {
                Text = stepQuery,
                Padding = new Thickness(8, 4, 8, 4),
                Background = B("#26262B"),
                Foreground = B(Ink),
                CaretBrush = B(Ink),
                FontSize = 14,
                BorderThickness = new Thickness(1),
                BorderBrush = B("#44454B"),
                ToolTip = "搜索步序、日期、时间、模型或状态。按 Enter 应用，Esc 关闭。"
            };
            var hint = T("搜索步序、日期、时间、模型或健康状态", Muted, 14);
            hint.IsHitTestVisible = false; hint.Margin = new Thickness(10, 0, 0, 0);
            hint.Visibility = stepQuery.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var field = new Grid();
            field.Children.Add(queryBox); field.Children.Add(hint);
            queryBox.TextChanged += (s, e) =>
            {
                stepQuery = ((TextBox)s).Text; hint.Visibility = stepQuery.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                shown = 100; scroller.ScrollToHome(); RenderDetailContent(host);
            };
            queryBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape) { stepQuery = ""; quick = 0; searchVisible = false; ResetRows(); e.Handled = true; }
                else if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; ResetRows(); }
            };
            line.Children.Add(field);
            host.Children.Add(line);
        }

        void Details()
        {
            if (viewSession != data.Id) { ResetSessionViews(); viewSession = data.Id; }
            bool hasDiag = HasRichLocalDiagnostics();
            if (!hasDiag)
            {
                if (quick == 8) quick = 0;
                healthFilter = 0;
            }
            if ((!hasDiag || !showProtocol || mode != 1) && sortKey >= SortReasoning) { sortKey = -1; descending = true; }
            models.RemoveWhere(m => !data.Calls.Any(c => c.Model == m));
            var host = new StackPanel();
            heading.Content = host;
            if (searchVisible) StepSearch(host);
            RenderDetailContent(host);
        }

        void RenderDetailContent(StackPanel host)
        {
            bar.Children.Clear(); body.Children.Clear();
            while (host.Children.Count > (searchVisible ? 1 : 0)) host.Children.RemoveAt(host.Children.Count - 1);
            var baseRows = FilteredDetailsBase();
            textTimesOnly = !baseRows.Any(r => new StepMeasurements(r.Calls[0]).Response.HasValue);
            bool hasDiag = baseRows.Any(r => StepHealth(r.EffectiveInfo) > 0);
            hasStatusRows = hasDiag || baseRows.Any(r => HasLocalMetadata(r.Calls[0]));
            if (!hasDiag || healthFilter < 0 || healthFilter > 4) healthFilter = 0;
            var selected = (!hasDiag || healthFilter == 0) ? baseRows : baseRows.Where(MatchesHealthFilter).ToList();
            var more = DotsButton(); detailMore = more;
            more.Margin = new Thickness(8, 0, 0, 0); more.Click += delegate { OpenDetailMenu(more, selected); };
            DockPanel.SetDock(more, Dock.Right); bar.Children.Add(more);
            var model = Models(null, m => { if (m == null) models.Clear(); else if (!models.Remove(m)) models.Add(m); ResetRows(); }, true);
            DockPanel.SetDock(model, Dock.Right); bar.Children.Add(model);
            bar.Children.Add(Segments(new[] { "按轮", "按步查看 (" + selected.Count + ")", "总汇总" }, mode, j => { mode = j; sortKey = -1; descending = true; ResetRows(); }, 17));
            if (hasDiag && mode == 1) host.Children.Add(BuildStepHealthSummaryBar(baseRows));
            if (selected.Count == 0) { StatNote("没有匹配的调用记录。"); return; }
            if (mode == 2) { DetailSummary(selected); return; }
            bool byTurn = mode == 0;
            host.Children.Add(DetailLine(null, 0, byTurn, false, false, 0));
            int recent = selected.Last().Turn;
            var turns = byTurn ? selected.ToLookup(r => r.Turn) : null;
            var rows = byTurn ? turns.Select(g => Compose(g.Select(r => r.Calls[0]).ToArray(), g.Last().Number, g.Key)).ToList() : selected.ToList();
            rows.Sort(DetailOrder);
            for (int i = 0; i < Math.Min(shown, rows.Count); i++)
            {
                var r = rows[i];
                var line = DetailLine(r, i, byTurn, i > 0 && rows[i - 1].Turn == r.Turn, i + 1 < rows.Count && rows[i + 1].Turn == r.Turn, recent);
                if (!byTurn && selectedStepNumber == r.Number)
                {
                    var wrapStack = new StackPanel();
                    wrapStack.Children.Add(line);
                    wrapStack.Children.Add(BuildStepForensicDrawer(r));
                    body.Children.Add(wrapStack);
                }
                else if (!byTurn || !expandedTurns.Contains(r.Turn))
                {
                    body.Children.Add(line);
                }
                else
                {
                    var detail = new StackPanel();
                    detail.Children.Add(line);
                    var items = turns[r.Turn].Reverse().ToArray();
                    for (int j = 0; j < items.Length; j++) detail.Children.Add(DetailLine(items[j], j, false, j > 0, j + 1 < items.Length, recent, true));
                    body.Children.Add(detail);
                }
            }
            if (rows.Count > shown) body.Children.Add(Choice("加载更多  ·  剩余 " + (rows.Count - shown) + " 条", true, () => { shown += 100; Draw(); }));
        }

        void Settings()
        {
            body.Children.Add(StatTitle("自动刷新", "会话用量与健康取证来自本机 Codex 日志"));
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (int sec in new[] { 1, 2, 5, 10 })
            {
                int period = sec;
                controls.Children.Add(Choice(sec + " 秒", interval == sec, () => { interval = period; timer.Interval = TimeSpan.FromSeconds(period); SaveViewOptions(); Draw(); }));
            }
            if (!following) controls.Children.Add(Choice("窗口置顶", w.Topmost, () => { w.Topmost = !w.Topmost; Draw(); }));
            controls.Children.Add(Choice(following ? "收起面板" : "折叠为悬浮条", false, ToggleSmall));
            body.Children.Add(controls);
            FollowControls();
            CapsuleSettings();
            StatNote((following ? "" : "双击标题栏切换大小，悬浮条默认置顶。") + "顶部下拉框可选择当前窗口或固定历史会话。");

            body.Children.Add(new Border { Height = 1, Background = B("#32343C"), Margin = new Thickness(6, 12, 8, 12) });
            body.Children.Add(StatTitle("明细显示", "表头可排序，点击明细行展开取证详情"));
            var styleLine = new WrapPanel { Margin = new Thickness(6, 0, 6, 10) };
            for (int i = 0; i < 3; i++)
            {
                int sz = i;
                styleLine.Children.Add(Choice(new[] { "紧凑", "标准", "大号" }[i], themeSize == i, delegate { themeSize = sz; SaveViewOptions(); Draw(); }));
            }
            styleLine.Children.Add(Choice("轮次时间线", rails, delegate { rails = !rails; SaveViewOptions(); Draw(); }));
            styleLine.Children.Add(Choice("隐藏零用量", hideZero, delegate { hideZero = !hideZero; SaveViewOptions(); Draw(); }));
            if (data.Calls.Length > 0) styleLine.Children.Add(Choice("自定义列", false, delegate { page = 2; scroller.ScrollToHome(); Draw(); if (data.Calls.Length > 0) OpenColumnMenu(detailMore); }));
            body.Children.Add(styleLine);
            CapabilityControls();
            WireProbeControls();
            body.Children.Add(new Border { Height = 1, Background = B("#32343C"), Margin = new Thickness(6, 8, 8, 10) });
            RenderVersionUpdateSection();

            if (data.Calls.Length == 0) return;
            body.Children.Add(new Border { Height = 1, Background = B("#32343C"), Margin = new Thickness(6, 12, 8, 12) });
            body.Children.Add(StatTitle("费用估算", "默认按 OpenAI 官网价自动折算（美元 / 百万 Token）"));
            if (!data.Calls.Any(c => c.Model == editing)) editing = data.Calls.Last().Model;
            var choose = Models(editing, m => { editing = m; Draw(); }, false);
            choose.HorizontalAlignment = HorizontalAlignment.Left;
            body.Children.Add(choose);
            var offRate = ResolveOfficialRate(editing);
            if (offRate != null && !prices.ContainsKey(editing))
            {
                string offDesc = "当前使用 OpenAI 官网价 (" + offRate.CanonicalId + ")：标准档 输入 $" +
                    offRate.StdIn.ToString("0.##", CultureInfo.InvariantCulture) + " / 缓存 $" +
                    offRate.StdCached.ToString("0.###", CultureInfo.InvariantCulture) + " / 输出 $" +
                    offRate.StdOut.ToString("0.##", CultureInfo.InvariantCulture) +
                    "  ·  Fast 高速档 2×" + (offRate.LongThreshold > 0 ? "  ·  >272K 长上下文 输入2× / 输出1.5×" : "");
                var offTip = T(offDesc, Green, 12.5);
                offTip.Margin = new Thickness(6, 5, 6, 2);
                offTip.TextWrapping = TextWrapping.Wrap;
                body.Children.Add(offTip);
            }
            var grid = new UniformGrid { Rows = 1, Columns = 4, Margin = new Thickness(0, 6, 5, 0) };
            decimal[] p;
            prices.TryGetValue(editing, out p);
            var boxes = new TextBox[3];
            for (int i = 0; i < 3; i++)
            {
                var pair = new StackPanel { Margin = new Thickness(5, 2, 6, 2) };
                pair.Children.Add(T(new[] { "未缓存输入", "缓存输入", "总输出" }[i], Text2, 13));
                boxes[i] = new TextBox
                {
                    Text = p == null ? "" : p[i].ToString(CultureInfo.InvariantCulture),
                    Background = B("#101114"),
                    Foreground = B(Ink),
                    CaretBrush = B(Ink),
                    BorderBrush = B("#464B58"),
                    Padding = new Thickness(7, 4, 7, 4),
                    Margin = new Thickness(0, 5, 0, 0),
                    Height = 30
                };
                pair.Children.Add(boxes[i]);
                grid.Children.Add(pair);
            }
            var message = T("", Green, 13);
            message.Margin = new Thickness(6, 6, 6, 0);
            var save = Choice("保存自定义覆盖", true, () =>
            {
                var v = ParsePrices(boxes.Select(b => b.Text).ToArray());
                bool clear = boxes.All(b => String.IsNullOrWhiteSpace(b.Text));
                message.Foreground = B("#F4B256");
                if (!clear && v == null) { message.Text = "请填写三项非负数字，小数点用 ."; return; }
                var next = new Dictionary<string, decimal[]>(prices);
                if (clear) next.Remove(editing); else next[editing] = v;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(priceFile));
                    File.WriteAllLines(priceFile, next.Select(k => k.Key + "\t" + String.Join("\t", k.Value.Select(x => x.ToString(CultureInfo.InvariantCulture)))));
                }
                catch (Exception) { message.Text = "保存失败，请检查本地目录权限"; return; }
                if (clear) prices.Remove(editing); else prices[editing] = v;
                historyRows = null;
                message.Foreground = B(Green);
                message.Text = clear ? "已恢复该模型的 OpenAI 官网自动计价" : "已保存自定义单价覆盖";
            });
            save.VerticalAlignment = VerticalAlignment.Bottom;
            save.Margin = new Thickness(6, 0, 6, 2);
            grid.Children.Add(save);
            body.Children.Add(grid); body.Children.Add(message);
            StatNote("默认内置 OpenAI 官网 API 价格（自动识别缓存命中、Fast 2× 与 >272K 长上下文阶梯，折算订阅消耗的等值 API 金额）。填写上方单价可自定义覆盖，清空保存即恢复官网价。");
            StatNote("本步均速含等待时间，悬停速度数字可查看正文流速与思考速率。");
        }

        void RenderVersionUpdateSection()
        {
            string checkedNote = updater.LastCheckedLocal != DateTime.MinValue
                ? ("最近检查  " + updater.LastCheckedLocal.ToString("HH:mm:ss"))
                : (updater.HasConfiguredSource
                    ? "支持检测 GitHub Releases 最新发行版"
                    : "本地构建 · 可配置 GitHub Releases 更新源");
            body.Children.Add(StatTitle("版本更新", checkedNote));

            var matrix = new UniformGrid { Rows = 1, Columns = 2, Margin = new Thickness(6, 2, 6, 8) };

            var metric = new StackPanel();
            metric.Children.Add(T("费用与速率", Muted, 12.5));
            string priceBadge = prices.Count > 0 ? ("官网价 + " + prices.Count + " 项自定义") : "已启用 OpenAI 官网自动计价";
            metric.Children.Add(T(priceBadge + "  ·  悬停速度看净速", Ink, 14, true));
            matrix.Children.Add(new Border
            {
                Background = B("#202024"),
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 0, 5, 0),
                Padding = new Thickness(12, 9, 12, 9),
                Child = metric
            });

            var verStack = new StackPanel();
            verStack.Children.Add(T("当前版本", Muted, 12.5));
            string verDisplay = updater.HasUpdate
                ? ("v" + PulseUpdater.CurrentVersion + "  →  v" + updater.LatestVersion)
                : ("v" + PulseUpdater.CurrentVersion);
            var verVal = T(verDisplay, updater.HasUpdate ? Green : Ink, 14.5, true);
            verVal.Margin = new Thickness(0, 3, 0, 0);
            verStack.Children.Add(verVal);
            var verCell = new Border
            {
                Background = B("#1E2027"),
                BorderBrush = B(updater.HasUpdate ? "#25664E" : "#313540"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(5, 0, 0, 0),
                Cursor = System.Windows.Input.Cursors.Arrow,
                Child = verStack
            };
            matrix.Children.Add(verCell);
            body.Children.Add(matrix);

            string errMsg = updater.ErrorMessage;
            string statusMsg = updater.StatusMessage;
            if (!String.IsNullOrEmpty(errMsg) || !String.IsNullOrEmpty(statusMsg))
            {
                bool isErr = !String.IsNullOrEmpty(errMsg);
                var alertRow = new DockPanel();
                var dismiss = Btn(Icons.Make("x", 13, B(isErr ? "#FF8B9E" : "#9BC4FF")), delegate { updater.DismissAlert(); });
                dismiss.MinHeight = 22;
                dismiss.Padding = new Thickness(5, 2, 5, 2);
                DockPanel.SetDock(dismiss, Dock.Right);
                alertRow.Children.Add(dismiss);
                var alertText = T(isErr ? errMsg : statusMsg, isErr ? "#FF8B9E" : "#9CE6C6", 12.5);
                alertText.TextWrapping = TextWrapping.Wrap;
                alertText.VerticalAlignment = VerticalAlignment.Center;
                alertRow.Children.Add(alertText);
                body.Children.Add(new Border
                {
                    Background = B(isErr ? "#2B161C" : "#132924"),
                    BorderBrush = B(isErr ? "#9E3749" : "#25664E"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 6, 6, 6),
                    Margin = new Thickness(6, 0, 6, 8),
                    Child = alertRow
                });
            }

            var modeRow = new DockPanel { Margin = new Thickness(4, 2, 6, 2) };
            Button actionBtn;
            if (updater.State == "updating")
            {
                actionBtn = Btn(Caption("refresh-cw", "升级中…", Blue, 13, true), delegate { }, BlueBg);
                actionBtn.IsEnabled = false;
            }
            else if (updater.State == "checking")
            {
                actionBtn = Btn(Caption("refresh-cw", "检查中…", Text2, 13), delegate { }, "#25272E");
                actionBtn.IsEnabled = false;
            }
            else if (updater.HasUpdate)
            {
                actionBtn = Btn(Caption("download", "升级至 v" + updater.LatestVersion, Green, 13, true),
                    delegate { updater.PerformUpgradeAsync(true); }, GreenBg);
            }
            else
            {
                actionBtn = Btn(Caption("refresh-cw", "检查 GitHub 更新", Text2, 13),
                    delegate { updater.CheckForUpdatesAsync(true); }, "#25272E");
            }
            actionBtn.Padding = new Thickness(11, 4, 11, 4);
            DockPanel.SetDock(actionBtn, Dock.Right);
            modeRow.Children.Add(actionBtn);

            var modeButtons = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (string mKey in new[] { "auto", "manual", "off" })
            {
                string targetMode = mKey;
                modeButtons.Children.Add(Choice(PulseUpdater.ModeDisplayLabel(targetMode), updater.Mode == targetMode,
                    delegate { updater.SetMode(targetMode); Draw(); }));
            }
            modeRow.Children.Add(modeButtons);
            body.Children.Add(modeRow);
            StatNote("从已配置的 GitHub Releases 核对 SHA-256 校验值，备份旧版并平滑重启；默认未配置远端更新源时保持静默零请求。");
        }
    }
}
