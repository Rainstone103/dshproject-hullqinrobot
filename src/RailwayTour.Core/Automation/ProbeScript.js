// 页面探测脚本：在 WebView2 里执行，把当前页面读成一个 JSON 快照。
// 同时兼容《铁路环游》美国版（tlhy，data-testid）与欧洲版（tlhyoz，tlhyoz-* 类名）。
// 自执行函数，返回 JSON 字符串，不依赖外部变量。
(function () {
  'use strict';

  function norm(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
  function visible(el) {
    if (!el) return false;
    var r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  }
  function cls(el) {
    if (!el) return '';
    var c = el.className;
    return (c && c.baseVal !== undefined ? c.baseVal : c) || '';
  }
  function isDisabled(b) {
    if (!b) return true;
    return cls(b).indexOf('cursor-not-allowed') >= 0 || b.disabled === true ||
           b.getAttribute('aria-disabled') === 'true' || b.disabled === '';
  }
  function allButtons() { return [].slice.call(document.querySelectorAll('button')).filter(visible); }
  function btnByText(t) { return allButtons().filter(function (b) { return norm(b.innerText) === t; })[0] || null; }
  function btnContains(t) { return allButtons().filter(function (b) { return norm(b.innerText).indexOf(t) >= 0; })[0] || null; }
  function btnOneOf(list) {
    for (var i = 0; i < list.length; i++) { var b = btnByText(list[i]); if (b) return b; }
    return null;
  }
  function dis(b) { return isDisabled(b); }

  // 版本判定：不能只看 .tlhyoz-game（等待室还没渲染它），路径最可靠
  var isEu = location.pathname.indexOf('/tlhyoz') >= 0 ||
             !!document.querySelector('.tlhyoz-game, .tlhyoz-seat, .tlhyoz-map-svg') ||
             document.body.innerHTML.indexOf('tlhyoz-') >= 0;

  var out = {
    url: location.href, variant: isEu ? 'EU' : 'US',
    phase: 'Unknown', roomId: '',
    isMyTurn: false, turnText: '', statusText: '',
    deckCount: 0, discardCount: 0, ticketDeckCount: 0,
    seats: [], joinableSeats: [],
    hand: [], market: [], marketDisabled: [], myTickets: [], offeredTickets: [],
    routes: [], occupiedRouteIds: [],
    availableActions: [], selectedRouteId: null, selectedRouteLabel: '',
    claimOptions: [], hasStartButton: false, startEnabled: false,
    canConfirmTickets: false, selectedTicketCount: 0,
    isOwner: false, mySeat: 0, ticketPickerOpen: false,
    nicknameInput: false, nickname: '',
    canPrevClaim: false, canNextClaim: false,
    startOptions: {}, stations: 0
  };

  var bodyText = document.body ? (document.body.innerText || '') : '';

  // ---------- 主页 ----------
  var roomInput = document.querySelector('input[placeholder*="房间号"], input[placeholder*="房间"]');
  var hasBoard = document.querySelectorAll('.tlhy-map, .tlhyoz-map-svg').length > 0;
  var hasSeat = document.querySelectorAll('[id^="userseat"], .tlhyoz-seat').length > 0;
  if (roomInput && !hasBoard && !hasSeat) {
    out.phase = 'Home';
    out.roomId = (roomInput.value || '').trim();
    out.availableActions = ['EnterRoom'];
    return JSON.stringify(out);
  }

  // ---------- 昵称输入框 ----------
  var nickInput = document.querySelector('input[placeholder*="名字"], input[placeholder*="昵称"]');
  if (nickInput) { out.nicknameInput = true; out.nickname = (nickInput.value || '').trim(); }

  // ---------- 座位 ----------
  // 两个版本的等待室都用 #userseatN；欧洲版对局中额外有 .tlhyoz-seat（含分数/车厢/车站）
  var seatCards = [].slice.call(document.querySelectorAll('[id^="userseat"]'));
  if (seatCards.length > 0) {
    seatCards.forEach(function (card) {
      var idx = parseInt((card.id || '').replace('userseat', ''), 10);
      if (isNaN(idx)) return;
      var t = norm(card.innerText);
      var seat = {
        seat: idx + 1, occupied: t.indexOf('加入') < 0, isMe: false, isOwner: false,
        emoji: '', trainCars: 0, handCount: 0, ticketCount: 0, score: 0, offline: false, stations: 0
      };
      var emojiEl = card.querySelector('div.text-2xl, .tlhyoz-avatar');
      if (emojiEl) seat.emoji = norm(emojiEl.textContent);
      if (t.indexOf('房主') >= 0) seat.isOwner = true;
      if (t.indexOf('我') >= 0) seat.isMe = true;
      if (out.nickname && t.indexOf(out.nickname) >= 0) seat.isMe = true;
      if (t.indexOf('离线') >= 0) seat.offline = true;
      var cars = t.match(/(?:🚃|车厢)\s*(\d+)/);
      if (cars) seat.trainCars = parseInt(cars[1], 10);
      var hand = t.match(/车卡\s*(\d+)/);
      if (hand) seat.handCount = parseInt(hand[1], 10);
      var tk = t.match(/车票\s*(\d+)/);
      if (tk) seat.ticketCount = parseInt(tk[1], 10);
      var st = t.match(/车站\s*(\d+)/);
      if (st) seat.stations = parseInt(st[1], 10);
      var sc = t.match(/(\d+)\s*分/);
      if (sc) seat.score = parseInt(sc[1], 10);
      if (seat.isMe) { out.isOwner = seat.isOwner; out.mySeat = seat.seat; }
      out.seats.push(seat);
    });
  } else if (isEu) {
    // 对局中的欧洲版座位
    [].slice.call(document.querySelectorAll('.tlhyoz-seat')).forEach(function (seatEl, i) {
      var t = norm(seatEl.innerText);
      var seat = {
        seat: i + 1, occupied: true, isMe: false, isOwner: false, emoji: '',
        trainCars: 0, handCount: 0, ticketCount: 0, score: 0, offline: false, stations: 0
      };
      if (t.indexOf('房主') >= 0) seat.isOwner = true;
      if (t.indexOf('我') >= 0) seat.isMe = true;
      if (out.nickname && t.indexOf(out.nickname) >= 0) seat.isMe = true;
      if (t.indexOf('离线') >= 0) seat.offline = true;
      var cars = t.match(/车厢\s*(\d+)/);
      if (cars) seat.trainCars = parseInt(cars[1], 10);
      var hand = t.match(/车卡\s*(\d+)/);
      if (hand) seat.handCount = parseInt(hand[1], 10);
      var st = t.match(/车站\s*(\d+)/);
      if (st) seat.stations = parseInt(st[1], 10);
      var sc = t.match(/(\d+)\s*分/);
      if (sc) seat.score = parseInt(sc[1], 10);
      if (seat.isMe) { out.isOwner = seat.isOwner; out.mySeat = seat.seat; }
      out.seats.push(seat);
    });
  }
  out.seats.sort(function (a, b) { return a.seat - b.seat; });

  // 空座位的“加入”按钮
  allButtons().forEach(function (b) {
    if (norm(b.innerText) !== '加入' || isDisabled(b)) return;
    var host = b.parentElement;
    for (var i = 0; i < 3 && host; i++) {
      var m = norm(host.innerText).match(/(\d+)\s*$/);
      if (m) { out.joinableSeats.push(parseInt(m[1], 10)); return; }
      host = host.parentElement;
    }
    out.joinableSeats.push(0);
  });

  // ---------- 地图路线 ----------
  var parallel = {};

  function pushRoute(id, label, el, occupied) {
    var m = norm(label).match(/^(?<a>[^—\-–]+)\s*[—\-–]\s*(?<b>[^，,]+)[，,]\s*(?<n>\d+)\s*节\s*[·\-]?\s*(?<c>.+)$/);
    if (!m) return;
    var key = norm(m.groups.a) + '|' + norm(m.groups.b) + '|' + m.groups.n;
    parallel[key] = (parallel[key] || 0) + 1;

    var colorText = norm(m.groups.c);
    var isTunnel = colorText.indexOf('隧道') >= 0;
    var isFerry = colorText.indexOf('渡轮') >= 0;
    var colorPart = colorText.replace(/隧道|渡轮|火车头|任意同色|任意颜色|[·]/g, '').trim();
    var color = (colorText.indexOf('任意') >= 0 || colorPart === '')
      ? ''
      : colorPart.replace(/[^紫白蓝黄橙黑红绿]/g, '').slice(0, 1);

    var selected = el.getAttribute('aria-pressed') === 'true';

    // 归属：aria-label 里带「玩家N已修建」，直接读出来。
    // 这是唯一可靠的信号（靠颜色猜不准，正常路线也有颜色）。
    var ownerSeat = 0;
    var om = norm(label).match(/玩家\s*(\d+)\s*已修建/);
    if (om) ownerSeat = parseInt(om[1], 10);

    out.routes.push({
      id: id, cityA: norm(m.groups.a), cityB: norm(m.groups.b),
      length: parseInt(m.groups.n, 10), color: color,
      rawLabel: norm(label), parallelIndex: parallel[key] - 1,
      occupied: occupied, selected: selected,
      tunnel: isTunnel, ferry: isFerry,
      ownerSeat: ownerSeat
    });
    if (occupied) out.occupiedRouteIds.push(id);
    if (selected) { out.selectedRouteId = id; out.selectedRouteLabel = norm(label); }
  }

  if (isEu) {
    // 欧洲版：path.tlhyoz-map-route，aria-label 形如 “布鲁塞尔 — 巴黎，2 节 · 红色”
    var nextId = 1;
    [].slice.call(document.querySelectorAll('.tlhyoz-map-route')).forEach(function (el) {
      var label = el.getAttribute('aria-label') || (el.querySelector('title') ? el.querySelector('title').textContent : '');
      var c = cls(el);
      var occupied = c.indexOf('occupied') >= 0 || c.indexOf('taken') >= 0 || c.indexOf('claimed') >= 0 ||
                     (el.getAttribute('data-occupied') === 'true') ||
                     /已修建|已被占|已占用/.test(label);
      pushRoute(nextId++, label, el, occupied);
    });
  } else {
    // 美国版：g[data-testid=tlhy-route-N]
    [].slice.call(document.querySelectorAll('[data-testid^="tlhy-route-"]')).forEach(function (g) {
      var label = g.getAttribute('aria-label') || (g.querySelector('title') ? g.querySelector('title').textContent : '');
      var id = parseInt((g.getAttribute('data-testid') || '').replace('tlhy-route-', ''), 10);
      if (isNaN(id)) return;

      // 已修建的判定：aria-label 里会带「玩家N已修建」，
      // 这是最可靠的信号（靠 fill 颜色猜不准，正常路线也有颜色）。
      var c = cls(g);
      var occupied = /已修建|已被占|已占用/.test(label) ||
                     c.indexOf('occupied') >= 0 || c.indexOf('taken') >= 0 ||
                     g.getAttribute('data-occupied') === 'true';

      pushRoute(id, label, g, occupied);
    });
  }

  // ---------- 双线统计 ----------
  // 同一对城市之间有几条平行路（1 或 2）。
  // 规则：2～3 人局时，一对城市的双线**只能占用 1 条**；
  // 4～5 人局两条都能用。模型不知道这点就会把「另一条平行线」当备选。
  var pairCount = {};
  out.routes.forEach(function (r) {
    var k = r.cityA + '|' + r.cityB;
    var k2 = r.cityB + '|' + r.cityA;
    pairCount[k] = (pairCount[k] || 0) + 1;
    if (k2 !== k) pairCount[k2] = pairCount[k];
  });
  out.routes.forEach(function (r) {
    r.parallelCount = pairCount[r.cityA + '|' + r.cityB] || 1;
  });

  // ---------- 手牌 ----------
  if (isEu) {
    [].slice.call(document.querySelectorAll('.tlhyoz-hand-pile')).forEach(function (e) {
      var t = norm(e.innerText);
      var m = t.match(/^(\S+)\s*×\s*(\d+)$/);
      if (m) out.hand.push({ color: m[1], count: parseInt(m[2], 10) });
    });
  } else {
    [].slice.call(document.querySelectorAll('.tlhy-train-hand')).forEach(function (e) {
      var al = e.getAttribute('aria-label') || norm(e.innerText);
      var m = al.match(/^(.)车卡\s*(\d+)/);
      if (m) out.hand.push({ color: m[1], count: parseInt(m[2], 10) });
    });
  }

  // ---------- 明牌区 ----------
  if (isEu) {
    // 欧洲版：button.tlhyoz-supply-card，文本「拿取第 N 张明牌， 绿」
    [].slice.call(document.querySelectorAll('button.tlhyoz-supply-card')).forEach(function (c) {
      var t = norm(c.innerText);
      var m = t.match(/([紫白蓝黄橙黑红绿])/) || t.match(/火车头/);
      if (!m) return;
      var color = m[0] === '火车头' ? '火车头' : m[1];
      out.market.push(color);
      if (dis(c)) out.marketDisabled.push(color);
    });
  } else {
    var market = document.querySelector('[data-testid="tlhy-market-cards"]');
    if (market) {
      [].slice.call(market.querySelectorAll('.tlhy-train-card')).forEach(function (c) {
        var al = c.getAttribute('aria-label') || norm(c.innerText);
        out.market.push(norm(al.replace('车卡', '')));
      });
    }
  }

  // ---------- 车票 ----------
  // 选票面板的唯一可靠标志：存在「确认保留 / 保留选中的车票」按钮。
  // 有它 = 正在选票，此时页面上所有 .tlhyoz-ticket 都是候选票
  // （选票阶段不会同时展示「我的车票」列表）。
  var keepBtnEl = null;
  allButtons().forEach(function (b) {
    var t = norm(b.innerText);
    if (!keepBtnEl && (t.indexOf('确认保留') >= 0 || t.indexOf('保留选中的车票') >= 0)) keepBtnEl = b;
  });
  var pickerOpen = !!keepBtnEl;
  out.ticketPickerOpen = pickerOpen;

  if (isEu) {
    [].slice.call(document.querySelectorAll('.tlhyoz-ticket')).forEach(function (e, i) {
      var t = norm(e.innerText);
      var m = t.match(/^(?<a>\S+)\s*↔\s*(?<b>\S+?)\s*(?<long>长途)?\s*(?<p>\d+)\s*分$/);
      if (!m) return;
      var item = {
        id: i + 1, cityA: m.groups.a, cityB: m.groups.b,
        points: parseInt(m.groups.p, 10),
        selected: cls(e).indexOf('selected') >= 0 || cls(e).indexOf('-sel') >= 0 || e.getAttribute('aria-pressed') === 'true',
        long: !!m.groups.long
      };
      if (pickerOpen) out.offeredTickets.push(item);
      else out.myTickets.push(item);
    });
  } else {
    [].slice.call(document.querySelectorAll('[data-testid^="tlhy-ticket-"]')).forEach(function (e) {
      var id = parseInt((e.getAttribute('data-testid') || '').replace('tlhy-ticket-', ''), 10);
      var m = norm(e.innerText).match(/^(?<a>\S+)\s*↔\s*(?<b>.+?)\s*(?<p>\d+)\s*分$/);
      if (!m) return;
      var item = {
        id: id, cityA: m.groups.a, cityB: m.groups.b,
        points: parseInt(m.groups.p, 10),
        selected: cls(e).indexOf('selected') >= 0
      };
      if (pickerOpen) out.offeredTickets.push(item);
      else out.myTickets.push(item);
    });
  }

  // ---------- 牌堆 ----------
  var deckM = bodyText.match(/牌堆\s*(\d+)\s*·?\s*弃牌\s*(\d+)\s*·?\s*车票\s*(\d+)/) ||
              bodyText.match(/牌堆\s*(\d+)[\s\S]{0,20}?弃牌\s*(\d+)[\s\S]{0,20}?车票\s*(\d+)/);
  if (deckM) {
    out.deckCount = parseInt(deckM[1], 10);
    out.discardCount = parseInt(deckM[2], 10);
    out.ticketDeckCount = parseInt(deckM[3], 10);
  }

  // ---------- 阶段 ----------
  var startBtn = btnByText('开始游戏');
  out.hasStartButton = !!startBtn;
  out.startEnabled = !!startBtn && !isDisabled(startBtn);

  [].slice.call(document.querySelectorAll('button')).forEach(function (b) {
    var t = norm(b.innerText);
    if (/^\d+人$/.test(t) && (cls(b).indexOf('primary') >= 0 || cls(b).indexOf('active') >= 0 || b.getAttribute('aria-pressed') === 'true'))
      out.startOptions.players = parseInt(t, 10);
    if (['基础', '1910', '超级游戏', '大都市', '欧洲基础版', '欧洲扩展', '大欧洲', '欧洲大都市'].indexOf(t) >= 0 &&
        (cls(b).indexOf('primary') >= 0 || cls(b).indexOf('active') >= 0 || b.getAttribute('aria-pressed') === 'true'))
      out.startOptions.deck = t;
  });

  // 阶段判定顺序很重要：选票阶段地图也已经渲染了，
  // 必须先认「选票」再认「对局」，否则会误判成 Playing 而卡死。
  // 但等待室的配置说明里也有「至少保留 2 张」，所以选票标记必须限定在「已有地图」时才算。
  var ticketMarkers = bodyText.indexOf('选票中') >= 0 ||
                      bodyText.indexOf('等待其他玩家选起始车票') >= 0 ||
                      bodyText.indexOf('选择你的起始车票') >= 0;

  if (!!keepBtnEl || (hasBoard && ticketMarkers)) out.phase = 'TicketChoice';
  else if (hasBoard) out.phase = 'Playing';
  else if (out.seats.length > 0 || out.hasStartButton) out.phase = 'Waiting';
  else out.phase = 'Unknown';

  if (bodyText.indexOf('游戏结束') >= 0 || bodyText.indexOf('最终得分') >= 0 || bodyText.indexOf('本局结束') >= 0) out.phase = 'Finished';

  // ---------- 轮次 ----------
  // 最可靠：明牌按钮 / 盲摸按钮 / 摸票按钮可用 = 轮到我。
  var supplyBtns = [].slice.call(document.querySelectorAll('button.tlhyoz-supply-card'));
  var anySupplyUsable = supplyBtns.some(function (b) { return !dis(b); });
  var takeBlindBtn = btnOneOf(['盲摸一张', '盲摸', '暗抽一张', '暗抽']);
  var drawTicketsBtn = btnOneOf(['摸车票', '抽取车票', '抽车票']);

  var canAct = anySupplyUsable ||
               (takeBlindBtn && !dis(takeBlindBtn)) ||
               (drawTicketsBtn && !dis(drawTicketsBtn));

  var turnM = bodyText.match(/玩家\s*(\d+)\s*的回合/);
  if (turnM) {
    out.turnText = '玩家' + turnM[1] + '的回合';
    out.isMyTurn = parseInt(turnM[1], 10) === out.mySeat;
  }
  var turnEl = document.querySelector('.tlhyoz-turn');
  if (turnEl) {
    var tt = norm(turnEl.innerText);
    if (tt) out.turnText = tt;
    var tm = tt.match(/(\d+)/);
    if (tm && tt.indexOf('回合') >= 0) out.isMyTurn = parseInt(tm[1], 10) === out.mySeat;
  }
  // 按钮可用性优先于文字（必须转成严格布尔，否则 null 会让反序列化失败）
  if (out.phase === 'Playing') out.isMyTurn = !!canAct;

  // 状态提示
  var lines = bodyText.split('\n').map(norm).filter(Boolean);
  for (var li = 0; li < lines.length; li++) {
    var t2 = lines[li];
    if (t2.indexOf('当前阶段') >= 0 || t2.indexOf('请等待') >= 0 || t2.indexOf('不能') === 0 || t2.indexOf('无法') === 0) {
      out.statusText = t2; break;
    }
  }

  // ---------- 修路面板 ----------
  var claimButtons = [];
  allButtons().forEach(function (b) {
    var t = norm(b.innerText);
    if (t.indexOf('修建') < 0 && t.indexOf('铺路') < 0) return;
    var m2 = t.match(/^(.+?)\s*(\d+)\s*(?:修建|铺路)$/);
    claimButtons.push({
      payColor: m2 ? m2[1].trim() : '',
      payCount: m2 ? parseInt(m2[2], 10) : 0,
      disabled: isDisabled(b),
      text: t
    });
  });
  out.claimOptions = claimButtons;
  out.canPrevClaim = !isDisabled(btnByText('上一条可修'));
  out.canNextClaim = !isDisabled(btnByText('下一条可修'));

  // ---------- 付款面板（另一种修路界面）----------
  // 有些路线（如英国版的「任意同色」）不走「XX N 修建」按钮，而是：
  // 选中路线 → 出现颜色格 + 「推荐支付」 + 「确认修建」。
  // 以前只认「XX N 修建」，遇到这种界面 claimOptions 为空，
  // AI 就以为没法修路，一直卡着不打。
  var payConfirm = btnByText('确认修建') || btnByText('确认铺路');
  var payRecommend = btnByText('推荐支付') || btnByText('推荐方案');
  var hasPayPanel = !!(payConfirm || payRecommend)
    || !!document.querySelector('.pay-panel, [class*="payment"], [class*="PayPanel"]');

  out.hasPaymentPanel = hasPayPanel;
  out.canRecommendPay = !!payRecommend && !isDisabled(payRecommend);
  out.canConfirmPay = !!payConfirm && !isDisabled(payConfirm);
  out.paymentHint = hasPayPanel ? '付款面板已打开' : '';

  // 付款面板里每种颜色当前填了几张。
  // 界面是「色块标签 + 下方数字格」，标签和数字是两个相邻元素。
  // 必须读出来才能判断「推荐方案有没有吃掉我留着修长路的颜色」。
  var paySlots = [];
  if (hasPayPanel) {
    var colorNames = ['火车头', '紫', '白', '黄', '橙', '黑', '红', '绿', '蓝', '棕'];
    var inputs = [].slice.call(document.querySelectorAll('input')).filter(function (el) {
      var v = el.value;
      if (v === '' || v === undefined) return false;
      return /^\d{1,3}$/.test(String(v).trim());
    });

    // 优先：每个数字框往上找同容器里的颜色文字
    inputs.forEach(function (el) {
      var box = el.closest('div,li,label');
      var name = '';
      for (var up = 0; up < 3 && box && !name; up++) {
        var tx = norm(box.innerText || '');
        for (var ci = 0; ci < colorNames.length; ci++) {
          if (tx.indexOf(colorNames[ci]) >= 0) { name = colorNames[ci]; break; }
        }
        box = box.parentElement;
      }
      if (!name) return;
      paySlots.push({
        color: name,
        value: parseInt(String(el.value).trim(), 10) || 0,
        disabled: isDisabled(el)
      });
    });
  }
  out.paymentSlots = paySlots;

  // ---------- 可用动作 ----------
  var acts = [];
  if (out.phase === 'TicketChoice') {
    out.selectedTicketCount = out.offeredTickets.filter(function (t) { return t.selected; }).length;
    var keepBtn = btnContains('保留选中的车票') || btnContains('确认保留');
    out.canConfirmTickets = !!keepBtn && !isDisabled(keepBtn);
    if (out.canConfirmTickets) acts.push('KeepTickets');
  }
  var takeFaceUp = btnByText('拿取明牌') || btnByText('拿取公共车卡') || btnContains('拿取');
  var takeBlind = btnByText('暗抽一张') || btnByText('暗抽');
  var drawTickets = btnByText('抽取车票') || btnByText('抽车票') || btnByText('选择车票');
  if (takeFaceUp && !isDisabled(takeFaceUp)) acts.push('TakeFaceUp');
  if (takeBlind && !isDisabled(takeBlind)) acts.push('TakeBlind');
  if (drawTickets && !isDisabled(drawTickets)) acts.push('DrawTickets');
  // 修路：欧洲版没有「修建」按钮，靠点地图线路 → 再点修建。
  // 所以只要轮到自己、且地图上有未占用的路线，就算 ClaimRoute 可用。
  if (out.phase === 'Playing') {
    if (claimButtons.some(function (c) { return !c.disabled; })) acts.push('ClaimRoute');
    else if (hasPayPanel) acts.push('ClaimRoute');   // 付款面板已开，直接确认即可
    else if (out.isMyTurn && out.routes.some(function (r) { return !r.occupied; })) acts.push('ClaimRoute');
  }
  if (out.hasStartButton && out.startEnabled) acts.push('StartGame');
  out.availableActions = acts;

  // 是否房主：座位卡片上有「房主」且该座位是我
  out.isOwner = out.seats.some(function (s) { return s.isMe && s.isOwner; }) || out.isOwner;

  return JSON.stringify(out);
})()
