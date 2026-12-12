/* 牛头王（6 nimmt!）页面探测
 *
 * 已核实的页面结构：
 *   · 首页按钮「👥 进入房间」，输入框 placeholder="输入房间号，进指定房间"
 *   · 创建房间是 <a href="/ntw/xxxx">（不是按钮）
 *   · 房间：座位 #userseat0..N，空位有「加入」或「换位」按钮
 *   · 昵称输入框 placeholder="新的名字"
 *   · 人数是 input[type=radio]，label 文字 "2人".."16人"
 *   · 牌库模式 / 放牌模式也是 radio，label 是完整选项文字
 *   · 开局按钮「开始游戏」/「打乱座位并开始游戏」
 *
 *   · 牌桌行：div#ntw-slot-{行}-{列}，每行 5 个槽位，有牌时文本是 "7 🐮"
 *   · 手牌：div.cursor-pointer，内含 span 数字 + span 牛头串
 *   · 出牌按钮「选一张牌打出」
 */
(function () {
  function norm(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
  function txt(el) { return el ? norm(el.innerText || el.textContent || '') : ''; }

  // 安全截断：不要切在代理对（emoji）中间。
  // 切出半个 emoji 会让 JSON 出现孤立 \ud83d，System.Text.Json 会拒绝整份结果。
  function safeSlice(s, n) {
    s = s || '';
    if (s.length <= n) return s;
    var end = n;
    var code = s.charCodeAt(end - 1);
    if (code >= 0xD800 && code <= 0xDBFF) end -= 1;   // 末尾是高位代理，退一个
    return s.slice(0, end);
  }
  function btns() { return [].slice.call(document.querySelectorAll('button')); }
  function btnExact(name) {
    for (var i = 0; i < btns().length; i++) if (txt(btns()[i]) === name) return btns()[i];
    return null;
  }
  function isDisabled(b) {
    if (!b) return true;
    if (b.disabled) return true;
    if (b.getAttribute('aria-disabled') === 'true') return true;
    return false;
  }

  var out = {
    game: 'ntw',
    url: location.href,
    roomId: '',
    phase: 'Unknown',
    isMyTurn: false,
    mySeat: 0,
    isOwner: false,
    statusText: '',
    seats: [],
    joinableSeats: [],
    nicknameInput: false,
    hand: [],
    rows: [],
    played: [],
    chosenCount: 0,
    playerCount: 0,
    round: 0,
    canChoose: false,
    mustTakeRow: false,
    availableActions: [],
    myBulls: 0,
    selectedCard: 0
  };

  var m = location.pathname.match(/\/ntw\/([^\/?#]+)/);
  if (m) out.roomId = m[1];

  var bodyText = norm(document.body.innerText);

  // ---------- 座位 ----------
  // 空位的按钮是「加入」（还没人坐）或「换位」（我已坐，可换过去）。
  [].slice.call(document.querySelectorAll('[id^="userseat"]')).forEach(function (el) {
    var idx = parseInt((el.id || '').replace('userseat', ''), 10);
    if (isNaN(idx)) return;
    var t = txt(el);
    var b = el.querySelector('button');
    var btnText = b ? txt(b) : '';
    var vacant = btnText.indexOf('加入') >= 0 || btnText.indexOf('换位') >= 0;

    var seat = {
      seat: idx + 1,
      occupied: !vacant,
      isMe: t.indexOf('我') >= 0,
      isOwner: t.indexOf('房主') >= 0,
      text: t.slice(0, 40),
      bulls: 0
    };
    // 座位文字里的「N 🐮」是当前牛头数
    var bm = t.match(/(\d+)\s*🐮/);
    if (bm) seat.bulls = parseInt(bm[1], 10);

    out.seats.push(seat);
    if (vacant) out.joinableSeats.push(idx + 1);
    if (seat.isMe) { out.mySeat = seat.seat; out.isOwner = seat.isOwner; out.myBulls = seat.bulls; }
  });

  // 只用来判断「昵称输入框还在不在」，所以返回布尔值。
  // 千万别把 CSS 选择器当值塞进去：里面含有 \"，
  // 会提前闭合 JSON 字符串，导致整份探测结果解析失败。
  out.nicknameInput = !!document.querySelector('input[placeholder="新的名字"]');

  // ---------- 牌桌 4 行 ----------
  // div#ntw-slot-{行}-{列}
  var slotMap = {};
  [].slice.call(document.querySelectorAll('[id^="ntw-slot-"]')).forEach(function (el) {
    var mm = el.id.match(/^ntw-slot-(\d+)-(\d+)$/);
    if (!mm) return;
    var r = parseInt(mm[1], 10), c = parseInt(mm[2], 10);
    if (!slotMap[r]) slotMap[r] = [];
    var t = txt(el);
    if (!t) return;
    // "7 🐮" → 7
    var nm = t.match(/^(\d{1,3})/);
    if (!nm) return;
    var card = parseInt(nm[1], 10);
    if (card < 1 || card > 104) return;
    slotMap[r].push({ col: c, card: card });
  });

  Object.keys(slotMap).sort(function (a, b) { return a - b; }).forEach(function (rk) {
    var cards = slotMap[rk].sort(function (a, b) { return a.col - b.col; })
      .map(function (x) { return x.card; });
    var bulls = 0;
    for (var i = 0; i < cards.length; i++) bulls += bullsOf(cards[i]);
    out.rows.push({
      index: parseInt(rk, 10),
      cards: cards,
      last: cards.length ? cards[cards.length - 1] : 0,
      bulls: bulls,
      room: Math.max(0, 5 - cards.length)
    });
  });

  // ---------- 我的手牌 ----------
  // 手牌容器：包含「我的手牌」标题的那个 div 的兄弟
  var handTitle = null;
  var tw = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  while (tw.nextNode()) {
    if ((tw.currentNode.nodeValue || '').indexOf('我的手牌') >= 0) {
      handTitle = tw.currentNode.parentElement;
      break;
    }
  }
  if (handTitle) {
    var box = handTitle.parentElement;
    if (box) {
      [].slice.call(box.querySelectorAll('div.cursor-pointer')).forEach(function (cardEl) {
        var spans = cardEl.querySelectorAll('span');
        if (spans.length < 1) return;
        var numText = norm(spans[0].textContent);
        var nm = numText.match(/^(\d{1,3})$/);
        if (!nm) return;
        var card = parseInt(nm[1], 10);
        if (card >= 1 && card <= 104 && out.hand.indexOf(card) < 0) out.hand.push(card);

        // 选中态：class 里有 border-orange-500 / -translate-y-1
        var cls = cardEl.getAttribute('class') || '';
        if (cls.indexOf('border-orange-500') >= 0 || cls.indexOf('-translate-y-1') >= 0)
          out.selectedCard = card;
      });
    }
  }
  out.hand.sort(function (a, b) { return a - b; });

  // ---------- 状态与阶段 ----------
  // 只取「第N轮…」这一小段，别把整页文字塞进来。
  var statusLine = '';
  var sm = bodyText.match(/第\s*\d+\s*轮[^。]{0,80}/);
  if (sm) statusLine = sm[0];
  else {
    var lm = bodyText.match(/(等待|请选择|吃下|等待房主)[^。]{0,60}/);
    if (lm) statusLine = lm[0];
  }
  // 截断时不能切在 emoji 中间：切出半个代理项会让 JSON 里出现孤立的 \ud83d，
  // System.Text.Json 直接拒绝解析，整份探测结果作废。
  out.statusText = safeSlice(statusLine, 120);

  var rm = bodyText.match(/第\s*(\d+)\s*轮/);
  if (rm) out.round = parseInt(rm[1], 10);

  var cm = bodyText.match(/\((\d+)\s*\/\s*(\d+)\)/);
  if (cm) {
    out.chosenCount = parseInt(cm[1], 10);
    out.playerCount = parseInt(cm[2], 10);
  } else {
    out.playerCount = out.seats.filter(function (s) { return s.occupied; }).length;
  }

  // 能不能选牌：看底部那个按钮。
  // 未选牌时文字是「选一张牌打出」；选中某张后变成「出 N」。
  // 所以只要存在这两种文字之一的按钮，就说明轮到我选牌了。
  var chooseBtn = btnExact('选一张牌打出');
  if (!chooseBtn) {
    for (var bi = 0; bi < btns().length; bi++) {
      var bt = txt(btns()[bi]);
      if (/^出\s*\d{1,3}$/.test(bt)) { chooseBtn = btns()[bi]; break; }
    }
  }
  out.canChoose = !!chooseBtn && !isDisabled(chooseBtn) && out.hand.length > 0;

  // ---------- 是否正在等我选择收走一行 ----------
  // 唯一可靠判据：页面上真的出现了「收第N行（X🐮）」按钮。
  //
  // 之前用手牌推演（「所有手牌都接不上」）判断，但那只在**出牌前**成立。
  // 一旦牌已经打出去、页面进入待收行状态，手牌里还有别的牌能接上，
  // 推演结果就是 false，Bot 于是傻等 —— 而页面其实在等它点「收第N行」。
  var takeRowBtns = [];
  for (var ti = 0; ti < btns().length; ti++) {
    var tt = txt(btns()[ti]);
    if (/^收第\d+行/.test(tt)) takeRowBtns.push(tt);
  }
  out.takeRowOptions = takeRowBtns;
  out.mustTakeRow = takeRowBtns.length > 0;

  // ---------- 阶段 ----------
  var hasBoard = document.querySelectorAll('[id^="ntw-slot-"]').length > 0;
  var inRoom = !!out.roomId;
  var mySeatOccupied = out.seats.some(function (s) { return s.isMe; });

  // 唯一可靠的结算判据：页面上真的有「下一轮」按钮。
  // 之前用「手牌为空 + 有牌桌」判断，会在「我刚出完牌、等别人」时误判成结算，
  // 于是去点根本不存在的「下一轮」，日志刷「找不到下一轮按钮」。
  var hasNextRoundBtn = !!btnExact('下一轮');

  if (!inRoom) {
    out.phase = 'Home';
  } else if (hasNextRoundBtn) {
    out.phase = 'RoundEnd';
  } else if (hasBoard) {
    // 有牌桌且没有「下一轮」按钮 → 对局进行中。
    // 手牌可能暂时为空（刚出完、还没发新牌），这仍然属于 Playing。
    out.phase = 'Playing';
  } else if (mySeatOccupied) {
    // 已经坐下了但还没发牌 → 在房间里等开局。
    // 之前这里只判「有可加入座位 / 有昵称框」，
    // 坐下后两者都消失，阶段变成 Unknown，Bot 就永远不动了。
    out.phase = 'Waiting';
  } else if (out.joinableSeats.length > 0 || out.nicknameInput) {
    out.phase = 'Waiting';
  } else {
    out.phase = 'Unknown';
  }

  // 结束游戏按钮在顶部（危险），只记录不点
  if (btnExact('结束游戏')) out.availableActions.push('EndGame');
  if (out.canChoose) out.availableActions.push('ChooseCard');
  if (out.mustTakeRow) out.availableActions.push('TakeRow');

  out.isMyTurn = out.canChoose;

  function bullsOf(card) {
    if (card === 55) return 7;
    if (card % 11 === 0) return 5;
    if (card % 10 === 0) return 3;
    if (card % 10 === 5) return 2;
    return 1;
  }

  return JSON.stringify(out);
})();
