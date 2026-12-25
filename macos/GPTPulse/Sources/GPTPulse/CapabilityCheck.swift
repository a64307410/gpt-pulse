import Foundation

private struct SeededRNG {
    private var state: UInt64

    init(seed: UInt64) {
        self.state = seed == 0 ? 0x9E37_79B9_7F4A_7C15 : seed
    }

    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }

    mutating func int(in range: ClosedRange<Int>) -> Int {
        let span = UInt64(range.upperBound - range.lowerBound + 1)
        return range.lowerBound + Int(next() % span)
    }
}

/// Cognitive Blind Probe v2: 6 deterministic coupled integer state-tracking problems
/// forcing working memory into hidden Chain-of-Thought, paired with automatic `.jsonl`
/// answer matching, tool-call cheating detection, and CoT ciphertext cross-checking.
struct CapabilityCheck: Sendable, Equatable {
    static let questionCount = 6

    let seed: UInt64
    let code: String
    let expected: [Int]
    let prompt: String
    let issuedAt: Date

    init(seed: UInt64 = UInt64.random(in: 1...UInt64.max), issuedAt: Date = Date()) {
        self.seed = seed
        self.issuedAt = issuedAt
        var rng = SeededRNG(seed: seed)
        let id = String(rng.int(in: 100_000...999_999))

        // 1. 12-Step Branching Dual-Register Modulo Machine
        let x0 = rng.int(in: 13...47)
        let y0 = rng.int(in: 11...43)
        let a1 = rng.int(in: 3...7)
        let b1 = rng.int(in: 2...6)
        let c1 = rng.int(in: 5...13)
        var rx = x0, ry = y0
        for t in 1...12 {
            let nx: Int
            let ny: Int
            if (rx + ry + t) % 2 == 0 {
                nx = (a1 * rx + b1 * ry + t * c1) % 89
                ny = (rx + 3 * ry + t) % 53
            } else {
                nx = (2 * rx + ry + t * b1) % 89
                ny = (b1 * rx + a1 * ry + c1) % 53
            }
            rx = nx
            ry = ny
        }
        let ans1 = 100 * rx + ry

        // 2. 2-Obstacle Conditional-Diagonal Grid DP
        let w = rng.int(in: 5...7)
        let h = rng.int(in: 5...7)
        var interior: [(Int, Int)] = []
        for ix in 1..<w {
            for iy in 1..<h {
                interior.append((ix, iy))
            }
        }
        let pick1 = rng.int(in: 0...(interior.count - 1))
        let obs1 = interior.remove(at: pick1)
        let pick2 = rng.int(in: 0...(interior.count - 1))
        let obs2 = interior[pick2]
        var dp = Array(repeating: Array(repeating: 0, count: h + 1), count: w + 1)
        dp[0][0] = 1
        for ix in 0...w {
            for iy in 0...h {
                if ix == 0 && iy == 0 { continue }
                if (ix == obs1.0 && iy == obs1.1) || (ix == obs2.0 && iy == obs2.1) {
                    dp[ix][iy] = 0
                    continue
                }
                var ways = 0
                if ix > 0 { ways += dp[ix - 1][iy] }
                if iy > 0 { ways += dp[ix][iy - 1] }
                if ix > 0 && iy > 0 && ((ix - 1) + (iy - 1)) % 3 == 0 {
                    ways += dp[ix - 1][iy - 1]
                }
                dp[ix][iy] = ways
            }
        }
        let ans2 = dp[w][h]

        // 3. 8-Step Deque Front/Back Conditional Push-Pop Simulation
        let initDeque = (0..<6).map { _ in rng.int(in: 5...29) }
        let k3 = rng.int(in: 3...11)
        var deque = initDeque
        for t in 1...8 {
            let front = deque[0]
            let back = deque[deque.count - 1]
            if (front + back + t) % 2 == 0 {
                let u = deque.removeFirst()
                deque.append((u + back + t * k3) % 37)
            } else {
                let u = deque.removeLast()
                deque.insert((u + front + t) % 37, at: 0)
            }
        }
        let ans3 = 100 * deque[0] + deque[1] + deque[5]

        // 4. Coupled Digit-Sum & Dual-Remainder Range Count
        let lo = rng.int(in: 120...189)
        let hi = rng.int(in: 340...439)
        let d1 = rng.int(in: 4...6)
        let d2 = d1 + rng.int(in: 1...3)
        let r1 = rng.int(in: 0...1)
        let r2 = rng.int(in: 1...(d2 - 1))
        let prod = d1 * d2
        func digitSum(_ n: Int) -> Int {
            var v = abs(n), s = 0
            while v > 0 { s += v % 10; v /= 10 }
            return s
        }
        let ans4 = (lo...hi).filter { n in
            ((n % d1 == r1) || (n % d2 == r2)) && (digitSum(n) % 3 != 0) && (n % prod != 0)
        }.count

        // 5. 9-Step Data-Dependent 5-Slot Cyclic Swap & Linear Hash
        let initSlots = (0..<5).map { _ in rng.int(in: 3...23) }
        let p5 = rng.int(in: 2...5)
        var slots = initSlots
        for t in 0...8 {
            let i = t % 5
            let j = (slots[i] + t) % 5
            slots.swapAt(i, j)
            slots[i] = (slots[i] * 2 + slots[(i + 1) % 5] + t * p5) % 31
        }
        let ans5 = slots[0] * 1 + slots[1] * 2 + slots[2] * 3 + slots[3] * 4 + slots[4] * 5

        // 6. 9-Node No-Equal-Consecutive-Jump Minimum-Weight Path
        var weights = [0]
        for _ in 1...8 { weights.append(rng.int(in: 4...25)) }
        let blocked = rng.int(in: 2...6)
        let inf = 1_000_000
        var best = Array(repeating: Array(repeating: inf, count: 4), count: 9)
        best[0][0] = 0
        for i in 0...7 {
            for prev in 0...3 where best[i][prev] < inf {
                for step in 1...3 where step != prev {
                    let next = i + step
                    if next <= 8 && next != blocked {
                        let cost = best[i][prev] + weights[next]
                        if cost < best[next][step] { best[next][step] = cost }
                    }
                }
            }
        }
        let ans6 = min(best[8][1], min(best[8][2], best[8][3]))

        self.code = id
        self.expected = [ans1, ans2, ans3, ans4, ans5, ans6]
        let weightsDesc = (1...8).map { "\($0):\(weights[$0])" }.joined(separator: ", ")
        self.prompt = """
        请仅凭心算独立解答下面 6 道状态追踪题。严禁调用任何工具（禁止 Python、终端、代码执行或计算器），严禁输出任何推导过程、草稿或额外文字。
        仅回复唯一一行：先写 6 位编号 \(id)，后面依次写 6 个十进制整数答案，用单个空格分隔（格式示例：\(id) 1 2 3 4 5 6）。
        1. 双寄存器状态机：初始 x=\(x0), y=\(y0)。令 t 从 1 到 12（含）依次同步更新：若 (x+y+t) 为偶数，则 x'=(\(a1)*x+\(b1)*y+t*\(c1))%89, y'=(x+3*y+t)%53；若为奇数，则 x'=(2*x+y+t*\(b1))%89, y'=(\(b1)*x+\(a1)*y+\(c1))%53，然后令 (x,y)=(x',y')。求 t=12 结束时的 100*x + y。
        2. 条件斜向网格路径：从 (0,0) 走到 (\(w),\(h))，不可进入障碍格 (\(obs1.0),\(obs1.1)) 与 (\(obs2.0),\(obs2.1))。在任意格 (x,y) 可向右 (x+1,y) 或向上 (x,y+1)；当且仅当出发格满足 (x+y)%3 == 0 时，额外允许走斜向 (x+1,y+1)。求总路径数。
        3. 双端序列模拟：初始 6 元序列 A=\(initDeque)（0 起始下标）。令 t 从 1 到 8（含）依次执行：记 front=A[0], back=A[5]；若 (front+back+t) 为偶数，弹出首项 u 并在末尾追加 (u+back+t*\(k3))%37；若为奇数，弹出末项 u 并在开头插入 (u+front+t)%37。求结束时的 100*A[0] + A[1] + A[5]。
        4. 耦合数位与余数计数：在闭区间 [\(lo), \(hi)] 内，统计同时满足以下三个条件的整数 n 的个数：(a) n%\(d1)==\(r1) 或 n%\(d2)==\(r2)；(b) n 的十进制各位数字之和不能被 3 整除；(c) n 不能被 \(prod) 整除。
        5. 数据依赖循环交换：初始 5 槽数组 S=\(initSlots)（下标 0..4）。令 t 从 0 到 8（含，共 9 步）依次执行：i=t%5，j=(S[i]+t)%5，交换 S[i] 与 S[j]，随后令 S[i]=(2*S[i]+S[(i+1)%5]+t*\(p5))%31。求结束时的 1*S[0]+2*S[1]+3*S[2]+4*S[3]+5*S[4]。
        6. 禁等步长跳跃最短路：节点 0 到 8，落地权重分别为 {\(weightsDesc)}，节点 \(blocked) 封锁不可落脚。从节点 0（初始代价 0）出发，每次可向前跳 +1、+2 或 +3，但相邻两次跳跃的步长不能相同。求到达节点 8 的最小累计权重和。
        """
    }

