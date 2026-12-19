using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 拉密（Rummikub）的规则与组牌算法。
///
/// 规则要点：
///   · 顺组（run）：≥3 张，同色、数字连续。1 只能接 2，不能接 13。
///   · 群组（set）：3~4 张，同数字、颜色互异。
///   · 百搭（wild）可代替任意牌；百搭在顺组里通常代表它所在位置的数字。
///   · 破冰：第一次出牌，桌面新牌组数字合计 ≥ 30，且只能用自己手牌。
///   · 破冰后可把自己牌接到桌面任意组上，也可重组桌面（规则允许，但本实现
///     只做「追加到两端」和「用剩余牌组新组」，不做复杂重组——
///     复杂重组容易把桌面搞乱，反而被判违规）。
///   · 出不了牌就要摸一张，回合结束。
///   · 先出完手牌者胜。
///
/// 这个类的职责：给定手牌 + 桌面，找出**最优的一手牌**。
/// 目标优先级：出得越多越好 → 越接近出完越好。
/// </summary>
public static class LmRules
{
    /// <summary>破冰门槛。</summary>
    public const int BreakIceThreshold = 30;

    /// <summary>顺组最少张数。</summary>
    public const int MinRunLength = 3;

    /// <summary>群组最少张数。</summary>
    public const int MinSetLength = 3;

    /// <summary>群组最多张数（同数字只有 4 种颜色）。</summary>
    public const int MaxSetLength = 4;

    /// <summary>
    /// 是否允许「从场上牌组抽牌重组」。
    ///
    /// 默认 false。抽出的那张牌要先单独落到空地，这个**中间状态**在页面上
    /// 是非法牌组（孤零零一张）；而 Bot 每拖一张就重新探测棋盘，
    /// 探到孤立牌后后续判断全乱。
    /// 现场表现：`[重组 7橙 8橙+场上9橙]` 被拒，同一方案反复重试，
    /// 还把棋盘弄脏，后面每一手都跟着失败。
    ///
    /// 收益有限（特定局面多出 1~2 张），不值得拿整局稳定性换。
    /// 单元测试里可以临时打开来验证算法本身。
    /// </summary>
    public static bool AllowRestructure { get; set; }

    // ---------------------------------------------------------------- 合法性

