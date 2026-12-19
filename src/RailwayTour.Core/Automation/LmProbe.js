/*
 * 拉密（Rummikub）页面探测脚本。
 *
 * 页面用 **SVG** 渲染，不是 DOM 文本。实地抓取确认的结构：
 *
 *   <svg viewBox="-2,-2,134,184">
 *     <path .../>                         ← 棋盘网格线（背景）
 *     <g transform="translate(0,140)">
 *       <rect fill="#f8f8f8" stroke="black" .../>   ← 牌底
 *       <text fill="#dc2626" x="5" y="5">1</text>   ← 数字，颜色靠 fill 区分
 *     </g>
 *     ...
 *   </svg>
 *
 * 坐标系：
 *   · 主牌区 y ∈ [0,130]，x ∈ [0,130]
 *   · 手牌区 y ∈ [140,180]，每张牌宽 10，从左到右排列
 *   · 牌的左上角就是 translate 的 (tx, ty)，牌尺寸 10×20
 *
 * 颜色映射（text 的 fill）：
 *   #dc2626 → 红    #012 → 黑    #3b82f6 → 蓝    #fb923c → 橙
 *   （万能用特殊标记，见下方 wild 判断）
 *
 * 输出字段与 LmSnapshot 对应。
 */
(function () {
  'use strict';

  function norm(s) { return (s || '').replace(/\s+/g, ' ').trim(); }

  var url = location.href;
  var m = url.match(/\/lm(?:\/([a-z0-9]+))?/i);
  var roomId = (m && m[1]) ? m[1] : '';
  var isSolo = url.indexOf('?s') >= 0 || url.indexOf('&s') >= 0;

  var body = document.body ? (document.body.innerText || '') : '';

  // ---------- 颜色映射 ----------

  var COLOR_BY_FILL = {
    '#dc2626': 'red',
    '#012': 'black',
    '#000': 'black',
    '#3b82f6': 'blue',
    '#fb923c': 'orange',
    '#f59e0b': 'orange'
  };

  function colorOf(fill) {
    if (!fill) return 'unknown';
    var f = String(fill).toLowerCase().trim();
    if (COLOR_BY_FILL[f]) return COLOR_BY_FILL[f];
    return 'unknown';
  }

  // ---------- 解析所有牌 ----------

  var svg = document.querySelector('svg[viewBox]');
  var handTiles = [];
  var boardGroups = [];   // 桌面上的牌组（每组若干牌）
  var strayTiles = [];    // 掉在棋盘区与手牌区之间空隙里的牌

  if (svg) {
    var gs = [].slice.call(svg.querySelectorAll('g'));
    var all = [];

    gs.forEach(function (g) {
      var rect = g.querySelector('rect');
      var text = g.querySelector('text');
      if (!rect || !text) return;

      var tr = g.getAttribute('transform') || '';
      var tm = tr.match(/translate\(\s*([-\d.]+)[,\s]+([-\d.]+)\s*\)/);
      if (!tm) return;

      var tx = parseFloat(tm[1]);
      var ty = parseFloat(tm[2]);

      var numText = norm(text.textContent);
      var num = parseInt(numText, 10);

      // 百搭牌显示的不是数字，而是表情图标。
      //
      // ⚠ 豪华版有四种百搭，规则完全不同，不能一律当「传统百搭」：
      //   🌝 传统：代替任意一张牌
      //   ⏩ 双重：顺组里顶两张连续数字
      //   🌓 变色：只用于顺组，且两侧颜色必须不同
      //   🪞 镜像：两侧必须镜像对称，数值 0
      // 混用会算出非法牌组（现场就是 5 6 7 8 10 11 🪞 🪞 被红框拒绝）。
      var isWild = !/^\d+$/.test(numText);
      var wildKind = 'none';
      if (isWild) {
        if (numText.indexOf('🪞') >= 0 || numText.indexOf('🔮') >= 0) wildKind = 'mirror';
        else if (numText.indexOf('⏩') >= 0) wildKind = 'double';
        else if (numText.indexOf('🌓') >= 0) wildKind = 'colorChange';
        else if (numText.indexOf('🌝') >= 0) wildKind = 'normal';
        else wildKind = 'unknown';
      }

      all.push({
        x: tx,
        y: ty,
        num: isNaN(num) ? 0 : num,
        label: numText,
        color: colorOf(text.getAttribute('fill')),
        wild: isWild,
        wildKind: wildKind
      });
    });

    // 手牌区：y >= 135。
    //
    // 手牌每行排 13 张（x=0,10,...,120），第 14 张起换到第二行 y=150。
    // 所以 y=150 只是「第二行」，跟百搭、选中都没有关系。
    handTiles = all.filter(function (t) { return t.y >= 135; })
      .sort(function (a, b) {
        if (a.y !== b.y) return a.y - b.y;   // 第一行在前
        return a.x - b.x;
      });

    // 桌面牌组：y <= 130
    //
    // ⚠ 棋盘区只到 y=130（网格 path 是 m0,0h130v130h-130z），
    // 手牌区从 y=140 开始。131~139 是**两边都不属于的空隙**。
    //
    // 拖拽失败时牌会掉进这个空隙（实测 y=132.6）。
    // 原来按「y<135 就算棋盘」，这种牌会被当成棋盘牌 ——
    // 棋盘上于是多出一张孤零零的牌，整盘非法，
    // 之后每次「确认摆放」都被拒，而「清空本回合操作」又清不掉它。
    // 现场就是这样卡死的：棋盘上只有一张 13 在 y=132.6。
    strayTiles = all.filter(function (t) {
      // 掉在棋盘区与手牌区之间的空隙里
      if (t.y > 130 && t.y < 140) return true;
      // 落在棋盘内、但没对准格子（拖动失败停在半格）
      if (t.y <= 130) {
        var onX = Math.abs(t.x - Math.round(t.x / 10) * 10) < 1.5;
        var onY = Math.abs(t.y - Math.round(t.y / 10) * 10) < 1.5;
        return !onX || !onY;
      }
      return false;
    });
    var deskTiles = all.filter(function (t) { return t.y <= 130; })
      .sort(function (a, b) {
        if (Math.abs(a.y - b.y) > 3) return a.y - b.y;
        return a.x - b.x;
      });

    var cur = null;
    deskTiles.forEach(function (t) {
      if (cur && Math.abs(cur.y - t.y) <= 3 && (t.x - cur.lastX) <= 11) {
        cur.tiles.push(t);
        cur.lastX = t.x;
      } else {
        cur = { y: t.y, lastX: t.x, tiles: [t] };
        boardGroups.push(cur);
      }
    });
  }

  // ---------- 阶段 ----------

  var phase = 'Unknown';

  if (/桌游列表/.test(body) && !/拉密/.test(body)) phase = 'Home';
  else if (/单人模式/.test(body) && /摸一张牌/.test(body)) phase = 'Solo';
  else if (/选择座位加入游戏|观战中/.test(body) && !/摸一张牌/.test(body)) phase = 'Waiting';
  else if (/房间号/.test(body) && !/摸一张牌/.test(body)) phase = 'Waiting';
  else if (/摸一张牌|确认摆放/.test(body)) phase = 'Playing';

  // ---------- 我的状态 ----------

  // 「已摸 0 张牌（未破冰）」
  var drawn = 0;
  var dm = body.match(/已摸\s*(\d+)\s*张牌/);
  if (dm) drawn = parseInt(dm[1], 10);

  // 回合号「第 49 回合」。
  //
  // Bot 用这个判断「本回合是否已经做过动作」。
  // 只用「手牌数 + 桌面组数」会出错：摸一张又出一张，手牌数就回到原值，
  // 会被误判成「这回合做过」，Bot 从此再也不动（现场停了 27 分钟）。
  var turn = 0;
  var tm = body.match(/第\s*(\d+)\s*回合/);
  if (tm) turn = parseInt(tm[1], 10);

  // 破冰状态。
  //
  // ⚠ 不能用「已摸 N 张牌」这段文字判断 —— 破冰之后页面**不再显示它**。
  // 破冰后「没有未破冰字样」成立、「有已摸字样」不成立，
  // 结果永远判成「未破冰」，于是 FindAttachOptions 直接返回空，
  // Bot 只能一直摸牌。现场就是这样空转了一百多回合，
  // 手牌 20/23 张却一张都接不上。
  //
  // 正确判断：没有「未破冰」字样，且桌面上已经有牌（或已经摸过牌）。
  var hasBrokenIce = body.indexOf('未破冰') < 0 && (boardGroups.length > 0 || drawn > 0);

  // 牌堆是不是空了。
  //
  // ⚠ 牌堆空了以后，「摸一张牌」按钮**仍然可点**（class 里没有 cursor-not-allowed），
  // 点了只会弹一句「牌堆已经空了，无法摸牌」，回合不推进。
  // Bot 不知道这件事，就一直点摸牌空转 —— 现场截图里满屏「已摸一张牌」就是这么来的。
  var deckEmpty = body.indexOf('牌堆已经空了') >= 0 || body.indexOf('无法摸牌') >= 0;

  // ---------- 座位（必须在 myTurn 之前，myTurn 要用它判断 ⏰️） ----------

  var seats = [];
  for (var i = 0; i < 8; i++) {
    var el = document.getElementById('userseat' + i);
    if (!el) continue;
    var st = norm(el.innerText);
    seats.push({
      seat: i + 1,
      occupied: st.length > 0,
      isMe: st.indexOf('我') >= 0,
      isOwner: st.indexOf('房主') >= 0,
      text: st
    });
  }

  var mySeat = 0;
  for (var s = 0; s < seats.length; s++) if (seats[s].isMe) mySeat = seats[s].seat;

  // 轮到我了吗
  //
  // ⚠ 页面没有「轮到你」文字，而且 ⏰️ 会同时出现在多个座位上
  // （实地确认：两个玩家的头像旁都有 ⏰️，它只是个计时器图标，
  //  不是「当前行动者」标记）。所以不能只看「我有没有 ⏰️」。
  //
  // 可靠信号是「回合内操作按钮」是否可点，但要分清两种状态：
  //
  //   还没出牌 → 「摸一张牌」可点、「确认摆放」不可点
  //   已经出牌 → 「摸一张牌」不可点、「确认摆放」可点  ← 这一种最容易漏
  //
  // ⚠ 原来只看「摸一张牌」可不可点，于是「已出牌、等确认」的窗口
  // 被判成「不是我的回合」，Bot 就一直等 —— 对面也在等，整局死锁。
  // 现场：两个窗口 myTurn 都是 false，回合停在第 2 回合不动，
  // 而 ai 窗口的「确认摆放」明明是可点的。
  //
  // 所以只要「摸一张牌」或「确认摆放」有一个可点，就说明轮到我。
  var myTurn = false;
  var needsConfirm = false;

  if (phase === 'Solo') {
    myTurn = true;      // 单人模式永远是我
  } else if (phase === 'Playing') {
    var bs2 = [].slice.call(document.querySelectorAll('button'));

    function findBtn(name) {
      for (var bi = 0; bi < bs2.length; bi++) {
        if (norm(bs2[bi].innerText) === name) return bs2[bi];
      }
      return null;
    }

    function isBlocked(b) {
      if (!b) return true;
      if (b.disabled === true) return true;
      if (b.getAttribute('aria-disabled') === 'true') return true;
      return b.classList.contains('cursor-not-allowed')
        || b.classList.contains('pointer-events-none');
    }

    var drawBtn = findBtn('摸一张牌');
    var confirmBtn = findBtn('确认摆放');
    var resetBtn = findBtn('清空本回合操作');

    // 任一「回合内操作」可点 → 轮到我
    myTurn = !isBlocked(drawBtn) || !isBlocked(confirmBtn) || !isBlocked(resetBtn);

    // 全都不存在（页面还没渲染完）时，保守当作不是我的回合
    if (!drawBtn && !confirmBtn && !resetBtn) myTurn = false;

    // 已经摆好牌、等确认？
    //
    // 这个状态必须单独告诉 Bot：此时该点「确认摆放」，
    // 而不是重新算一遍方案再摆（那会把已经摆好的牌全清掉重来）。
    needsConfirm = !isBlocked(confirmBtn);
  }

  // ---------- 按钮 ----------

  var buttons = [].slice.call(document.querySelectorAll('button')).map(function (b) {
    return norm(b.innerText);
  }).filter(function (t) { return t; });

  var available = [];
  if (phase === 'Waiting') {
    var joinCount = [].slice.call(document.querySelectorAll('button,div,span')).filter(function (x) {
      return norm(x.innerText) === '加入' && x.offsetParent !== null;
    }).length;
    if (joinCount > 0) available.push('Join');
    if (body.indexOf('开始游戏') >= 0) available.push('StartGame');
  }
  if (phase === 'Playing' || phase === 'Solo') {
    if (buttons.indexOf('摸一张牌') >= 0) available.push('DrawTile');
    if (buttons.indexOf('确认摆放') >= 0) available.push('ConfirmPlacement');
    if (buttons.indexOf('清空本次操作') >= 0) available.push('ResetTurn');
    if (buttons.indexOf('整理手牌') >= 0) available.push('SortHand');
  }

  // ---------- 版本（经典/豪华） ----------
  //
  // ⚠ 不能只搜文字！两个版本名会**同时出现在页面上**
  // （单人模式的选择条里并排列着「经典版（2 百搭）」「豪华版（8 百搭）」），
  // 用 indexOf('经典版') 永远命中，之前就因此一直误报经典版。
  // 必须看哪个 radio 是 checked。
  var deckMode = '';
  var deckLabels = [].slice.call(document.querySelectorAll('label.choice'));
  for (var di = 0; di < deckLabels.length; di++) {
    var dlab = deckLabels[di];
    var dtxt = norm(dlab.innerText);
    if (dtxt.indexOf('经典版') < 0 && dtxt.indexOf('豪华版') < 0) continue;
    var dinp = dlab.querySelector('input');
    if (dinp && dinp.checked) { deckMode = dtxt; break; }
  }

  // 兜底：没有 radio（比如对局中选项被收起）就看标题里的【】标记
  if (!deckMode) {
    var dm = body.match(/【(经典版|豪华版)】/);
    if (dm) deckMode = dm[1] === '豪华版' ? '豪华版（8 百搭）' : '经典版（2 百搭）';
  }

  return JSON.stringify({
    game: 'lm',
    url: url,
    roomId: roomId,
    solo: isSolo,
    phase: phase,
    mySeat: mySeat,
    isOwner: seats.some(function (x) { return x.isMe && x.isOwner; }),
    myTurn: myTurn,
    needsConfirm: needsConfirm,
    drawn: drawn,
    turn: turn,
    hasBrokenIce: hasBrokenIce,
    deckEmpty: deckEmpty,
    strayCount: strayTiles.length,
    deckMode: deckMode,
    hand: handTiles.map(function (t) {
      return { num: t.num, label: t.label, color: t.color, wild: t.wild, wildKind: t.wildKind, x: t.x, y: t.y };
    }),
    board: boardGroups.map(function (g, idx) {
      return {
        index: idx,
        y: g.y,
        tiles: g.tiles.map(function (t) {
          // ⚠ 必须带上 y！漏掉的话每张棋盘牌的 Y 都是 0，
          // 「找空位」就会以为 (10,10) 还空着，把新牌摞到已有的牌上，
          // 页面报「这里已经有牌了」/ 判定无效，牌弹回来。
          return { num: t.num, label: t.label, color: t.color, wild: t.wild, wildKind: t.wildKind, x: t.x, y: t.y };
        })
      };
    }),
    seats: seats,
    availableActions: available,
    buttons: buttons.slice(0, 20),
    statusText: body.slice(0, 500)
  });
})();
