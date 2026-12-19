/*
 * 截码战（Decrypto）页面探测脚本。
 *
 * 页面结构（实地抓取确认）：
 *   · 阶段指示：<h1>写线索 → 解码 → 结算</h1>，当前步有 aria-current="step"
 *   · 我方关键词：4 个，形如「1 宇航员」的格子
 *   · 我的密码：形如「4 - 3 - 2」的一段文本（仅加密员可见）
 *   · 写线索阶段：input#jmz-clue-0/1/2，placeholder = 「提供线索，暗示"影子"」
 *   · 解码阶段：按钮「选择数字 1/2/3/4」「撤回一位」「确认提交密码」
 *   · 座位：div#userseat0..N，内含「我」「房主」标记
 *
 * 输出：一个 JSON 字符串，字段名与 JmzSnapshot 对应。
 */
(function () {
  'use strict';

  function norm(s) {
    return (s || '').replace(/\s+/g, ' ').trim();
  }

  function text() {
    return document.body ? (document.body.innerText || '') : '';
  }

  // ---------- 基础信息 ----------

  var url = location.href;
  var m = url.match(/\/jmz\/([a-z0-9]+)/i);
  var roomId = m ? m[1] : '';

  var body = text();

  // ---------- 阶段 ----------

  // 页面上有「写线索 → 解码 → 结算」的步骤条，当前步带 aria-current="step"
  var stepEl = document.querySelector('h1 [aria-current="step"], [aria-current="step"]');
  var stepText = stepEl ? norm(stepEl.textContent) : '';

  // 首页 / 座位选择 / 对局中，靠特征文本判断
  var phase = 'Unknown';

  if (/桌游列表/.test(body) && !/房间号/.test(body)) {
    phase = 'Home';
  } else if (/选择座位加入游戏|观战中/.test(body) && !/第\s*\d+\s*轮/.test(body)) {
    phase = 'Waiting';
  } else if (/第\s*\d+\s*轮/.test(body)) {
    if (stepText.indexOf('写线索') >= 0) phase = 'WriteClues';
    else if (stepText.indexOf('解码') >= 0) phase = 'Decode';
    else if (stepText.indexOf('结算') >= 0) phase = 'Settle';
    else phase = 'Playing';
  } else if (/房间号/.test(body)) {
    phase = 'Waiting';
  }

  // ---------- 轮次 ----------

  var round = 0;
  var rm = body.match(/第\s*(\d+)\s*轮/);
  if (rm) round = parseInt(rm[1], 10);

  var maxRound = 0;
  var mm = body.match(/最多\s*(\d+)\s*轮/);
  if (mm) maxRound = parseInt(mm[1], 10);

  // ---------- 队伍与座位 ----------

  // 「你是🔴红队 1 号 · 本轮加密员」或「你是🔵蓝队 2 号 · 本轮答题代表」
  var myTeam = '';
  var mySeat = 0;
  var myRole = '';
  var me = body.match(/你是\s*(🔴红队|🔵蓝队)\s*(\d+)\s*号(?:\s*·\s*(本轮加密员|本轮答题代表))?/);
  if (me) {
    myTeam = me[1].indexOf('红') >= 0 ? 'red' : 'blue';
    mySeat = parseInt(me[2], 10);
    myRole = me[3] ? (me[3].indexOf('加密') >= 0 ? 'encryptor' : 'decoder') : '';
  }

  // 座位：div#userseatN
  var seats = [];
  for (var i = 0; i < 8; i++) {
    var el = document.getElementById('userseat' + i);
    if (!el) continue;
    var st = norm(el.innerText);
    var isMe = st.indexOf('我') >= 0;
    var isOwner = st.indexOf('房主') >= 0;
    // 座位号就是 i+1（页面从 1 开始编号）
    seats.push({
      seat: i + 1,
      occupied: st.length > 0,
      isMe: isMe,
      isOwner: isOwner,
      text: st,
      team: (i + 1) % 2 === 1 ? 'red' : 'blue'
    });
  }

  // ---------- 我方关键词 ----------

  // 关键词区：一段「隐藏信息」标题后面跟着 1..4 四个词
  // 用「数字 + 词」的相邻结构定位
  var keywords = [];
  var kwSection = null;
  var allEls = [].slice.call(document.querySelectorAll('*'));
  for (var k = 0; k < allEls.length; k++) {
    var e = allEls[k];
    if (e.children.length === 0 && norm(e.textContent) === '隐藏信息') {
      // 往上找容器
      var p = e.parentElement;
      for (var up = 0; up < 4 && p && p.parentElement; up++) p = p.parentElement;
      kwSection = p;
      break;
    }
  }

  if (kwSection) {
    // 关键词格子通常是「1」「宇航员」两个相邻文本
    var leaves = [].slice.call(kwSection.querySelectorAll('*')).filter(function (x) {
      return x.children.length === 0 && norm(x.textContent);
    });
    var nums = {};
    for (var j = 0; j < leaves.length; j++) {
      var t = norm(leaves[j].textContent);
      if (/^[1-4]$/.test(t)) {
        // 后面紧邻的文本就是关键词
        var next = leaves[j + 1];
        if (next) {
          var w = norm(next.textContent);
          if (w && !/^[1-4]$/.test(w) && w.length <= 12) nums[parseInt(t, 10)] = w;
        }
      }
    }
    for (var n = 1; n <= 4; n++) {
      if (nums[n]) keywords.push({ index: n, word: nums[n] });
    }
  }

  // ---------- 我的密码 ----------

  // 「4 - 3 - 2」形如三个 1..4 的数字，用 - 或 - 分隔
  var code = [];
  var cm = body.match(/(?:^|\n)\s*([1-4])\s*[-–—]\s*([1-4])\s*[-–—]\s*([1-4])\s*(?:\n|$)/);
  if (cm) code = [parseInt(cm[1], 10), parseInt(cm[2], 10), parseInt(cm[3], 10)];

  // ---------- 写线索输入框 ----------

  var clueInputs = [];
  for (var ci = 0; ci < 3; ci++) {
    var inp = document.getElementById('jmz-clue-' + ci);
    if (!inp) continue;
    clueInputs.push({
      index: ci,
      value: inp.value || '',
      placeholder: inp.placeholder || '',
      // placeholder 里带「暗示"影子"」，直接给出该位对应的关键词
      targetWord: (function (ph) {
        var pm = ph.match(/暗示[""]([^""]+)[""]/);
        return pm ? pm[1] : '';
      })(inp.placeholder || '')
    });
  }

  // ---------- 本轮线索（双方公开的） ----------

  // 结构（真实抓取）：
  //   本轮线索
  //   🔴红队
  //   月食
  //   救火
  //   客厅
  //   🔵蓝队
  //   雨伞
  //   医院
  //   遥控器
  //   双方答题代表分别提交本队的密码
  //
  // 之前用 slice(1,4) 会漏掉第一条（因为 split 后第一项是队名本身，
  // 但队名后面紧跟的就是第一条线索）。改为「过滤队名后取前 3 条」。
  var clues = { red: [], blue: [] };

  function parseClues(block) {
    return block.split('\n')
      .map(norm)
      .filter(function (s) {
        if (!s) return false;
        if (s.indexOf('红队') >= 0 || s.indexOf('蓝队') >= 0) return false;
        if (s.indexOf('待线索') >= 0) return false;
        // 结束标志：后续说明文字
        if (s.indexOf('双方') >= 0 || s.indexOf('参考上方') >= 0) return false;
        return s.length <= 20;
      })
      .slice(0, 3);
  }

  var clueStart = body.indexOf('本轮线索');
  if (clueStart >= 0) {
    // 截到「双方答题代表」或「参考上方」为止
    var tail = body.slice(clueStart);
    var endMark = tail.search(/双方答题代表|参考上方|🔵蓝队线索/);
    var clueBlock = endMark > 0 ? tail.slice(0, endMark) : tail.slice(0, 400);

    var ri = clueBlock.indexOf('🔴红队');
    var bi = clueBlock.indexOf('🔵蓝队');

    if (ri >= 0) {
      clues.red = parseClues(clueBlock.slice(ri, bi > ri ? bi : undefined));
    }
    if (bi >= 0) {
      clues.blue = parseClues(clueBlock.slice(bi));
    }
  }

  // ---------- 可执行动作 ----------

  var buttons = [].slice.call(document.querySelectorAll('button')).map(function (b) {
    return norm(b.innerText);
  });

  var available = [];

  if (phase === 'Waiting') {
    // 「加入」按钮数量 > 0 说明还能坐
    var joinCount = [].slice.call(document.querySelectorAll('button,div,span')).filter(function (x) {
      return norm(x.innerText) === '加入' && x.offsetParent !== null;
    }).length;
    if (joinCount > 0) available.push('Join');
    if (mySeat > 0 && body.indexOf('开始游戏') >= 0) available.push('StartGame');
    if (body.indexOf('离开座位') >= 0) available.push('LeaveSeat');
  }

  if (phase === 'WriteClues') {
    if (body.indexOf('现在可以提交') >= 0 && clueInputs.length === 3) available.push('SubmitClues');
    else if (body.indexOf('等待') >= 0) available.push('WaitPeer');
  }

  if (phase === 'Decode') {
    if (body.indexOf('现在可以提交') >= 0) available.push('SubmitCode');
    else available.push('WaitPeer');
  }

  if (phase === 'Settle') available.push('WaitSettle');

  // 比分：截码 0/2 · 误传 0/2
  var score = { red: { intercepts: 0, mistakes: 0 }, blue: { intercepts: 0, mistakes: 0 } };
  var sm = body.match(/🔴红队\s*·?\s*我方?\s*\n*截码\s*(\d+)\/(\d+)\s*·\s*误传\s*(\d+)\/(\d+)/);
  if (sm) {
    var isRedMe = myTeam === 'red';
    var rec = { intercepts: parseInt(sm[1], 10), mistakes: parseInt(sm[3], 10) };
    if (isRedMe) score.red = rec; else score.blue = rec;
  }

  return JSON.stringify({
    game: 'jmz',
    url: url,
    roomId: roomId,
    phase: phase,
    step: stepText,
    round: round,
    maxRound: maxRound,
    myTeam: myTeam,
    mySeat: mySeat,
    myRole: myRole,
    seats: seats,
    keywords: keywords,
    code: code,
    clueInputs: clueInputs,
    clues: clues,
    score: score,
    availableActions: available,
    buttons: buttons.slice(0, 20),
    statusText: body.slice(0, 600)
  });
})();