    func score(_ text: String) -> Int? {
        let normalized = PulseUsageLedger.extractProbeReply(text)
        let target = normalized.isEmpty ? text : normalized
        let tokens = target.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        guard tokens.count == Self.questionCount + 1, tokens.first == code else { return nil }
        let answers = tokens.dropFirst().compactMap { Int($0) }
        guard answers.count == Self.questionCount else { return nil }
        return zip(answers, expected).filter { $0.0 == $0.1 }.count
    }

    /// Automatically matches this active probe against watched session calls,
    /// enforcing the tool-call cheating guard and CoT reasoning/ciphertext cross-check.
    func matchAndEvaluate(in calls: [PulseCall], now: Date = Date()) -> BlindProbeVerdict? {
        let cutoff = issuedAt.addingTimeInterval(-5)
        guard let matched = calls.last(where: { call in
            call.time >= cutoff && call.detectedProbeReply.hasPrefix(code + " ")
        }), let pts = score(matched.detectedProbeReply) else {
            return nil
        }
        return evaluateMatchedCall(matched, score: pts, allCalls: calls, now: now)
    }

    func evaluateMatchedCall(_ matched: PulseCall, score pts: Int, allCalls: [PulseCall], now: Date = Date()) -> BlindProbeVerdict {
        let turnCalls: [PulseCall]
        if matched.turn.isEmpty {
            turnCalls = [matched]
        } else {
            turnCalls = allCalls.filter { $0.threadId == matched.threadId && $0.turn == matched.turn }
        }
        let usedTools = turnCalls.count > 1 || turnCalls.contains {
            $0.sawToolCall || $0.firstLabel == "工具" || $0.firstResponseFromTool
        }
        let effModel = matched.requestedModel.isEmpty ? matched.model : matched.requestedModel
        let family = ModelCapabilities.canonicalFamily(effModel)
        let rsn = max(matched.reasoning, matched.turnReasoningTokens)
        let enc = max(matched.encryptedReasoningBytes, matched.turnEncryptedReasoningBytes)

        if usedTools {
            return BlindProbeVerdict(
                code: code,
                threadId: matched.threadId,
                matchedCallId: matched.id,
                provider: matched.provider,
                canonicalModel: family,
                score: pts,
                total: Self.questionCount,
                reasoningTokens: rsn,
                encryptedBytes: enc,
                outcome: .toolCheated,
                label: "工具代算 · 盲测无效",
                summary: "题组 \(code) 所在轮次检测到工具调用或多步执行（得分 \(pts)/6），不计入心算与思维链验真，请重新生成题组并在无工具条件下测试",
                evaluatedAt: now
            )
        }

        let reasoningCapable = ModelCapabilities.isReasoningCapable(effModel)
        let expectsRsn = ModelCapabilities.expectsReasoning(for: matched.effort) || matched.effort.isEmpty
        let missingCipher = matched.sawResponseItems && enc == 0

        if (reasoningCapable && expectsRsn && pts <= 2) ||
           (reasoningCapable && pts <= 3 && (rsn < 64 || missingCipher)) {
            return BlindProbeVerdict(
                code: code,
                threadId: matched.threadId,
                matchedCallId: matched.id,
                provider: matched.provider,
                canonicalModel: family,
                score: pts,
                total: Self.questionCount,
                reasoningTokens: rsn,
                encryptedBytes: enc,
                outcome: .failed,
                label: "硬降智 · 验真未通过",
                summary: "盲测 \(code) 仅得 \(pts)/6（步骤 #\(matched.id)，思考 \(rsn) tok，密文 \(enc) B），显著低于推理模型基线",
                evaluatedAt: now
            )
        }

        if pts >= 5 && (!reasoningCapable || (rsn >= 192 && !missingCipher)) {
            return BlindProbeVerdict(
                code: code,
                threadId: matched.threadId,
                matchedCallId: matched.id,
                provider: matched.provider,
                canonicalModel: family,
                score: pts,
                total: Self.questionCount,
                reasoningTokens: rsn,
                encryptedBytes: enc,
                outcome: .passed,
                label: "满血 · 已验真",
                summary: "盲测 \(code) 得分 \(pts)/6（步骤 #\(matched.id)，思考 \(rsn) tok，密文 \(PulseFmt.number(enc)) B），心算准确且思维链密文完整",
                evaluatedAt: now
            )
        }

        return BlindProbeVerdict(
            code: code,
            threadId: matched.threadId,
            matchedCallId: matched.id,
            provider: matched.provider,
            canonicalModel: family,
            score: pts,
            total: Self.questionCount,
            reasoningTokens: rsn,
            encryptedBytes: enc,
            outcome: .warning,
            label: "思考缩水 · 盲测存疑",
            summary: "盲测 \(code) 得分 \(pts)/6（步骤 #\(matched.id)，思考 \(rsn) tok，密文 \(PulseFmt.number(enc)) B），正确率或隐藏思考预算偏低",
            evaluatedAt: now
        )
    }
}