    /// <summary>检查一组牌是否构成合法牌组（顺组或群组）。</summary>
    public static bool IsValidGroup(IReadOnlyList<LmTile> tiles, out string reason)
    {
        reason = string.Empty;

        if (tiles.Count < MinRunLength)
        {
            reason = $"至少 {MinRunLength} 张";
            return false;
        }

        var wilds = tiles.Count(t => t.Wild);
        var normal = tiles.Where(t => !t.Wild).ToList();

        // 全百搭：非法（无法确定是什么组）
        if (normal.Count == 0)
        {
            reason = "不能全是百搭";
            return false;
        }

        // ---------- 镜像百搭 🪞：单独的规则，必须先判 ----------
        //
        // 镜像卡放在**正中央**，左右两侧的牌必须完全镜像对称：
        //   顺组镜像：3 4 [🪞] 4 3   （左边和右边一模一样，顺序相反）
        //   群组镜像：3 3 [🪞] 3 3   （同数字、颜色镜像）
        // 它的数值记 0。
        //
        // 绝不能把它当普通百搭用 —— 现场就是 `5 6 7 8 10 11 🪞 🪞`
        // 被页面红框拒绝，因为左右根本不对称。
        var mirrorCount = tiles.Count(t => t.WildKind == LmWildKind.Mirror);
        if (mirrorCount > 0)
            return ValidateMirrorGroup(tiles, mirrorCount, out reason);

        // ---------- 双重百搭 ⏩：顶两张连续数字 ----------
        //
        // 顺组里它顶两张连续的数（如 5 6 [⏩] 9 → 5 6 7 8 9）；
        // 群组里它代表两张同数字不同色。
        // 所以它比普通百搭「多占一格」，计算跨度时要按 2 张算。
        var doubleCount = tiles.Count(t => t.WildKind == LmWildKind.Double);

        // ---------- 群组：同数字、颜色互异 ----------
        var setCandidate = normal.All(t => t.Num == normal[0].Num);
        if (setCandidate)
        {
            var colors = normal.Select(t => t.Color).ToList();
            if (colors.Distinct().Count() != colors.Count)
            {
                reason = "群组颜色重复";
                return false;
            }
            if (tiles.Count > MaxSetLength)
            {
                reason = $"群组最多 {MaxSetLength} 张";
                return false;
            }
            return true;
        }

        // ---------- 顺组：同色、数字连续 ----------
        //
        // ⚠ 有变色百搭 🌓 时不能要求「全部同色」——
        // 变色卡的作用就是把两种颜色的顺子接起来，
        // 比如 3红 4红 [🌓] 6蓝 7蓝 本身就是两段不同颜色。
        // 之前这里先判同色，导致合法的变色顺组被误判成
        // 「既不是群组也不是顺组」，Bot 于是永远出不了这种牌。
        var hasColorChange = tiles.Any(t => t.WildKind == LmWildKind.ColorChange);

        var runCandidate = hasColorChange
            ? normal.Select(t => t.Color).Distinct().Count() <= 2   // 变色卡最多接两种颜色
            : normal.All(t => t.Color == normal[0].Color);

        if (!runCandidate)
        {
            reason = "既不是群组也不是顺组（颜色/数字不匹配）";
            return false;
        }

        var nums = normal.Select(t => t.Num).OrderBy(n => n).ToList();

        // 数字不能重复
        if (nums.Distinct().Count() != nums.Count)
        {
            reason = "顺组数字重复";
            return false;
        }

        // 1..13 边界
        if (nums[0] < 1 || nums[^1] > 13)
        {
            reason = "数字必须在 1~13";
            return false;
        }

        // ---------- 变色百搭 🌓：两侧颜色必须不同 ----------
        //
        // 官方规则：变色卡只能用于顺组，它代替一张牌，并且
        // **它前后的两张牌颜色必须不同** —— 这正是「变色」的含义：
        // 用它把两种颜色的顺子接起来，例如 3红 4红 [🌓] 6蓝 7蓝。
        //
        // 所以 10红 12红 13红 + 🌓 是**非法**的：全是红色，变色卡没有意义。
        // 现场就是这一手被页面红框拒绝，而 Bot 因为没校验，
        // 一直死磕这个不成立的解，反复重试同一手。
        var colorChangeCount = tiles.Count(t => t.WildKind == LmWildKind.ColorChange);
        if (colorChangeCount > 0 && !ValidateColorChangeInRun(tiles, out reason))
            return false;

        // 顺组总长度不能超过 13（1..13 一共 13 个数字）。
        // 这一条必须单独查：光看「两端还有位置」不够，
        // 比如 6,7 + 8 张百搭，两端确实有位置，但 10 张牌
        // 塞进 1..13 会超出可用跨度。
        if (tiles.Count > 13)
        {
            reason = $"顺组最多 13 张（当前 {tiles.Count} 张）";
            return false;
        }

        // 有百搭时，百搭可以补在两端，也可以补在中间，
        // 所以「跨度」不是固定的 —— 只要真牌之间的空洞不超过百搭能覆盖的位置数，
        // 剩下的百搭补两端即可。
        //
        // ⚠ 双重百搭 ⏩ 顶**两个**位置，所以它能填的洞比普通百搭多一个。
        // 例：5 6 [⏩] 9 → 中间缺 7、8 两个位置，一个双重卡正好补上。
        var span = nums[^1] - nums[0] + 1;
        var innerHoles = span - nums.Count;      // 真牌之间的空洞
        var capacity = wilds + doubleCount;      // 百搭能覆盖的位置总数
        var spareWilds = capacity - innerHoles;  // 补完内部后还剩几个位置

        if (innerHoles > capacity)
        {
            reason = $"顺组不连续（中间缺 {innerHoles} 个位置，但百搭只能补 {capacity} 个）";
            return false;
        }

        // 剩余百搭补两端，但不能超出 1..13。
        //
        // 判断方式：百搭补完后，整组会展开成 [lo, hi] 一段**连续**数字，
        // 这段的跨度必须正好等于总张数，且 lo>=1、hi<=13。
        //
        // 不能只算「左右各还有多少空位」——那样 11,13 + 4 百搭 会算成
        // 左边有 10 个空位够用，但实际补出来是 7~13 还是 11~16 取决于
        // 往哪边接，而真牌 11,13 已经把 12 的位置占了（缺的那格必须补），
        // 剩 3 张只能往两边摊，摊到 14/15/16 就越界了。
        if (spareWilds > 0)
        {
            // 补完后整组展开成连续区间，跨度 = 真牌数 + 百搭能覆盖的位置数
            // （双重百搭 ⏩ 占 2 个位置）
            var total = nums.Count + capacity;

            // 这个区间能不能装下 total 张、且覆盖所有真牌？
            // 需要存在 lo 使 lo <= nums[0] 且 lo + total - 1 >= nums[^1] 且 1 <= lo、lo+total-1 <= 13
            var loMin = Math.Max(1, nums[^1] - total + 1);   // 保证 hi 能覆盖最大真牌
            var loMax = Math.Min(nums[0], 13 - total + 1);   // 保证 lo 能覆盖最小真牌

            if (loMin > loMax)
            {
                reason = $"百搭太多，展开后装不进 1~13（共 {total} 张）";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 校验变色百搭 🌓 在顺组里的用法。
    ///
    /// 规则：变色卡代替一张牌，并且它**前后的两张牌颜色必须不同**。
    /// 它的作用就是把两种颜色的顺子接起来：
    ///   3红 4红 [🌓] 6蓝 7蓝   ← 合法：左边红、右边蓝
    ///   10红 12红 13红 [🌓]    ← 非法：全是红，变色卡没意义
    ///
    /// 判断方式：按「变色卡分界」把牌切成若干段，
    /// 相邻两段的颜色必须不同，且每段内部同色。
    /// </summary>
    private static bool ValidateColorChangeInRun(IReadOnlyList<LmTile> tiles, out string reason)
    {
        reason = string.Empty;

        // 按变色卡的位置切段
        var segments = new List<List<LmTile>>();
        var cur = new List<LmTile>();

        foreach (var t in tiles)
        {
            if (t.WildKind == LmWildKind.ColorChange)
            {
                segments.Add(cur);
                cur = new List<LmTile>();
            }
            else
            {
                cur.Add(t);
            }
        }
        segments.Add(cur);

        // 段数 = 变色卡数 + 1；每段都必须有真牌（否则变色卡贴边，无处变色）
        if (segments.Count < 2)
        {
            reason = "变色百搭必须夹在两组不同颜色的牌之间";
            return false;
        }

        var segColors = new List<LmColor>();
        foreach (var seg in segments)
        {
            var real = seg.Where(t => !t.Wild).ToList();

            // 段内除了普通百搭，必须有真牌来确定颜色
            if (real.Count == 0)
            {
                reason = "变色百搭两侧都必须有数字牌，且两侧颜色必须不同";
                return false;
            }

            var colors = real.Select(t => t.Color).Distinct().ToList();
            if (colors.Count > 1)
            {
                reason = "变色百搭同一侧不能出现两种颜色";
                return false;
            }

            segColors.Add(colors[0]);
        }

        // 相邻两段颜色必须不同
        for (var i = 1; i < segColors.Count; i++)
        {
            if (segColors[i] == segColors[i - 1])
            {
                reason = "变色百搭两侧的颜色必须不同"
                       + $"（两侧都是 {ColorName(segColors[i])}）";
                return false;
            }
        }

        return true;
    }

    private static string ColorName(LmColor c) => c switch
    {
        LmColor.Red => "红色",
        LmColor.Black => "黑色",
        LmColor.Blue => "蓝色",
        LmColor.Orange => "橙色",
        _ => "未知"
    };

    /// <summary>
    /// 校验镜像牌组 🪞。
    ///
    /// 规则（官方）：
    ///   · 镜像卡必须在**正中央**
    ///   · 左右两侧必须完全镜像对称，且各自本身是合法牌组
    ///   · 数值记 0（破冰时不计分）
    ///
    /// 两种形态：
    ///   顺组镜像：3 4 [🪞] 4 3   左边 3,4 右边 4,3（同色、倒序）
    ///   群组镜像：3 3 [🪞] 3 3   左右都是同数字不同色
    ///
    /// 注意：镜像卡**不能**当普通百搭去补缺口，
    /// 所以 `5 6 7 8 10 11 🪞 🪞` 这种必须判非法 —— 左右不对称。
    /// </summary>
    private static bool ValidateMirrorGroup(
        IReadOnlyList<LmTile> tiles, int mirrorCount, out string reason)
    {
        reason = string.Empty;

        // 一组里只能有一张镜像卡（它是「镜子」，两张没有意义）
        if (mirrorCount > 1)
        {
            reason = "一组里最多一张镜像百搭";
            return false;
        }

        var idx = -1;
        for (var i = 0; i < tiles.Count; i++)
            if (tiles[i].WildKind == LmWildKind.Mirror) { idx = i; break; }

        var left = tiles.Take(idx).ToList();
        var right = tiles.Skip(idx + 1).ToList();

        // 两侧张数必须相同
        if (left.Count != right.Count)
        {
            reason = $"镜像两侧张数必须相同（左 {left.Count} 张、右 {right.Count} 张）";
            return false;
        }

        // 两侧各至少要两张 —— 因为每侧本身要是合法牌组（至少 3 张），
        // 但镜像卡算中间，所以两侧各 2 张起（合起来 5 张）。
        // 官方示例最小的就是 2 3 [🪞] 3 2。
        if (left.Count < 2)
        {
            reason = "镜像两侧各至少两张牌";
            return false;
        }

        var ln = left.Select(t => t.Num).ToList();
        var rn = right.Select(t => t.Num).ToList();

        // ---------- 形态 A：顺组镜像 ----------
        // 左边递增、右边递减，且数字完全对称：3 4 [🪞] 4 3
        var runMirror = true;
        for (var i = 0; i < ln.Count; i++)
        {
            if (ln[i] != rn[rn.Count - 1 - i]) { runMirror = false; break; }
        }

        if (runMirror)
        {
            // 顺组镜像：左侧必须同色且连续递增
            var lcolors = left.Select(t => t.Color).Distinct().ToList();
            if (lcolors.Count == 1 && lcolors[0] != LmColor.Wild)
            {
                var ascending = true;
                for (var i = 1; i < ln.Count; i++)
                    if (ln[i] != ln[i - 1] + 1) { ascending = false; break; }

                if (ascending)
                    return true;   // 合法顺组镜像
            }

            // 也可能是群组镜像：3 3 [🪞] 3 3（同数字、颜色互异）
            if (ln.All(n => n == ln[0]))
            {
                var allColors = left.Concat(right)
                    .Where(t => !t.Wild)
                    .Select(t => t.Color)
                    .ToList();

                // 每侧内部颜色不能重复，且两侧同位置颜色一致
                var lc = left.Where(t => !t.Wild).Select(t => t.Color).ToList();
                var rc = right.Where(t => !t.Wild).Select(t => t.Color).ToList();
                var sameColors = lc.Count == rc.Count
                              && lc.Zip(rc, (a, b) => a == b).All(x => x);

                if (sameColors && lc.Distinct().Count() == lc.Count)
                    return true;   // 合法群组镜像
            }

            reason = "镜像两侧必须是合法的顺组或群组";
            return false;
        }

        reason = $"镜像两侧不对称（左 {string.Join(",", ln)}、右 {string.Join(",", rn)}）";
        return false;
    }

    /// <summary>
    /// 一组牌的分数。
    ///
    /// 百搭按它**实际代表的数字**计分 —— 这很关键：
    /// 破冰门槛是 30 分，如果百搭一律记 0 分，
    /// 「10黑 11黑 + 百搭（当 12）」这手明明是 33 分能破冰，
    /// 却会被算成 21 分而白白摸牌。
    /// </summary>
    public static int Score(IReadOnlyList<LmTile> tiles)
    {
        var normal = tiles.Where(t => !t.Wild).ToList();

        // 镜像卡数值记 0（官方规则），不参与计分。
        // 其他百搭（传统/双重/变色）按它实际代表的数字计分。
        var wilds = tiles.Count(t => t.Wild && t.WildKind != LmWildKind.Mirror);
        var baseScore = normal.Sum(t => t.Num);

        if (wilds == 0 || normal.Count == 0) return baseScore;

        // 判断是顺组还是群组，据此推算百搭代表什么数字
        var isSet = normal.All(t => t.Num == normal[0].Num);
        if (isSet)
        {
            // 群组：百搭代表的就是这个数字
            return baseScore + wilds * normal[0].Num;
        }

        // 顺组：先补内部的洞，剩下的补两端
        var nums = normal.Select(t => t.Num).Distinct().OrderBy(n => n).ToList();
        var span = nums[^1] - nums[0] + 1;

        // 双重百搭 ⏩ 顶**两个**位置，所以它能填的洞比普通百搭多一个。
        var doubleCount = tiles.Count(t => t.WildKind == LmWildKind.Double);
        var covered = wilds + doubleCount;   // 能覆盖的空位数
        var innerHoles = span - nums.Count;
        var spare = covered - innerHoles;

        // 内部洞的分数：把缺的数字都算上
        var holeScore = 0;
        var filled = 0;
        for (var n = nums[0]; n <= nums[^1] && filled < innerHoles; n++)
        {
            if (nums.Contains(n)) continue;
            holeScore += n;
            filled++;
        }

        // 剩余百搭补两端：优先往大的一头接（跟页面默认行为一致）
        var extendScore = 0;
        var high = nums[^1];
        var low = nums[0];
        for (var i = 0; i < spare; i++)
        {
            if (high + 1 <= 13) { high++; extendScore += high; }
            else if (low - 1 >= 1) { low--; extendScore += low; }
        }

        return baseScore + holeScore + extendScore;
    }

    // ---------------------------------------------------------------- 组牌搜索

    /// <summary>
    /// 从手牌里找出所有可能的合法牌组（顺组 + 群组），按「张数多、分数高」排序。
    ///
    /// 手牌最多 14~20 张，组合数可控，所以直接枚举。
    /// 百搭单独处理：先用普通牌凑组，再用百搭补缺。
    /// </summary>
    public static List<List<LmTile>> FindAllGroups(IReadOnlyList<LmTile> hand)
    {
        var result = new List<List<LmTile>>();
        var wilds = hand.Where(t => t.Wild).ToList();
        var normal = hand.Where(t => !t.Wild).ToList();

        // ---------- 群组：按数字分组 ----------
        foreach (var byNum in normal.GroupBy(t => t.Num))
        {
            var same = byNum.ToList();
            if (same.Count < MinSetLength) continue;

            // 同数字、不同颜色的组合（最多取 4 种颜色）
            var byColor = same.GroupBy(t => t.Color)
                .Select(g => g.First())
                .Take(MaxSetLength)
                .ToList();

            if (byColor.Count >= MinSetLength)
                result.Add(byColor);

            // 用百搭补足到 3 张或 4 张
            if (byColor.Count + wilds.Count >= MinSetLength)
            {
                var need = Math.Min(MaxSetLength, byColor.Count + wilds.Count);
                var combo = byColor.Concat(wilds.Take(need - byColor.Count)).ToList();
                if (combo.Count >= MinSetLength && IsValidGroup(combo, out _))
                    result.Add(combo);
            }
        }

        // ---------- 顺组：按颜色 + 连续区间 ----------
        foreach (var byColor in normal.GroupBy(t => t.Color))
        {
            var color = byColor.Key;
            var nums = byColor.Select(t => t.Num).Distinct().OrderBy(n => n).ToList();

            // 枚举所有长度 >= 3 的连续区间（允许中间有洞，用百搭补）
            for (var start = 1; start <= 13; start++)
            {
                for (var len = MinRunLength; len <= 13; len++)
                {
                    var end = start + len - 1;
                    if (end > 13) break;

                    // 这个区间里我有的牌
                    var have = nums.Where(n => n >= start && n <= end).ToList();
                    if (have.Count == 0) continue;

                    var holes = len - have.Count;
                    if (holes > wilds.Count) continue;

                    // 至少要有 2 张真牌，否则没意义（1 张真牌 + 2 百搭太浪费）
                    if (have.Count < 2) continue;

                    var tiles = new List<LmTile>();
                    for (var n = start; n <= end; n++)
                    {
                        var t = normal.FirstOrDefault(x => x.Color == color && x.Num == n);
                        if (t != null) tiles.Add(t);
                    }

                    // 补百搭
                    var needWild = len - tiles.Count;
                    if (needWild > 0)
                        tiles.AddRange(wilds.Take(needWild));

                    if (tiles.Count >= MinRunLength && IsValidGroup(tiles, out _))
                        result.Add(tiles);
                }
            }
        }

        // 去重（同样的牌集合只留一份）
        var unique = new List<List<LmTile>>();
        var seen = new HashSet<string>();
        foreach (var g in result)
        {
            var key = string.Join(",", g.Select(t => $"{t.Color}:{t.Num}:{t.Wild}").OrderBy(s => s));
            if (seen.Add(key)) unique.Add(g);
        }

        // 排序：张数多的优先，其次分数高的
        return unique
            .OrderByDescending(g => g.Count)
            .ThenByDescending(g => Score(g))
            .ToList();
    }

    /// <summary>
    /// 找最优的一手牌。
    ///
    /// 破冰前：必须凑出 ≥30 分的一组或多组，且只用自己手牌。
    /// 破冰后：尽量多出牌（张数优先，因为目标是出完）。
    ///
    /// 返回：要打出的若干组（空表示出不了，应该摸牌）。
    /// </summary>
    public static List<List<LmTile>> FindBestPlay(LmSnapshot snap)
    {
        var groups = FindAllGroups(snap.Hand);
        if (groups.Count == 0) return new List<List<LmTile>>();

        if (!snap.HasBrokenIce)
            return FindBestBreakIce(groups);

        return FindBestAfterBreakIce(groups, snap);
    }

    /// <summary>破冰：凑一组或多组，合计 ≥ 30 分。</summary>
    private static List<List<LmTile>> FindBestBreakIce(List<List<LmTile>> groups)
    {
        // 单组就够 30 分：选张数最多的一组
        var single = groups
            .Where(g => Score(g) >= BreakIceThreshold)
            .OrderByDescending(g => g.Count)
            .ThenByDescending(g => Score(g))
            .ToList();

        if (single.Count > 0) return new List<List<LmTile>> { single[0] };

        // 需要多组叠加。贪心：按分数排序，累加到 30
        var sorted = groups.OrderByDescending(g => Score(g)).ToList();
        var chosen = new List<List<LmTile>>();
        var used = new HashSet<string>();
        var total = 0;

        foreach (var g in sorted)
        {
            var key = string.Join(",", g.Select(t => $"{t.Color}:{t.Num}:{t.Wild}").OrderBy(s => s));
            // 不能和已选的重叠（同一张牌不能用两次）
            if (g.Any(t => used.Contains($"{t.Color}:{t.Num}:{t.Wild}"))) continue;

            chosen.Add(g);
            foreach (var t in g) used.Add($"{t.Color}:{t.Num}:{t.Wild}");
            total += Score(g);

            if (total >= BreakIceThreshold) return chosen;
        }

        // 凑不够 30 → 破不了冰，返回空（去摸牌）
        return new List<List<LmTile>>();
    }

    /// <summary>破冰后：尽量多出牌。</summary>
    private static List<List<LmTile>> FindBestAfterBreakIce(
        List<List<LmTile>> groups, LmSnapshot snap)
    {
        // 贪心：每次选「张数最多且不与已选重叠」的组
        var chosen = new List<List<LmTile>>();
        var used = new HashSet<string>();

        foreach (var g in groups)
        {
            if (g.Any(t => used.Contains($"{t.Color}:{t.Num}:{t.Wild}"))) continue;

            chosen.Add(g);
            foreach (var t in g) used.Add($"{t.Color}:{t.Num}:{t.Wild}");
        }

        return chosen;
    }

    /// <summary>
    /// 规划一次完整的出牌：既要出新牌组，也要**接到场上已有牌组**，
    /// 还要能**重组桌面**（从场上的牌组里取牌，跟自己手牌拼成新组）。
    ///
    /// 为什么必须支持重组：
    ///   场上有一组 13,13,13,13（四色群组），我手里有 11红、12红。
    ///   光会「接两端」的话，这手牌永远出不去 —— 因为 13 已经满了。
    ///   但规则允许取走其中一张 13，用 11红 12红 13红 组成顺组。
    ///
    /// 返回的每组都标明「这些牌从哪来」（手牌 / 场上某组），
    /// 执行时要先把场上的牌拖出来，再按新分组摆好。
    /// </summary>
    public static List<LmPlayGroup> PlanPlay(LmSnapshot snap)
    {
        var result = new List<LmPlayGroup>();

        // 1) 纯手牌能组的牌组（破冰前只允许这种）
        var handGroups = FindAllGroups(snap.Hand);

        if (!snap.HasBrokenIce)
        {
            var breakIce = FindBestBreakIce(handGroups);
            foreach (var g in breakIce)
                result.Add(new LmPlayGroup { Tiles = g, Source = LmGroupSource.Hand });
            return result;
        }

        // 2) 破冰后：优先把手牌接到场上已有牌组的两端（最省事、最安全）
        var attach = FindAttachOptions(snap);
        var usedHand = new HashSet<string>();

        foreach (var (boardGroup, tile, atEnd) in attach)
        {
            var key = $"{tile.Num}:{tile.Color}:{tile.Wild}";
            if (usedHand.Contains(key)) continue;
            usedHand.Add(key);

            result.Add(new LmPlayGroup
            {
                Tiles = new List<LmTile> { tile },
                Source = LmGroupSource.Hand,
                AttachTo = boardGroup,
                AttachAtEnd = atEnd
            });
        }

        // 3) 重组桌面：从场上牌组里取牌，跟手牌拼成更大的组
        //
        // 典型场景：场上 13,13,13,13，手里 11红 12红
        //   → 取一张 13红，组成 11红 12红 13红（顺组）
        //   → 场上剩 13,13,13，仍是合法群组
        //
        // ⚠ 重组默认关闭（AllowRestructure = false）。
        //
        // 原因是执行层面不可靠：抽出来的那张牌要先单独落到空地，
        // 这个**中间状态**在页面上是非法牌组（孤零零一张）。
        // 页面能容忍到「确认摆放」才校验，但 Bot 每拖一张就重新探测棋盘，
        // 探到的是一张孤立牌 —— 后续判断全乱。
        // 现场表现：`[重组 7橙 8橙+场上9橙]` 被拒，然后同一方案反复重试，
        // 连带把棋盘弄脏，后面每一手都跟着失败。
        //
        // 收益也有限（只在特定局面能多出 1~2 张），不值得拿整局稳定性换。
        if (AllowRestructure)
        {
            var restructured = FindRestructurePlays(snap, usedHand);
            result.AddRange(restructured);
        }

        // 4) 剩下的手牌反复组新牌组，直到再也组不出。
        //
        // ⚠ 这里必须是**循环**，不能只跑一遍 FindAllGroups。
        // 一回合可以部署多个牌组，目标是尽量把手牌打空；
        // 只跑一遍的话，手里 `10蓝 10蓝 10红 11橙 11蓝 11蓝 12蓝 12蓝 12橙`
        // 这种能拆出好几组的牌，只会出一两组就停手，
        // 剩下的全砸在手里 —— 现场截图就是这样，26 张只出了 8 张。
        //
        // ⚠ 也不能只用「张数最多优先」这一种贪心：
        // 手里有 1 组 5 张 + 2 组各 3 张（共 6 张）时，
        // 先拿 5 张那组会导致剩下 6 张再也组不起来，出牌数反而更少。
        // 所以跑几种不同的排序策略，取「出牌张数最多」的那个。
        var pool = new List<LmTile>(snap.Hand);
        foreach (var t in snap.Hand)
        {
            if (usedHand.Contains($"{t.Num}:{t.Color}:{t.Wild}"))
                pool.Remove(t);
        }

        List<List<LmTile>>? bestPicked = null;

        // 三种贪心策略：张数优先 / 分数优先 / 张数少优先（尽量多拆几组）
        var orderings = new Func<List<List<LmTile>>, List<List<LmTile>>>[]
        {
            g => g.OrderByDescending(x => x.Count).ThenByDescending(x => Score(x)).ToList(),
            g => g.OrderByDescending(x => Score(x)).ThenByDescending(x => x.Count).ToList(),
            g => g.OrderBy(x => x.Count).ThenByDescending(x => Score(x)).ToList()
        };

        foreach (var order in orderings)
        {
            var picked = GreedyPickAll(pool, order);
            if (bestPicked == null || picked.Count > bestPicked.Count)
                bestPicked = picked;
        }

        foreach (var g in bestPicked ?? new List<List<LmTile>>())
            result.Add(new LmPlayGroup { Tiles = g, Source = LmGroupSource.Hand });

        return result;
    }

    /// <summary>
    /// 反复挑牌组直到挑不出来，返回所有挑中的组。
    /// <paramref name="order"/> 决定每次挑哪一个候选。
    /// </summary>
    private static List<List<LmTile>> GreedyPickAll(
        List<LmTile> pool, Func<List<List<LmTile>>, List<List<LmTile>>> order)
    {
        var picked = new List<List<LmTile>>();
        var work = new List<LmTile>(pool);

        while (true)
        {
            var candidates = FindAllGroups(work)
                .Where(g => g.Count > 0 && IsValidGroup(g, out _))
                .ToList();

            if (candidates.Count == 0) break;

            var pick = order(candidates)[0];

            // 从池子里按引用移除，避免同数字同色的多张被一起吞掉
            foreach (var t in pick)
            {
                var idx = work.FindIndex(x => ReferenceEquals(x, t));
                if (idx < 0)
                    idx = work.FindIndex(x => x.Num == t.Num && x.Color == t.Color && x.Wild == t.Wild);
                if (idx >= 0) work.RemoveAt(idx);
            }

            picked.Add(pick);
        }

        return picked;
    }

    /// <summary>
    /// 找「从场上牌组取牌 + 手牌」拼成新组的机会。
    ///
    /// 只处理最稳妥的一种：场上某个群组（同数字、多种颜色）里取一张，
    /// 跟手里同色的连续数字拼成顺组。
    /// 例：场上 13,13,13,13（红黑蓝橙），手里 11红 12红
    ///     → 取 13红 + 11红 12红 = 11,12,13 红（顺组）
    ///     → 场上剩 13,13,13，合法
    ///
    /// 复杂的多组交叉重组不做：容易把桌面拆坏、被判违规，
    /// 收益也不如「稳稳多出一组」。
    /// </summary>
    private static List<LmPlayGroup> FindRestructurePlays(
        LmSnapshot snap, HashSet<string> usedHand)
    {
        var result = new List<LmPlayGroup>();

        foreach (var boardGroup in snap.Board)
        {
            var normal = boardGroup.Tiles.Where(t => !t.Wild).ToList();
            if (normal.Count < MinSetLength) continue;

            // 只看群组（同数字多色），且取走一张后仍合法（≥3 张）
            var isSet = normal.All(t => t.Num == normal[0].Num);
            if (!isSet) continue;
            if (boardGroup.Tiles.Count - 1 < MinSetLength) continue;

            var setNum = normal[0].Num;

            // 场上这个群组里有哪些颜色
            foreach (var color in normal.Select(t => t.Color).Distinct())
            {
                // 手里得有同色的连续两张，能跟 setNum 连成 3 张顺组
                var sameColorHand = snap.Hand
                    .Where(t => !t.Wild && t.Color == color)
                    .Where(t => !usedHand.Contains($"{t.Num}:{t.Color}:{t.Wild}"))
                    .ToList();

                // 情况 A：setNum-1 和 setNum-2 都在手里 → 组成 [setNum-2, setNum-1, setNum]
                var a1 = sameColorHand.FirstOrDefault(t => t.Num == setNum - 1);
                var a2 = sameColorHand.FirstOrDefault(t => t.Num == setNum - 2);
                if (a1 != null && a2 != null)
                {
                    result.Add(new LmPlayGroup
                    {
                        Tiles = new List<LmTile> { a2, a1 },
                        Source = LmGroupSource.Hand,
                        StealFrom = boardGroup,
                        StealTile = normal.First(t => t.Color == color),
                        // 目标：把这三张摆成顺组
                        MergeWithSteal = true
                    });
                    usedHand.Add($"{a1.Num}:{a1.Color}:{a1.Wild}");
                    usedHand.Add($"{a2.Num}:{a2.Color}:{a2.Wild}");
                    continue;
                }

                // 情况 B：setNum+1 和 setNum+2 都在手里 → 组成 [setNum, setNum+1, setNum+2]
                var b1 = sameColorHand.FirstOrDefault(t => t.Num == setNum + 1);
                var b2 = sameColorHand.FirstOrDefault(t => t.Num == setNum + 2);
                if (b1 != null && b2 != null)
                {
                    result.Add(new LmPlayGroup
                    {
                        Tiles = new List<LmTile> { b1, b2 },
                        Source = LmGroupSource.Hand,
                        StealFrom = boardGroup,
                        StealTile = normal.First(t => t.Color == color),
                        MergeWithSteal = true
                    });
                    usedHand.Add($"{b1.Num}:{b1.Color}:{b1.Wild}");
                    usedHand.Add($"{b2.Num}:{b2.Color}:{b2.Wild}");
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 棋盘上所有可用的行（viewBox 的 y）。
    ///
    /// ⚠ 从 0 开始，不是从 10。
    ///
    /// 棋盘网格的 path 是 `m0,0h130v130h-130z`，即 (0,0) 到 (130,130)，
    /// 每 10 一格：列 0,10,…,130，行 0,10,…,130。
    /// 第 0 行和第 0 列都是**正常可用**的格子。
    ///
    /// 之前误以为「落在 0 会压边界、页面判无效」，于是从 10 开始排，
    /// 白白浪费了最上面一行和最左边一列 —— 用户的原话是
    /// 「不用0行0列！！！！！为什么为什么」。
    /// </summary>
    public static IEnumerable<int> AllBoardRows()
    {
        for (var y = 0; y <= 130; y += 10)
            yield return y;
    }

    /// <summary>
    /// 棋盘最左可用列。
    ///
    /// ⚠ 是 0，不是 10。棋盘网格从 x=0 开始（见 AllBoardRows 的说明）。
    /// </summary>
    public const int MinBoardCol = 0;

    /// <summary>棋盘最右可用列（网格到 x=130 为止）。</summary>
    public const int MaxBoardCol = 130;

    /// <summary>
    /// 找一个真正空着的起点（行 + 列），并**与已有牌组留出一格空隙**。
    ///
    /// 为什么不能只按「空行」找：实测棋盘会变成一列竖着占满 ——
    ///   第1行 x=10..40 被占、第2行 x=10..30 被占、第3行 x=10..30 被占
    /// 每行都「有牌」但右侧大片空着，只按行找会一路换行直到全撞格。
    ///
    /// 为什么必须留空隙：拉密是按「相邻的牌」自动分组的。
    /// 如果两组牌紧挨着放（比如 9,10,11 后面直接接 6,7,8），
    /// 页面会把它们连成一组 `9 10 11 6 7 8`，直接判定非法 ——
    /// 现场截图就是这样：12 12 12 6 7 9 10 🌝 挤成一行，全废。
    /// 所以候选位置的左右各留一格空。
    ///
    /// <param name="extra">本次回合内已经预定、但快照里还没有的格子（避免自己撞自己）。</param>
    /// </summary>
    public static (int Row, int Col) FindFreeSlot(
        LmSnapshot snap, int count, IEnumerable<(int X, int Y)>? extra = null)
    {
        var occupied = new HashSet<(int X, int Y)>();
        foreach (var g in snap.Board)
        {
            foreach (var t in g.Tiles)
                occupied.Add(((int)(Math.Round(t.X / 10) * 10), (int)(Math.Round(t.Y / 10) * 10)));
        }

        if (extra != null)
        {
            foreach (var e in extra)
                occupied.Add(((int)(Math.Round(e.X / 10.0) * 10), (int)(Math.Round(e.Y / 10.0) * 10)));
        }

        foreach (var y in AllBoardRows())
        {
            for (var x = MinBoardCol; x + (count - 1) * 10 <= MaxBoardCol; x += 10)
            {
                // 本组要占的格子
                var free = true;
                for (var k = 0; k < count; k++)
                {
                    if (occupied.Contains((x + k * 10, y))) { free = false; break; }
                }

                if (!free) continue;

                // 左右各留一格空隙：紧挨着已有牌组会被页面合并成一组
                if (occupied.Contains((x - 10, y))) continue;
                if (occupied.Contains((x + count * 10, y))) continue;

                return (y, x);
            }
        }
        // 棋盘满了（正常对局不会发生）→ 退回左上角
        return (AllBoardRows().First(), MinBoardCol);
    }

    /// <summary>
    /// 兼容旧调用：给某一行找一个空列。
    /// 该行整行都排满时返回 MinBoardCol。
    /// </summary>
    public static int FirstFreeCol(LmSnapshot snap) => MinBoardCol;

    /// <summary>
    /// 算第 rowIndex 个新牌组该放在哪一行（viewBox 的 y）。
    ///
    /// 桌面上已有的牌组会占掉一些行，新组要往下排，
    /// 否则会跟旧牌组叠在一起 —— 叠了就是非法牌组，整桌被拒。
    /// 行距 20（牌高 20），棋盘 y 范围 0~130。
    /// </summary>
    public static int NextBoardRow(LmSnapshot snap, int rowIndex)
    {
        // 按「行」统计占用：一行只要有任何一张牌，就认为整行在用。
        //
        // ⚠ 不能用 g.Y 直接取整：牌组的 Y 是「组内第一张牌」的 y，
        // 而同一组的牌 y 相同、不同组可能只差半格。
        // 更可靠的是把所有牌的 y 都收进来。
        var usedRows = new HashSet<int>();
        foreach (var g in snap.Board)
        {
            foreach (var t in g.Tiles)
                usedRows.Add((int)(Math.Round(t.Y / 10) * 10));

            if (g.Tiles.Count == 0)
                usedRows.Add((int)(Math.Round(g.Y / 10) * 10));
        }

        var found = 0;
        foreach (var y in AllBoardRows())
        {
            if (usedRows.Contains(y)) continue;
            if (found == rowIndex) return y;
            found++;
        }
        // 行用完了 → 退回一个没用过的行，至少别越界
        foreach (var y in AllBoardRows())
            if (!usedRows.Contains(y)) return y;

        return AllBoardRows().First();
    }

    /// <summary>
    /// 能不能把手牌接到场上已有牌组的两端（破冰后才允许）。
    ///
    /// 顺组：接在最小/最大数字的外侧，同色。
    /// 群组：同数字 + 颜色没重复 + 未满 4 张。
    /// </summary>
    public static List<(LmBoardGroup Group, LmTile Tile, bool AtEnd)> FindAttachOptions(LmSnapshot snap)
    {
        var result = new List<(LmBoardGroup, LmTile, bool)>();

        if (!snap.HasBrokenIce) return result;

        foreach (var g in snap.Board)
        {
            if (g.Tiles.Count == 0) continue;

            var normal = g.Tiles.Where(t => !t.Wild).ToList();
            if (normal.Count == 0) continue;

            var isSet = normal.All(t => t.Num == normal[0].Num);

            foreach (var tile in snap.Hand.Where(t => !t.Wild))
            {
                if (isSet)
                {
                    if (g.Tiles.Count >= MaxSetLength) continue;
                    if (tile.Num != normal[0].Num) continue;
                    if (normal.Any(t => t.Color == tile.Color)) continue;
                    result.Add((g, tile, true));
                }
                else
                {
                    if (tile.Color != normal[0].Color) continue;
                    var nums = normal.Select(t => t.Num).ToList();
                    var min = nums.Min();
                    var max = nums.Max();

                    // 边界检查：接末尾时右边得还有格，否则会算出 x=130
                    // 边界检查：接末尾时右边得还有格，接头部时左边得还有格。
                    // 不检查会算出 x=140 / x=-10，鼠标拖到棋盘外，落点无效。
                    //
                    // 棋盘范围是 0..130（见 AllBoardRows 的说明），
                    // 所以接末尾要求 maxX + 10 <= 130，接头部要求 minX - 10 >= 0。
                    //
                    // 「所有牌 X 都是 0」表示调用方没填坐标（单元测试），
                    // 这种情况不做边界限制，免得把合法局面误判成放不下。
                    var maxX = normal.Max(t => t.X);
                    var minX = normal.Min(t => t.X);
                    var hasCoords = normal.Any(t => t.X != 0 || t.Y != 0);

                    if (tile.Num == min - 1 && tile.Num >= 1)
                    {
                        if (!hasCoords || minX - 10 >= MinBoardCol)
                            result.Add((g, tile, false));
                    }
                    else if (tile.Num == max + 1 && tile.Num <= 13)
                    {
                        if (!hasCoords || maxX + 10 <= MaxBoardCol)
                            result.Add((g, tile, true));
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 在最新棋盘上找回「算方案时那一组」。
    ///
    /// 快照里的 X/Y 会过期：别的组接了牌、组内加了百搭，页面都会重排。
    /// 拿着旧坐标去接牌，落点就是错的，页面直接判非法。
    ///
    /// 匹配依据是**组里的牌面内容**（颜色 + 数字），不看坐标。
    /// 找不到就返回 null，调用方退回用原组。
    /// </summary>
    public static LmBoardGroup? FindGroupOnBoard(LmSnapshot live, LmBoardGroup? wanted)
    {
        if (wanted == null || wanted.Tiles.Count == 0) return null;

        // 用「排序后的牌面指纹」比对，避免被组内顺序影响
        var want = Fingerprint(wanted.Tiles);

        foreach (var g in live.Board)
        {
            if (g.Tiles.Count == 0) continue;
            if (Fingerprint(g.Tiles) == want) return g;
        }

        return null;
    }

    private static string Fingerprint(IEnumerable<LmTile> tiles) =>
        string.Join(",", tiles
            .Select(t => t.Wild ? "W" : $"{t.Color}:{t.Num}")
            .OrderBy(s => s, StringComparer.Ordinal));

    /// <summary>
    /// 在最新棋盘上找回某张具体的牌（重组时要把它拖到空地）。
    ///
    /// 和 FindGroupOnBoard 同样的道理：快照里的坐标会过期。
    /// 拖错牌比接错位置更严重 —— 整个棋盘都被弄乱，之后每一手都失败。
    /// </summary>
    public static LmTile? FindTileOnBoard(LmSnapshot live, LmTile? wanted)
    {
        if (wanted == null) return null;

        foreach (var g in live.Board)
        {
            foreach (var t in g.Tiles)
            {
                if (t.Wild != wanted.Wild) continue;
                if (wanted.Wild) return t;
                if (t.Num == wanted.Num && t.Color == wanted.Color) return t;
            }
        }

        return null;
    }

    /// <summary>
    /// 把一组牌排成「摆到棋盘上时的实际顺序」。
    ///
    /// ⚠ 引擎挑牌时只保证**组合合法**，不保证顺序。
    /// 比如它可能挑出 `9 11 12 🌝`（🌝 当 10 用），这在逻辑上就是 9-10-11-12，
    /// 但按原顺序摆上去，页面读到的是 `9 11 12 13` —— 非法牌组，整组作废。
    /// 现场就是这样：日志写「出牌 9橙 11橙 12橙 百搭」，
    /// 棋盘上真的成了 `9 11 12 🌝`。
    ///
    /// 顺组：按数字排，百搭插进它代表的那个空位。
    /// 群组：数字相同，按颜色排即可（顺序不影响合法性）。
    /// </summary>
    public static List<LmTile> OrderForPlacement(List<LmTile> tiles)
    {
        if (tiles.Count <= 1) return new List<LmTile>(tiles);

        var normal = tiles.Where(t => !t.Wild).ToList();
        var wilds = tiles.Where(t => t.Wild).ToList();

        // 群组（同数字）：颜色顺序无所谓，把百搭放末尾也能被认成补色
        if (normal.Count > 0 && normal.All(t => t.Num == normal[0].Num))
            return normal.Concat(wilds).ToList();

        // 顺组：先算出完整的数字区间，再把牌按位置填进去，百搭补空缺。
        //
        // ⚠ 不能「逐个把百搭插进空档」：那样两个百搭会都往后延伸，
        // 10,12,13 加两个百搭会排成 10,11,12,13,14 —— 14 根本不存在。
        // 现场就是这样：日志「出牌 10橙 12橙 13橙 百搭 百搭」被页面拒绝两次。
        var nums = normal.Select(t => t.Num).OrderBy(n => n).ToList();
        var min = nums[0];
        var max = nums[^1];
        var total = normal.Count + wilds.Count;

        // 内部空档数：铺满 min..max 还缺几个位置
        var gaps = (max - min + 1) - normal.Count;

        // 多余的百搭往两头延伸，优先往后，顶到 13 再往前
        var extra = wilds.Count - gaps;
        var low = min;
        var high = max;

        while (extra > 0)
        {
            if (high < 13) { high++; extra--; continue; }
            if (low > 1) { low--; extra--; continue; }
            break;   // 1..13 都占满，实在放不下
        }

        // 区间长度必须正好等于总张数，否则说明百搭太多塞不进 1..13
        if (high - low + 1 != total) return new List<LmTile>(tiles);

        var byNum = normal.GroupBy(t => t.Num)
            .ToDictionary(g => g.Key, g => new Queue<LmTile>(g));

        var result = new List<LmTile>(total);
        var wi = 0;

        for (var n = low; n <= high; n++)
        {
            if (byNum.TryGetValue(n, out var q) && q.Count > 0)
                result.Add(q.Dequeue());
            else if (wi < wilds.Count)
                result.Add(wilds[wi++]);
            else
                return new List<LmTile>(tiles);   // 百搭不够，理论上不会发生
        }

        return result;
    }
}

/// <summary>一组要打出的牌，以及它们的来源/落点。</summary>
public sealed class LmPlayGroup
{
    /// <summary>要摆成一组的手牌。</summary>
    public List<LmTile> Tiles { get; set; } = new();

    public LmGroupSource Source { get; set; } = LmGroupSource.Hand;

    /// <summary>接到哪个场上牌组（null = 摆成新牌组）。</summary>
    public LmBoardGroup? AttachTo { get; set; }

    /// <summary>接在组的尾部（true）还是头部（false）。</summary>
    public bool AttachAtEnd { get; set; }

    /// <summary>要从哪个场上牌组取牌（重组桌面）。</summary>
    public LmBoardGroup? StealFrom { get; set; }

    /// <summary>要取走的那张场上牌。</summary>
    public LmTile? StealTile { get; set; }

    /// <summary>Tiles + StealTile 拼成一组新的顺组/群组。</summary>
    public bool MergeWithSteal { get; set; }
}

public enum LmGroupSource
{
    Hand,
    Board
}