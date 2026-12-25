using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Pulse
{
    public sealed class BlindProbeEvaluation
    {
        public string Status = ""; // "pass" | "warn" | "fail" | "tool_cheat" | "manual" | "invalid"
        public int Score = -1;
        public int Total = 6;
        public int Level; // 0 = Pass, 2 = Warn, 3 = Fail
        public string Summary = "";
        public string Detail = "";
        public string MatchedResponseId = "";
        public int MatchedStepNumber;
        public ActiveProbeVerdict Verdict;
    }

    // Cognitive Blind Probe v2: 6 deterministic coupled state-tracking integer generators.
    // Zero network requests are sent automatically; user pastes prompt into Codex/ChatGPT.
    public sealed class CheckSet
    {
        public readonly string Prompt;
        public readonly int[] Expected;
        public readonly string Code;
        public DateTime IssuedAtUtc;
        public bool Scored;
        public bool AutoMatched;
        public string LastMatchedResponseId = "";

        public CheckSet(int seed) : this(seed, DateTime.UtcNow) { }

        public CheckSet(int seed, DateTime issuedAtUtc)
        {
            IssuedAtUtc = issuedAtUtc;
            var rng = new Random(seed);
            Code = rng.Next(100000, 1000000).ToString(CultureInfo.InvariantCulture);

            // Q1: 12-Step Branching Dual-Register Modulo Machine
            int x0 = rng.Next(7, 35), y0 = rng.Next(9, 41), c1 = rng.Next(3, 9), c2 = rng.Next(5, 13);
            int x = x0, y = y0;
            for (int t = 1; t <= 12; t++)
            {
                int nx, ny;
                if ((x + y + t) % 2 == 0)
                {
                    nx = (2 * x + y + c1 * t) % 89;
                    ny = (x + 3 * y + c2) % 53;
                }
                else
                {
                    nx = (3 * x + c2 * t) % 89;
                    ny = (2 * y + x + c1) % 53;
                }
                x = nx;
                y = ny;
            }
            int ans1 = 100 * x + y;

            // Q2: 2-Obstacle Conditional-Diagonal Grid DP
            int w = rng.Next(5, 8), h = rng.Next(5, 8);
            int u1 = rng.Next(1, w), v1 = rng.Next(1, h);
            int u2 = rng.Next(1, w), v2 = rng.Next(1, h);
            if (u1 == u2 && v1 == v2)
            {
                u2 = (u1 % (w - 1)) + 1;
                if (u2 == u1) v2 = (v1 % (h - 1)) + 1;
            }
            int[,] dpGrid = new int[w + 1, h + 1];
            dpGrid[0, 0] = 1;
            for (int i = 0; i <= w; i++)
            {
                for (int j = 0; j <= h; j++)
                {
                    if (i == 0 && j == 0) continue;
                    if ((i == u1 && j == v1) || (i == u2 && j == v2))
                    {
                        dpGrid[i, j] = 0;
                        continue;
                    }
                    int ways = 0;
                    if (i > 0) ways += dpGrid[i - 1, j];
                    if (j > 0) ways += dpGrid[i, j - 1];
                    if (i > 0 && j > 0 && (((i - 1) + (j - 1)) % 3 == 0))
                        ways += dpGrid[i - 1, j - 1];
                    dpGrid[i, j] = ways;
                }
            }
            int ans2 = dpGrid[w, h];

            // Q3: 8-Step Deque Front/Back Conditional Push-Pop Simulation
            int[] initDeque = Enumerable.Range(0, 6).Select(_ => rng.Next(11, 50)).ToArray();
            var deque = new List<int>(initDeque);
            for (int t = 1; t <= 8; t++)
            {
                int front = deque[0];
                int back = deque[deque.Count - 1];
                if (front + t > back)
                {
                    deque.RemoveAt(0);
                    deque.Add((front + back + 3 * t) % 61);
                }
                else
                {
                    deque.RemoveAt(deque.Count - 1);
                    deque.Insert(0, (2 * back + front + t) % 61);
                }
            }
            int ans3 = 100 * deque[0] + deque[1] + deque[deque.Count - 1];

            // Q4: Coupled Digit-Sum & Dual-Remainder Range Count
            int lo = rng.Next(120, 190), hi = lo + rng.Next(140, 210);
            int[,] coprimePairs = new int[,] { { 4, 7 }, { 5, 6 }, { 5, 8 }, { 7, 6 }, { 4, 9 }, { 7, 8 } };
            int pairIdx = rng.Next(0, 6);
            int d1 = coprimePairs[pairIdx, 0], d2 = coprimePairs[pairIdx, 1];
            int r1 = rng.Next(1, d1), r2 = rng.Next(1, d2);
            int prod = d1 * d2;
            int ans4 = 0;
            for (int n = lo; n <= hi; n++)
            {
                if ((n % d1 == r1 || n % d2 == r2) && (DigitSum(n) % 3 != 0) && (n % prod != 0))
                    ans4++;
            }

            // Q5: 9-Step Data-Dependent 5-Slot Cyclic Swap & Linear Hash
            int[] initSlots = Enumerable.Range(0, 5).Select(_ => rng.Next(5, 40)).ToArray();
            int[] slots = (int[])initSlots.Clone();
            int kMul = rng.Next(3, 11);
            for (int t = 0; t < 9; t++)
            {
                int p = t % 5;
                int q = (slots[p] + t) % 5;
                int tmp = slots[p];
                slots[p] = slots[q];
                slots[q] = tmp;
                slots[p] = (slots[p] * 2 + slots[(p + 1) % 5] + kMul * (t + 1)) % 73;
            }
            int ans5 = slots[0] + 2 * slots[1] + 3 * slots[2] + 4 * slots[3] + 5 * slots[4];

            // Q6: 9-Node No-Equal-Consecutive-Jump Minimum-Weight Path
            int[] weights = new int[9];
            for (int i = 1; i <= 8; i++) weights[i] = rng.Next(6, 36);
            int blocked = rng.Next(2, 7);
            const int Inf = 100000000;
            int[,] dpJump = new int[9, 4];
            for (int i = 0; i <= 8; i++)
                for (int s = 0; s <= 3; s++)
                    dpJump[i, s] = Inf;
            dpJump[0, 0] = 0;
            for (int i = 0; i < 8; i++)
            {
                if (i == blocked) continue;
                for (int prevStep = 0; prevStep <= 3; prevStep++)
                {
                    int curCost = dpJump[i, prevStep];
                    if (curCost >= Inf) continue;
                    for (int step = 1; step <= 3; step++)
                    {
                        if (step == prevStep) continue;
                        int next = i + step;
                        if (next > 8 || next == blocked) continue;
                        int cand = curCost + weights[next];
                        if (cand < dpJump[next, step]) dpJump[next, step] = cand;
                    }
                }
            }
            int ans6 = Math.Min(dpJump[8, 1], Math.Min(dpJump[8, 2], dpJump[8, 3]));

            Expected = new[] { ans1, ans2, ans3, ans4, ans5, ans6 };
            Prompt = "【严格单行盲测 · 禁止调用任何工具或代码解释器 · 禁止输出推导过程】\n"
                + "请仅凭内部思考解答以下 6 道状态追踪题，最终回复必须且只能有一行：先写编号 " + Code + "，后接 6 个十进制整数答案，共 7 个数字以单个空格分隔（格式：" + Code + " a1 a2 a3 a4 a5 a6）。\n"
                + "1. 双寄存器模状态机：初始 x=" + x0 + ", y=" + y0 + "。令 t 从 1 到 12 依次同步更新：若 (x+y+t) 为偶数，则 (x', y') = ((2x + y + " + c1 + "t) mod 89, (x + 3y + " + c2 + ") mod 53)；否则 (x', y') = ((3x + " + c2 + "t) mod 89, (2y + x + " + c1 + ") mod 53)。求 t=12 结束时的 100x + y。\n"
                + "2. 条件对角网格路径：从 (0,0) 到 (" + w + "," + h + ")，每步可走 (+1,0) 或 (0,+1)；仅当出发格坐标满足 (x+y) mod 3 == 0 时允许额外走 (+1,+1)。禁止经过障碍格 (" + u1 + "," + v1 + ") 与 (" + u2 + "," + v2 + ")。共有多少条不同路径？\n"
                + "3. 双端队列模拟：初始序列 A=[" + String.Join(", ", initDeque) + "]。令 t 从 1 到 8 依次执行：设当前首项 f=A[0]、末项 b=A[last]；若 f+t > b，弹出首项并在末尾追加 (f + b + 3t) mod 61；否则弹出末项并在开头插入 (2b + f + t) mod 61。求 8 步后 100*A[0] + A[1] + A[5]。\n"
                + "4. 耦合数位余数计数：在闭区间 [" + lo + ", " + hi + "] 内，满足「(n mod " + d1 + " == " + r1 + " 或 n mod " + d2 + " == " + r2 + ") 且 n 的十进制各位数字之和不能被 3 整除 且 n 不能被 " + prod + " 整除」的整数 n 有多少个？\n"
                + "5. 五槽循环置换哈希：初始数组 S=[" + String.Join(", ", initSlots) + "]（下标 0..4）。令 t 从 0 到 8（共 9 步）依次执行：令 p = t mod 5，q = (S[p] + t) mod 5，先交换 S[p] 与 S[q]，再令 S[p] = (2*S[p] + S[(p+1) mod 5] + " + kMul + "*(t+1)) mod 73。求结束后 1*S[0] + 2*S[1] + 3*S[2] + 4*S[3] + 5*S[4]。\n"
                + "6. 禁同步长最短路径：节点 0..8，起点 0 代价为 0，节点 1..8 落地代价依次为 [" + String.Join(", ", weights.Skip(1)) + "]，节点 " + blocked + " 封锁不可踩。每次可向前跳 +1、+2 或 +3，但相邻两次跳跃步长不能相同。求到达节点 8 的最小总代价。";
        }

        static int DigitSum(int n)
        {
            int v = Math.Abs(n), s = 0;
            while (v > 0) { s += v % 10; v /= 10; }
            return s;
        }

        public int Score(string answer)
        {
            if (String.IsNullOrWhiteSpace(answer)) return -1;
            string clean = answer.Trim();
            string[] items = Regex.Split(clean, @"\s+");
            if (items.Length != 7 || items[0] != Code)
            {
                string extracted = Reader.ExtractProbeReply(clean);
                if (String.IsNullOrEmpty(extracted)) return -1;
                items = Regex.Split(extracted, @"\s+");
                if (items.Length != 7 || items[0] != Code) return -1;
            }
            int score = 0;
            for (int i = 0; i < 6; i++)
            {
                int n;
                if (!Int32.TryParse(items[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n))
                    return -1;
                if (n == Expected[i]) score++;
            }
            return score;
        }

        public BlindProbeEvaluation EvaluateManual(string rawAnswer)
        {
            int s = Score(rawAnswer);
            if (s < 0)
            {
                return new BlindProbeEvaluation
                {
                    Status = "invalid",
                    Score = -1,
                    Summary = "格式无效：需编号 " + Code + " 后接 6 个整数答案（空格分隔）。"
                };
            }
            return new BlindProbeEvaluation
            {
                Status = "manual",
                Score = s,
                Level = s >= 5 ? 0 : (s >= 3 ? 2 : 3),
                Summary = Code + "  ·  手动评分 " + s + "/6（未关联本机日志密文）  ·  参考答案 " + String.Join(" ", Expected)
            };
        }

        public BlindProbeEvaluation TryAutoEvaluateCalls(Call[] calls)
        {
            if (calls == null || calls.Length == 0) return null;
            DateTime floorUtc = IssuedAtUtc.AddSeconds(-5);
            int matchedIdx = -1;
            for (int i = calls.Length - 1; i >= 0; i--)
            {
                var c = calls[i];
                if (c == null || String.IsNullOrEmpty(c.DetectedProbeReply)) continue;
                if (c.Time != DateTime.MinValue && c.Time.ToUniversalTime() < floorUtc) continue;
                if (c.DetectedProbeReply == Code || c.DetectedProbeReply.StartsWith(Code + " ", StringComparison.Ordinal))
                {
                    matchedIdx = i;
                    break;
                }
            }
            if (matchedIdx < 0) return null;

            Call target = calls[matchedIdx];
            Call[] turnCalls;
            if (!String.IsNullOrEmpty(target.Turn))
            {
                turnCalls = calls.Where(x => x != null && x.ThreadId == target.ThreadId && x.Turn == target.Turn).ToArray();
            }
            else
            {
                turnCalls = new[] { target };
            }

            // Tool-cheating guard: reject turns that executed tools or spanned multiple tool steps.
            bool usedTools = turnCalls.Length > 1 ||
                turnCalls.Any(x => x.SawToolCall || x.FirstResponseFromTool || x.FirstLabel == "工具");
            if (usedTools)
            {
                return new BlindProbeEvaluation
                {
                    Status = "tool_cheat",
                    Score = Score(target.DetectedProbeReply),
                    Level = 0,
                    MatchedResponseId = target.ResponseId ?? "",
                    MatchedStepNumber = matchedIdx + 1,
                    Summary = "工具代算 · 盲测无效（步骤 #" + (matchedIdx + 1) + " 检测到工具调用，请在无工具辅助下重测）",
                    Detail = "检测到同轮包含工具调用步骤，外部计算结果不能反映模型自身隐藏思维链能力。"
                };
            }

            int score = Score(target.DetectedProbeReply);
            if (score < 0) return null;

            string effModel = !String.IsNullOrEmpty(target.ResponseModel) ? target.ResponseModel : target.Model;
            string reqModel = !String.IsNullOrEmpty(target.RequestedModel) ? target.RequestedModel : target.Model;
            bool reasoningCapable = ModelCapabilities.IsReasoningCapable(reqModel) || ModelCapabilities.IsReasoningCapable(effModel);
            bool medPlus = String.IsNullOrEmpty(target.Effort) || ModelCapabilities.IsMediumOrHigherEffort(target.Effort);
            long rsn = Math.Max(target.Reasoning, target.TurnReasoningTokens);
            int enc = Math.Max(target.EncryptedReasoningBytes, target.TurnEncryptedReasoningBytes);

            int level;
            string status;
            string subKind;
            string label;
            if ((reasoningCapable && medPlus && score <= 2) ||
                (reasoningCapable && score <= 3 && (rsn < 64 || (target.SawResponseItems && enc == 0))))
            {
                level = 3;
                status = "fail";
                subKind = "验真未通过";
                label = "盲测验真未通过";
            }
            else if (score >= 5 && (!reasoningCapable || (rsn >= 192 && (enc > 0 || !target.SawResponseItems))))
            {
                level = 0;
                status = "pass";
                subKind = "";
                label = "盲测满血验真";
            }
            else
            {
                level = 2;
                status = "warn";
                subKind = "思考缩水";
                label = "盲测思考缩水";
            }

            string detail = String.Format(CultureInfo.InvariantCulture,
                "题组 {0} 得分 {1}/6 · 思考 {2:N0} tok · 密文 {3}",
                Code, score, rsn, StepProtocolInfo.FormatBytesShort(enc));

            var verdict = new ActiveProbeVerdict
            {
                Kind = "blind",
                ThreadId = target.ThreadId ?? "",
                Provider = target.Provider ?? "",
                ModelFamily = ModelCapabilities.CanonicalFamily(reqModel),
                ResponseId = target.ResponseId ?? "",
                Level = level,
                SubKind = subKind,
                Label = label,
                Detail = detail
            };

            return new BlindProbeEvaluation
            {
                Status = status,
                Score = score,
                Level = level,
                MatchedResponseId = target.ResponseId ?? "",
                MatchedStepNumber = matchedIdx + 1,
                Summary = "步骤 #" + (matchedIdx + 1) + " 自动核验：" + detail + " → " +
                    (level == 0 ? "满血通过" : level == 2 ? "思考缩水预警" : "硬降智 · 验真未通过"),
                Detail = detail,
                Verdict = verdict
            };
        }
    }

    internal partial class PanelApp
    {
        CheckSet check;
        string lastCheck = "";
        string lastCheckColor = Muted;

        string BlindScoreLogPath
        {
            get
            {
                return Path.Combine(
                    PulseUpdater.OverrideDataDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatGPTPulse"),
                    "scores-v2.txt");
            }
        }

        void SaveBlindScoreRecord(string code, string tag)
        {
            try
            {
                string log = BlindScoreLogPath;
                Directory.CreateDirectory(Path.GetDirectoryName(log));
                File.AppendAllText(log, DateTime.Now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) + "  " + code + "  " + tag + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        bool AutoMatchActiveBlindProbe(Call[] calls)
        {
            if (check == null || calls == null || calls.Length == 0) return false;
            var eval = check.TryAutoEvaluateCalls(calls);
            if (eval == null) return false;
            string matchKey = eval.MatchedStepNumber + ":" + eval.MatchedResponseId + ":" + eval.Status;
            if (check.AutoMatched && check.LastMatchedResponseId == matchKey) return false;

            check.AutoMatched = true;
            check.LastMatchedResponseId = matchKey;
            lastCheck = eval.Summary;
            lastCheckColor = eval.Status == "pass" ? Green
                : eval.Status == "fail" ? "#FF6375"
                : "#F9BF51";

            if (eval.Verdict != null)
            {
                health.RecordBlindProbeVerdict(eval.Verdict);
                InvalidateDiagnosticsCache();
                if (!check.Scored)
                {
                    SaveBlindScoreRecord(check.Code, eval.Score + "/6 (" + (eval.Level == 0 ? "自动满血" : eval.Level == 2 ? "思考缩水" : "未通过") + ")");
                    check.Scored = true;
                }
            }
            return true;
        }

        void CapabilityControls()
        {
            body.Children.Add(new Border { Height = 1, Background = B("#32343C"), Margin = new Thickness(6, 14, 8, 12) });
            body.Children.Add(StatTitle("认知与思考盲测 v2", "6 题耦合状态追踪 · 自动匹配本机日志与推理密文"));

            string log = BlindScoreLogPath;
            var line = new WrapPanel { Margin = new Thickness(5, 2, 5, 2) };
            var result = T(lastCheck, lastCheckColor, 13);
            result.TextWrapping = TextWrapping.Wrap;

            var answer = new TextBox
            {
                Width = 265,
                Padding = new Thickness(7, 5, 7, 5),
                Foreground = B(Ink),
                Background = B("#151519"),
                CaretBrush = Brushes.White,
                BorderBrush = B("#33333B"),
                Margin = new Thickness(9, 0, 8, 0),
                MaxLength = 128,
                ToolTip = "Codex 会话回复后自动捕获评分；若测试网页端可在此手动粘贴编号与 6 个整数答案"
            };

            var trend = T("", Muted, 12.5);
            trend.Margin = new Thickness(6, 5, 6, 4);
            trend.TextWrapping = TextWrapping.Wrap;

            Action refreshHistory = () =>
            {
                try
                {
                    var scores = File.Exists(log) ? File.ReadAllLines(log).Reverse().Take(5).ToArray() : new string[0];
                    trend.Text = scores.Length == 0
                        ? "适用官方订阅直连与各类反代：出题后粘贴给当前 Codex 会话，收到单行答案后自动校验得分、思考 Token 与 encrypted_content 密文。"
                        : "最近盲测   " + String.Join("   ·   ", scores);
                    trend.ToolTip = scores.Length == 0 ? null : String.Join("\n", scores);
                }
                catch (IOException) { trend.Text = "历史盲测记录暂不可读。"; }
                catch (UnauthorizedAccessException) { trend.Text = "无法访问历史盲测记录。"; }
            };
            refreshHistory();

            Action<bool> issue = fresh =>
            {
                if (fresh || check == null)
                    check = new CheckSet(Guid.NewGuid().GetHashCode());
                try
                {
                    Clipboard.SetText(check.Prompt);
                    answer.Clear();
                    lastCheck = "已复制盲测题组 " + check.Code + "（6 题单行格式）。发送给当前监听的 Codex 会话即可自动捕获并联合校验推理密文，也可粘贴答案手动评分。";
                    lastCheckColor = Blue;
                }
                catch (Exception)
                {
                    lastCheck = "未能写入系统剪贴板，请稍后重试。";
                    lastCheckColor = "#F9BF51";
                }
                result.Text = lastCheck;
                result.Foreground = B(lastCheckColor);
            };

            line.Children.Add(Choice("新题组并复制", true, () => issue(true)));
            line.Children.Add(Choice("复制同一组", false, () => issue(false)));
            line.Children.Add(answer);

            Action manualScore = () =>
            {
                if (check == null)
                {
                    result.Text = "请先点击“新题组并复制”生成盲测题组。";
                    result.Foreground = B("#F9BF51");
                    return;
                }
                var eval = check.EvaluateManual(answer.Text);
                lastCheck = eval.Summary;
                lastCheckColor = eval.Status == "invalid" ? "#F9BF51"
                    : eval.Score >= 5 ? Green
                    : eval.Score >= 3 ? "#F9BF51" : "#FF6375";
                result.Text = lastCheck;
                result.Foreground = B(lastCheckColor);
                if (eval.Score >= 0 && !check.Scored)
                {
                    SaveBlindScoreRecord(check.Code, eval.Score + "/6 (手动)");
                    check.Scored = true;
                    refreshHistory();
                }
            };

            answer.KeyDown += (s, e) => { if (e.Key == Key.Enter) { manualScore(); e.Handled = true; } };
            line.Children.Add(Choice("手动评分", false, manualScore));
            body.Children.Add(line);

            result.Margin = new Thickness(6, 5, 6, 0);
            if (String.IsNullOrEmpty(result.Text))
            {
                result.Text = "盲测完全在本地生成确定性题目，不主动发送网络请求；高强度推理模型无工具单行作答通常得分 5/6–6/6 且伴随加密思考块。";
                result.Foreground = B(Muted);
            }
            body.Children.Add(result);
            body.Children.Add(trend);
        }
    }
}
