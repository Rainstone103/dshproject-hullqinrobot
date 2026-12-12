(function () {
  // 卡坦岛页面探测脚本。
  // 返回 JSON 字符串，结构与铁路的 ProbeScript 类似，但字段按 ktd 的语义来。
  //
  // 已验证的页面事实（来自 ktd.4208b16b.chunk.js 与实测）：
  //   资源顺序：0=木 1=砖 2=羊 3=麦 4=矿，7=无
  //   发展卡：0=骑士 1=修路 2=丰收 3=垄断 4=分数
  //   操作：1=放村庄 2=放路 3=掷骰 4-7=用卡 8=移强盗 9=弃牌
  //         10=修村庄 11=修道路 12=买发展卡 13=修城市 14=银行交易 15=玩家交易
  //   座位：#userseat0..N，按钮文字「加入」
  //   昵称输入框：input[placeholder="新的名字"]
  //   人数/地图：label 里的「2人」「小地图（建议2-4人）」
  //   动作按钮：🎲掷骰子 / 🙏买发展卡 / 🛣修道路 / 🏠修村庄 / 🏘️修城市 / 💰交易 / ⏩结束
  //   已建实体：g#roadN / g#villN / g#cityN
  //   可点顶点：circle.cursor-pointer（放村庄/城市）
  //   港口：use.cursor-pointer（xlink:href=#tpN）

  function norm(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
  function txt(el) { return el ? norm(el.innerText || el.textContent || '') : ''; }

  function btns() {
    return [].slice.call(document.querySelectorAll('button'));
  }
  function btnByText(needle) {
    for (var i = 0; i < btns().length; i++) {
      var t = txt(btns()[i]);
      if (t.indexOf(needle) >= 0) return btns()[i];
    }
    return null;
  }
  function isDisabled(b) {
    if (!b) return true;
    if (b.disabled) return true;
    var c = String(b.className || '');
    return c.indexOf('cursor-not-allowed') >= 0 || c.indexOf('opacity-50') >= 0;
  }

  var out = {
    game: 'ktd',
    url: location.href,
    roomId: '',
    phase: 'Unknown',
    isMyTurn: false,
    mySeat: 0,
    isOwner: false,
    statusText: '',
    seats: [],
    joinableSeats: [],
    nickname: '',
    nicknameInput: false,

    // 资源手牌：{lumber,brick,wool,grain,ore} 与总数
    resources: { lumber: 0, brick: 0, wool: 0, grain: 0, ore: 0 },
    resourceTotal: 0,
    // 发展卡：{knight,roadBuilding,yearOfPlenty,monopoly,vp}
    devCards: { knight: 0, roadBuilding: 0, yearOfPlenty: 0, monopoly: 0, vp: 0 },
    devTotal: 0,

    // 银行剩余
    bank: { lumber: 0, brick: 0, wool: 0, grain: 0, ore: 0, dev: 0 },

    // 地图
    mapId: 0,
    buildings: { villages: [], cities: [], roads: [] },
    // 当前可放置的顶点坐标（屏幕坐标，供真实点击）
    placeTargets: [],
    // 当前可点的港口
    ports: [],

    // 动作可用性
    availableActions: [],
    buttons: {},
    canRoll: false,
    canEnd: false,
    canBuyDev: false,
    canBuildRoad: false,
    canBuildHouse: false,
    canBuildCity: false,
    canTrade: false,

    // 骰子
    lastDice: 0,
    robber: -1,

    // 其他玩家
    players: []
  };

  // ---------- 房间号 ----------
  var m = location.pathname.match(/\/ktd\/([^\/?#]+)/);
  if (m) out.roomId = decodeURIComponent(m[1]);

  // ---------- 昵称输入 ----------
  var nickInput = document.querySelector('input[placeholder="新的名字"]');
  out.nicknameInput = !!nickInput;
  if (nickInput) out.nickname = nickInput.value || '';

  // ---------- 座位 ----------
  // 空位的按钮是「加入」（还没人坐）或「换位」（我自己已坐，可换到那个位）。
  // 已被人占的位没有按钮。曾经只判「加入」，把「换位」的空位误当成已坐，
  // 导致「已坐人数」永远偏大、房主以为人够了就反复点开始游戏。
  var seatEls = [].slice.call(document.querySelectorAll('[id^="userseat"]'));
  seatEls.forEach(function (el, i) {
    var idx = parseInt((el.id || '').replace('userseat', ''), 10);
    if (isNaN(idx)) return;
    var t = txt(el);

    var joinBtn = el.querySelector('button');
    var btnText = joinBtn ? txt(joinBtn) : '';
    var isVacant = btnText.indexOf('加入') >= 0 || btnText.indexOf('换位') >= 0;

    var seat = {
      seat: idx + 1,
      occupied: !isVacant,
      isMe: t.indexOf('我') >= 0,
      isOwner: t.indexOf('房主') >= 0,
      emoji: '',
      text: t.slice(0, 40)
    };
    out.seats.push(seat);
    if (isVacant) out.joinableSeats.push(idx + 1);
    if (seat.isMe) { out.mySeat = seat.seat; out.isOwner = seat.isOwner; }
  });

  // ---------- 动作按钮 ----------
  function hasBtn(k) { return !!btnByText(k); }
  function usable(k) {
    var b = btnByText(k);
    return !!b && !isDisabled(b);
  }

  out.buttons.roll = usable('掷骰子');
  out.buttons.buyDev = usable('买发展卡');
  out.buttons.road = usable('修道路');
  out.buttons.house = usable('修村庄');
  out.buttons.city = usable('修城市');
  out.buttons.trade = usable('交易');
  out.buttons.end = usable('结束');

  out.canRoll = out.buttons.roll;
  out.canBuyDev = out.buttons.buyDev;
  out.canBuildRoad = out.buttons.road;
  out.canBuildHouse = out.buttons.house;
  out.canBuildCity = out.buttons.city;
  out.canTrade = out.buttons.trade;
  out.canEnd = out.buttons.end;

  // ---------- 状态文字 ----------
  var bodyText = norm(document.body.innerText);
  var statusMatch = bodyText.match(/等待你[^\s]{1,12}|请[^\s]{1,16}|轮到你|你的回合/);
  out.statusText = statusMatch ? statusMatch[0] : '';

  // ---------- 资源 ----------
  // 页面用**重复 emoji** 展示手牌，例如「🌲 🌲 🌾」= 木2 麦1。
  // 不是「🌲 ×2」那种带数字的写法（曾经按数字解析，一张都读不到）。
  var emojiMap = { '🌲': 'lumber', '🧱': 'brick', '🐑': 'wool', '🌾': 'grain', '🪨': 'ore' };

  // 「你暂无资源卡」= 真的没牌
  if (bodyText.indexOf('你暂无资源卡') < 0) {
    // 只统计「手牌区」：从资源图标行到「你暂无发展卡」之间
    var handStart = bodyText.indexOf('💰交易');
    var handEnd = bodyText.indexOf('你暂无发展卡');
    if (handStart < 0) handStart = 0;
    if (handEnd < 0) handEnd = bodyText.length;
    var handText = bodyText.slice(handStart, handEnd);

    Object.keys(emojiMap).forEach(function (e) {
      var re = new RegExp(e, 'g');
      var mm = handText.match(re);
      if (mm) out.resources[emojiMap[e]] = mm.length;
    });
  }
  out.resourceTotal = Object.keys(out.resources).reduce(function (s, k) { return s + out.resources[k]; }, 0);

  // ---------- 已建实体 ----------
  // <g id="vill0"> 内部是 <use>，其 getBoundingClientRect 可能为 0，
  // 所以优先用 use 的 x/y 属性换算到屏幕坐标。
  var svgEl = document.querySelector('svg#svg') || document.querySelector('svg');
  function svgPointToScreen(x, y) {
    if (!svgEl) return null;
    try {
      var pt = svgEl.createSVGPoint();
      pt.x = x; pt.y = y;
      var sp = pt.matrixTransform(svgEl.getScreenCTM());
      return { x: Math.round(sp.x), y: Math.round(sp.y) };
    } catch (e) {
      return null;
    }
  }

  function collect(prefix) {
    return [].slice.call(document.querySelectorAll('g[id^="' + prefix + '"]')).map(function (g) {
      var b = g.getBoundingClientRect();
      if (b.width > 0 && b.height > 0) {
        return { id: g.id, x: Math.round(b.x + b.width / 2), y: Math.round(b.y + b.height / 2) };
      }
      // 退化路径：用内部 use 的 x/y
      var u = g.querySelector('use');
      if (u) {
        var ux = parseFloat(u.getAttribute('x') || '0');
        var uy = parseFloat(u.getAttribute('y') || '0');
        var sp = svgPointToScreen(ux, uy);
        if (sp) return { id: g.id, x: sp.x, y: sp.y };
      }
      return { id: g.id, x: 0, y: 0 };
    });
  }
  out.buildings.villages = collect('vill');
  out.buildings.cities = collect('city');
  out.buildings.roads = collect('road');

  // ---------- 可放置目标（真实点击用） ----------
  // 放村庄/城市：circle.cursor-pointer
  // 注意：坐标必须是**视口坐标**（elementFromPoint 用的就是它）。
  // 目标若滚出视口，坐标会是负数，点击必然失败。
  // 所以先把棋盘滚到视口里，再取坐标。
  var boardEl = document.querySelector('svg#svg') || document.querySelector('svg');
  if (boardEl) {
    try {
      var bb = boardEl.getBoundingClientRect();
      // 棋盘顶部在视口上方、或底部超出 → 滚到能看到顶部
      if (bb.top < 0 || bb.bottom > window.innerHeight) {
        boardEl.scrollIntoView({ block: 'start', inline: 'nearest' });
      }
    } catch (e) { }
  }

  var vw = window.innerWidth, vh = window.innerHeight;

  // 先把每个地块的资源类型/点数摸清楚，供顶点评估「这块地能产什么」。
  // g#trN 里的 <use href="#tile-bg0..4"> 就是资源类型（0木 1砖 2羊 3麦 4矿），
  // 地块上的数字文本就是点数（7 是强盗）。
  var tileInfo = [];
  [].slice.call(document.querySelectorAll('svg g[id^="tr"]')).forEach(function (g) {
    var r = g.getBoundingClientRect();
    if (r.width < 4 || r.height < 4) return;
    var res = -1;
    var u = g.querySelector('use');
    if (u) {
      var href = u.getAttribute('href') || u.getAttribute('xlink:href') || '';
      var m = href.match(/tile-bg(\d)/);
      if (m) res = parseInt(m[1], 10);
    }
    // 点数：地块里的纯数字文本
    var pip = 0;
    var kids = g.querySelectorAll('text');
    for (var k = 0; k < kids.length; k++) {
      var tv = norm(kids[k].textContent);
      if (/^\d{1,2}$/.test(tv)) { pip = parseInt(tv, 10); break; }
    }
    tileInfo.push({
      res: res,
      pip: pip,
      cx: r.left + r.width / 2,
      cy: r.top + r.height / 2
    });
  });

  // 顶点周围（半径内）有哪些地块
  function tilesNear(x, y) {
    var list = [];
    for (var i = 0; i < tileInfo.length; i++) {
      var t = tileInfo[i];
      var d = Math.sqrt((t.cx - x) * (t.cx - x) + (t.cy - y) * (t.cy - y));
      if (d < 70) list.push(t);
    }
    return list;
  }

  [].slice.call(document.querySelectorAll('svg circle.cursor-pointer')).forEach(function (c) {
    var b = c.getBoundingClientRect();
    if (b.width <= 0) return;
    var x = b.x + b.width / 2, y = b.y + b.height / 2;

    // 该顶点能拿到的资源种类和期望产出（点数越高越值钱，7 不算）
    var near = tilesNear(x, y);
    var resSet = {}, exp = 0;
    near.forEach(function (t) {
      if (t.res >= 0) resSet[t.res] = 1;
      if (t.pip >= 2 && t.pip <= 12 && t.pip !== 7) {
        exp += t.pip >= 6 ? (13 - t.pip) : t.pip;   // 2/12 最少，6/8 最多
      }
    });

    out.placeTargets.push({
      kind: 'vertex',
      cx: c.getAttribute('cx'),
      cy: c.getAttribute('cy'),
      x: Math.round(x),
      y: Math.round(y),
      inView: x >= 0 && y >= 0 && x < vw && y < vh,
      resCount: Object.keys(resSet).length,
      expected: exp
    });
  });

  // 港口：use.cursor-pointer，href=#tpN
  [].slice.call(document.querySelectorAll('svg use.cursor-pointer')).forEach(function (u) {
    var b = u.getBoundingClientRect();
    if (b.width <= 0) return;
    out.ports.push({
      href: u.getAttribute('xlink:href') || u.getAttribute('href') || '',
      x: Math.round(b.x + b.width / 2),
      y: Math.round(b.y + b.height / 2)
    });
  });

  // ---------- 阶段判定 ----------
  var hasBoard = !!document.querySelector('svg#svg');
  var inRoom = /\/ktd\/[^\/?#]+/.test(location.pathname);
  var mySeatOccupied = out.seats.some(function (s) { return s.isMe; });

  if (!inRoom) {
    out.phase = 'Home';
  } else if (out.statusText.indexOf('等待你修建村庄') >= 0) {
    out.phase = 'SetupHouse';
  } else if (out.statusText.indexOf('等待你修建道路') >= 0) {
    out.phase = 'SetupRoad';
  } else if (hasBoard && (out.canRoll || out.canEnd || out.canBuildHouse || out.canTrade)) {
    out.phase = 'Playing';
  } else if (hasBoard) {
    out.phase = 'Playing';
  } else if (mySeatOccupied) {
    // 已坐下但还没发牌 → 等开局。
    // 之前只判「可加入座位 / 昵称框」，坐下后两者都消失，
    // 阶段变成 Unknown，房主就永远不会点开始。
    out.phase = 'Waiting';
  } else if (out.joinableSeats.length > 0 || out.nicknameInput) {
    out.phase = 'Waiting';
  } else {
    out.phase = 'Unknown';
  }
  // 轮到我：能点任何动作就算我的回合
  out.isMyTurn = !!(out.canRoll || out.canEnd || out.canBuildHouse || out.canBuildRoad ||
                    out.canBuildCity || out.canBuyDev || out.canTrade ||
                    out.phase === 'SetupHouse' || out.phase === 'SetupRoad');

  // ---------- 可用动作 ----------
  var acts = [];
  if (out.phase === 'SetupHouse') acts.push('PlaceHouse');
  if (out.phase === 'SetupRoad') acts.push('PlaceRoad');
  if (out.phase === 'Playing') {
    if (out.canRoll) acts.push('RollDice');
    if (out.canBuildHouse) acts.push('BuildHouse');
    if (out.canBuildCity) acts.push('BuildCity');
    if (out.canBuildRoad) acts.push('BuildRoad');
    if (out.canBuyDev) acts.push('BuyDevCard');
    if (out.canTrade) acts.push('Trade');
    if (out.canEnd) acts.push('EndTurn');
  }
  if (out.joinableSeats.length > 0 && out.mySeat === 0) acts.push('SitDown');
  out.availableActions = acts;

  return JSON.stringify(out);
})()
