using System.Text.Json;

namespace RailwayTour.Core.Automation;

/// <summary>
/// 拉密的页面操作脚本。
///
/// ⚠ 核心事实（实地验证，踩了很多坑才确认）：
///
/// 1. **拉密是拖拽操作，不是点击。**
///    点击手牌毫无反应（事件确实触发了，但 React 不处理）；
///    必须 mousePressed → 多次 mouseMoved → mouseReleased 拖到棋盘上。
///
/// 2. **坐标必须自己换算，不能用 getScreenCTM。**
///    SVG 的 viewBox 是 "-2,-2,134,184"，带偏移，
///    getScreenCTM 算出来的位置偏了 300px（会点到别的牌上）。
///    正确公式（实测误差 < 0.01px）：
///      screenX = svgRect.left + (viewX + 2) / 134 * svgRect.width
///      screenY = svgRect.top  + (viewY + 2) / 184 * svgRect.height
///    其中 svgRect 是 svg.getBoundingClientRect()。
///
/// 3. **牌的 SVG 结构**：
///      &lt;g class="cursor-pointer" transform="translate(tx,ty)"&gt;
///        &lt;rect fill="#f8f8f8" stroke="black" .../&gt;
///        &lt;text fill="#dc2626" ...&gt;3&lt;/text&gt;
///      &lt;/g&gt;
///    牌尺寸 10×20（rect 是 9×9，文字在中心）。
///    颜色看 text 的 fill：红 #dc2626 / 黑 #012 / 蓝 #3b82f6 / 橙 #fb923c。
///
/// 4. **手牌区 y=140，百搭固定在 y=150 且 x=0 那一行**（不是选中状态！）。
///    桌面区 y ∈ [0,130]。
///
/// 5. **拖到棋盘的位置决定牌的最终坐标**，会吸附到 10 的整数倍网格。
/// </summary>
public static class LmScripts
{
    private static string Js(string s) => JsonSerializer.Serialize(s);

    private static string Wrap(string body) => $$"""
        (function(){
          function norm(s){ return (s||'').replace(/\s+/g,' ').trim(); }
          function txt(el){ return el ? norm(el.innerText||el.textContent||'') : ''; }
          function btns(){ return [].slice.call(document.querySelectorAll('button')); }
          function btnExact(name){
            for(var i=0;i<btns().length;i++){ if(txt(btns()[i]) === name) return btns()[i]; }
            return null;
          }
          function done(ok, msg){ return JSON.stringify({ok:!!ok, msg:msg||''}); }
          function realClick(el){
            if(!el) return false;
            try{
              var r = el.getBoundingClientRect();
              var x = r.left + r.width/2, y = r.top + r.height/2;
              var opts = {bubbles:true, cancelable:true, clientX:x, clientY:y, view:window};
              ['pointerover','pointerenter','pointerdown','mousedown','pointerup','mouseup','click'].forEach(function(t){
                var E = t.indexOf('pointer')===0 ? (window.PointerEvent||MouseEvent) : MouseEvent;
                el.dispatchEvent(new E(t, opts));
              });
              return true;
            }catch(e){ return false; }
          }
          // viewBox 坐标 → 屏幕坐标（见文件头注释，必须用这个公式）
          function toScreen(svg, vx, vy){
            var r = svg.getBoundingClientRect();
            return {
              x: r.left + (vx + 2) / 134 * r.width,
              y: r.top  + (vy + 2) / 184 * r.height
            };
          }
          {{body}}
        })();
        """;

    /// <summary>进入指定房间。</summary>
    public static string EnterRoom(string roomId) => Wrap($$"""
        var want = {{Js(roomId)}};
        if(location.pathname.indexOf('/lm/' + want) >= 0) return done(true, '已在房间');
        location.href = 'https://game.hullqin.cn/lm/' + encodeURIComponent(want);
        return done(true, '跳转到 ' + want);
        """);

    /// <summary>设置昵称。</summary>
    public static string SetNickname(string nickname) => Wrap($$"""
        var want = {{Js(nickname)}};
        var inputs = [].slice.call(document.querySelectorAll('input[type=text],input:not([type])'));
        for(var i=0;i<inputs.length;i++){
          var el = inputs[i];
          var ph = el.placeholder || '';
          if(ph.indexOf('名字') >= 0 || ph.indexOf('昵称') >= 0){
            var setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value').set;
            setter.call(el, want);
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
            return done(true, '昵称设为 ' + want);
          }
        }
        return done(false, '没找到昵称输入框');
        """);

    /// <summary>点「加入」坐到空位。</summary>
    public static string JoinSeat() => Wrap("""
        // 「加入」按钮在座位元素里，而且它的 innerText 是「加入\n1」
        // （按钮文字 + 座位号），不是纯「加入」。
        // 原来按 txt(e)==='加入' 精确匹配，永远匹配不到 → 一直不坐下。
        // 现场表现：两个 Bot 都停在「加入 1 / 加入 2」，只有心跳，一动不动。
        var picked = null;

        // 优先：直接在座位元素里找按钮
        for(var i = 0; i < 8 && !picked; i++){
          var el = document.getElementById('userseat' + i);
          if(!el || el.offsetParent === null) continue;
          var b = el.querySelector('button');
          if(!b) continue;
          if(/加入/.test(b.innerText || '')) picked = b;
        }

        // 退路：全局找文字里带「加入」的按钮
        if(!picked){
          picked = [].slice.call(document.querySelectorAll('button')).filter(function(e){
            return /^\s*加入/.test(e.innerText || '') && e.offsetParent !== null;
          })[0] || null;
        }

        if(!picked) return done(false, '没有「加入」按钮');
        realClick(picked);
        return done(true, '已坐下');
        """);

    /// <summary>设置人数（房主）。</summary>
    public static string ConfigurePlayers(int players) => Wrap($$"""
        var want = {{players}} + '人';
        var labels = [].slice.call(document.querySelectorAll('label.choice'));
        for(var i=0;i<labels.length;i++){
          var lab = labels[i];
          if(txt(lab) !== want) continue;
          var inp = lab.querySelector('input.choice-input') || lab.querySelector('input[type=radio]');
          if(!inp) return done(false, want + ' 没有 input');

          // ⚠ 必须调 **input 自己的 click()**，不是 label。
          //
          // 实测这个页面（React 受控组件），只有 inp.click() 有效：
          //   lab.click()            → 无效
          //   realClick(lab)         → 无效
          //   CDP 真实鼠标点 label    → 无效（命中内层 span）
          //   inp.click()            → 有效
          //
          // 另外 label 的 for 指向 input，DOM 上 input 带着 checked="" 属性，
          // 但 input.checked 是 false —— 属性是旧的，只能信 checked 属性值。
          //
          // 之前用「原生 setter 改 checked + 派发事件」后果很隐蔽：
          // 页面文字显示「人数 2人」，真实 state 还是 4人，
          // 4 人局只坐 2 个人 →「开始游戏」永远不可点 → 房主卡在大厅刷屏。
          try { inp.click(); } catch(e) {}
          var okNow = inp.checked;

          if(!okNow){
            realClick(inp);
            okNow = inp.checked;
          }

          return done(!!okNow, okNow ? ('人数设为 ' + want) : ('点了 ' + want + ' 但状态没变'));
        }
        return done(false, '没找到人数选项 ' + want);
        """);

    /// <summary>设置版本（经典版 / 豪华版）。</summary>
    public static string ConfigureDeck(string deckName) => Wrap($$"""
        var want = {{Js(deckName)}};
        var labels = [].slice.call(document.querySelectorAll('label.choice'));
        for(var i=0;i<labels.length;i++){
          var lab = labels[i];
          if(txt(lab) !== want) continue;
          var inp = lab.querySelector('input.choice-input') || lab.querySelector('input[type=radio]');
          if(!inp) return done(false, want + ' 没有 input');

          // 同 ConfigurePlayers：只有 inp.click() 能让 React 真正改状态
          try { inp.click(); } catch(e) {}
          var okNow = inp.checked;
          if(!okNow){
            realClick(inp);
            okNow = inp.checked;
          }

          return done(!!okNow, okNow ? ('版本设为 ' + want) : ('点了 ' + want + ' 但状态没变'));
        }
        return done(false, '没找到版本选项 ' + want);
        """);

    /// <summary>房主开始游戏。</summary>
    public static string StartGame() => Wrap("""
        var b = btnExact('开始游戏');
        if(!b) return done(false, '没有「开始游戏」按钮');

        // ⚠ 这个按钮「不可点」时 disabled 属性仍然是 false！
        //
        // 实测：人数够了但座位没排好时，按钮带
        //   cursor-not-allowed  text-black/40  bg-gray-200
        // 三个样式，但 disabled === false。
        // 只看 disabled 会以为能点，于是无限重试「已点开始游戏」，
        // 游戏却永远开不起来 —— 表现就是 Bot 卡在大厅里刷屏。
        var cls = (b.className || '') + ' ' + (b.parentElement ? b.parentElement.className : '');
        if(b.disabled || /cursor-not-allowed|pointer-events-none/.test(cls))
            return done(false, '「开始游戏」当前不可点（座位或配置还没满足）');

        realClick(b);
        return done(true, '已点开始游戏');
        """);

    /// <summary>
    /// 找一张手牌，返回它**拖拽起点**的屏幕坐标，以及它当前的 viewBox 坐标。
    ///
    /// 用 getBoundingClientRect 拿牌的实际位置（不能用 getScreenCTM）。
    ///
    /// 按「数字 + 颜色」匹配，但**同一种牌有多张时要靠序号区分**：
    /// 手牌里可能有两张 11黑、三张百搭，每次都找「第一张」会一直拖同一张，
    /// 第 2、3 张必然失败（实测就是这样：日志说拖 6 张，实际一张没动）。
    /// 所以这里传 skip 参数，跳过前 skip 张匹配的牌。
    ///
    /// ⚠ 手牌经常在**视口之外**（窗口 927×668 时手牌 y≈860）。
    /// 坐标越界的鼠标事件会被直接丢弃，表现就是「点了没反应」。
    /// 所以这里先把牌滚进视口再算坐标。
    /// </summary>
    public static string LocateHandTile(int num, string color, bool wild, int skip = 0) => Wrap($$"""
        var wantNum = {{num}};
        var wantColor = {{Js(color)}};
        var wantWild = {{(wild ? "true" : "false")}};
        var wantSkip = {{skip}};

        var CM = {'#dc2626':'red','#012':'black','#3b82f6':'blue','#fb923c':'orange'};

        var svg = document.querySelector('svg[viewBox]');
        if(!svg) return done(false, '找不到棋盘 SVG');

        function collect(){
          var gs = [].slice.call(svg.querySelectorAll('g'));
          var hits = [];
          for(var i=0;i<gs.length;i++){
            var g = gs[i];
            var tr = g.getAttribute('transform')||'';
            var m = tr.match(/translate\(\s*([-\d.]+)[,\s]+([-\d.]+)\s*\)/);
            if(!m) continue;
            var tx = parseFloat(m[1]), ty = parseFloat(m[2]);
            if(ty < 135) continue;                       // 只要手牌区

            var t = g.querySelector('text');
            if(!t) continue;
            var raw = norm(t.textContent);
            var isNum = /^\d+$/.test(raw);
            var num = isNum ? parseInt(raw, 10) : 0;
            var color = CM[(t.getAttribute('fill')||'').toLowerCase()] || '';

            if(wantWild){
              if(isNum) continue;                        // 要百搭：文字不是数字
            } else {
              if(!isNum || num !== wantNum || color !== wantColor) continue;
            }

            var bb = g.getBoundingClientRect();
            if(bb.width <= 0 || bb.height <= 0) continue;

            hits.push({
              el: g, raw: raw, tx: tx, ty: ty,
              sx: bb.left + bb.width / 2,
              sy: bb.top + bb.height / 2
            });
          }
          hits.sort(function(a,b){ return (a.ty - b.ty) || (a.tx - b.tx); });
          return hits;
        }

        var hits = collect();
        if(hits.length <= wantSkip)
          return done(false, '手牌里只找到 ' + hits.length + ' 张 ' + wantNum + ' ' + wantColor
                             + (wantWild ? '（百搭）' : '') + '，不够第 ' + (wantSkip + 1) + ' 张');

        var h = hits[wantSkip];

        return JSON.stringify({
          ok: true,
          msg: '找到 ' + h.raw + '（第 ' + (wantSkip + 1) + '/' + hits.length + ' 张）',
          sx: h.sx,
          sy: h.sy,
          tx: h.tx,
          ty: h.ty
        });
        """);

    /// <summary>
    /// 把一张手牌拖到棋盘的指定 viewBox 位置。
    ///
    /// 返回目标屏幕坐标，让 C# 侧用 CDP 真实拖拽（React 认真实鼠标事件）。
    ///
    /// ⚠ **绝对不能在这里调 scrollIntoView**：
    /// 拖拽是「按住手牌 → 移到棋盘 → 松开」，
    /// 起点和终点必须在同一屏内。一旦滚动，手牌的位置就变了，
    /// 而起点坐标是上一刻量的 —— 拖拽必然落空。
    /// （踩过这个坑：加滚动后日志一直报「没拖上去」。）
    /// 所以只算坐标，越界就交给上层处理（窗口够大时不会越界）。
    /// </summary>
    public static string LocateBoardSlot(int vx, int vy) => Wrap($$"""
        var svg = document.querySelector('svg[viewBox]');
        if(!svg) return done(false, '找不到棋盘 SVG');

        // +5/+5：落到牌的**中心**。牌是 9×9 正方形，两个方向偏移相同。
        var p = toScreen(svg, {{vx}} + 5, {{vy}} + 5);
        return JSON.stringify({ ok: true, msg: '棋盘位 {{vx}},{{vy}}', sx: p.x, sy: p.y });
        """);

    /// <summary>
    /// 出牌前的准备：把页面滚到顶部并确认手牌在视口内。
    ///
    /// **只在出牌前调一次**，拖拽过程中绝不能滚动 ——
    /// 拖拽要求起点和终点同屏，一滚动坐标基准就变了，必然落空。
    ///
    /// 滚到顶部的理由：拉密整页比视口高，棋盘在上、手牌在下。
    /// 滚到顶能看到棋盘上半部 + 手牌（缩放到 0.7 时整页装得下）。
    /// </summary>
    public static string EnsureBoardVisible() => Wrap("""
        var svg = document.querySelector('svg[viewBox]');
        if(!svg) return done(false, '找不到棋盘 SVG');

        // 先回到顶部，让坐标基准稳定
        try { window.scrollTo(0, 0); } catch(e) {}

        function measure(){
          var gs = [].slice.call(svg.querySelectorAll('g'));
          var handTop = 1e9, handBottom = -1e9;
          var hasHand = false;
          for(var i=0;i<gs.length;i++){
            var g = gs[i];
            var m = (g.getAttribute('transform')||'').match(/translate\(\s*([-\d.]+)[,\s]+([-\d.]+)\s*\)/);
            if(!m) continue;
            if(!g.querySelector('text')) continue;
            var bb = g.getBoundingClientRect();
            if(bb.width <= 0) continue;
            if(parseFloat(m[2]) >= 135){
              handTop = Math.min(handTop, bb.top);
              handBottom = Math.max(handBottom, bb.bottom);
              hasHand = true;
            }
          }
          return {hasHand:hasHand, top:handTop, bottom:handBottom, vh:window.innerHeight};
        }

        var c = measure();
        var ok = c.hasHand && c.top >= 0 && c.bottom <= c.vh;

        // 手牌在下方看不到 → 往下滚一点（宁可牺牲棋盘上半部，也要让手牌可见）
        if(c.hasHand && c.bottom > c.vh){
          var need = c.bottom - c.vh + 20;
          try { window.scrollBy(0, Math.min(need, 400)); } catch(e) {}
          c = measure();
          ok = c.hasHand && c.top >= 0 && c.bottom <= c.vh;
        }

        return JSON.stringify({
          ok: ok,
          msg: ok
            ? '手牌在视野内（' + Math.round(c.top) + '~' + Math.round(c.bottom) + ' / ' + c.vh + '）'
            : '手牌超出视野（' + Math.round(c.top) + '~' + Math.round(c.bottom) + ' / ' + c.vh + '）',
          vh: c.vh
        });
        """);

    /// <summary>
    /// 一次性算好「手牌起点」和「棋盘终点」，保证两者坐标基准一致。
    ///
    /// 为什么必须合并成一次调用：
    ///   拖拽要求起点和终点在同一屏。但页面会自己滚动
    ///   （重渲染、聚焦、点按钮都会），如果分两次调用
    ///   LocateHandTile / LocateBoardSlot，中间页面一滚，
    ///   两次算出来的坐标就不在一个坐标系里了。
    ///   实测症状：终点 dy 变成 5 甚至 -38，鼠标事件落在视口外被丢弃。
    ///
    /// 这里先按「棋盘顶 + 手牌底都装得下」算出一个确定的 scrollY，
    /// 滚过去，然后再读坐标 —— 全程一个脚本，不会被插队。
    /// </summary>
    public static string LocatePairForDrag(
        int num, string color, bool wild, int skip, int slotX, int slotY) => Wrap($$"""
        var wantNum = {{num}};
        var wantColor = {{Js(color)}};
        var wantWild = {{(wild ? "true" : "false")}};
        var wantSkip = {{skip}};
        var slotX = {{slotX}};
        var slotY = {{slotY}};

        var CM = {'#dc2626':'red','#012':'black','#3b82f6':'blue','#fb923c':'orange'};

        var svg = document.querySelector('svg[viewBox]');
        if(!svg) return done(false, '找不到棋盘 SVG');

        var vh = window.innerHeight;

        // ---- 1) 先量出「棋盘顶」和「手牌底」在文档里的绝对位置 ----
        function absTops(){
          var sr = svg.getBoundingClientRect();
          var sy = window.scrollY || window.pageYOffset || 0;
          var boardTop = sr.top + sy;

          var gs = [].slice.call(svg.querySelectorAll('g'));
          var handBottom = boardTop;
          for(var i=0;i<gs.length;i++){
            var g = gs[i];
            var m = (g.getAttribute('transform')||'').match(/translate\(\s*([-\d.]+)[,\s]+([-\d.]+)\s*\)/);
            if(!m) continue;
            if(!g.querySelector('text')) continue;
            if(parseFloat(m[2]) < 135) continue;
            var bb = g.getBoundingClientRect();
            if(bb.width <= 0) continue;
            handBottom = Math.max(handBottom, bb.bottom + sy);
          }
          return {boardTop: boardTop, handBottom: handBottom, sy: sy};
        }

        // ---- 2) 选一个 scrollY，让棋盘落点和手牌同时可见 ----
        //
        // 关键：拖拽起点（手牌）和终点（棋盘落点）必须同时在视口内，
        // 而且要离边缘远一点 —— 贴边的点页面稍一重排就掉出视口，
        // 鼠标事件被丢弃且**不报错**，这是最难查的一类失败。
        var a = absTops();
        var span = a.handBottom - a.boardTop;
        var svgH = svg.getBoundingClientRect().height;

        // ⚠ viewBox 是 "-2,-2,134,184"，坐标原点在 -2 而不是 0。
        // 换算成「在 SVG 里占多少比例」时必须把 -2 补回来：
        //   (slotY - viewBoxY) / viewBoxH = (slotY + 2) / 184
        // 牌中心再 +5。原来写成 (slotY + 5) / 184，漏了这 2，
        // 算出的滚动位置偏高，落点跟着偏 —— 实测 y 偏了 22px（约 2 格）。
        var slotAbsY = a.boardTop + (slotY + 5 + 2) / 184 * svgH;

        var target;
        if(span <= vh - 8){
          // 整块（棋盘+手牌）装得下 → 居中
          target = a.boardTop - (vh - span) / 2;
        } else {
          // 装不下：让「棋盘落点」和「手牌底」的中点靠近视口中线，
          // 两头都留出余量。
          target = (slotAbsY + a.handBottom) / 2 - vh / 2;
        }
        target = Math.max(0, Math.round(target));

        try { window.scrollTo(0, target); } catch(e) {}
        // 滚动后强制同步布局，保证下面读到的 rect 是新值
        void document.documentElement.offsetHeight;

        // ---- 3) 在同一坐标系里读手牌位置和棋盘位置 ----
        var sr2 = svg.getBoundingClientRect();

        // 页面可能因为上面的 scrollTo 又触发一次布局/自动滚动，
        // 读到的 rect 未必是最终值。用两帧确认，不一致就以第二帧为准。
        if(window.requestAnimationFrame){
          // 同步路径下拿不到 rAF 结果，这里只做一次强制 reflow
          void svg.getBoundingClientRect().top;
        }
        sr2 = svg.getBoundingClientRect();

        function toScreen(vx, vy){
          return { x: sr2.left + (vx + 2) / 134 * sr2.width,
                   y: sr2.top  + (vy + 2) / 184 * sr2.height };
        }

        var gs2 = [].slice.call(svg.querySelectorAll('g'));
        var hits = [];
        for(var i=0;i<gs2.length;i++){
          var g = gs2[i];
          var m = (g.getAttribute('transform')||'').match(/translate\(\s*([-\d.]+)[,\s]+([-\d.]+)\s*\)/);
          if(!m) continue;
          var ty = parseFloat(m[2]);
          if(ty < 135) continue;                 // 只要手牌区

          var t = g.querySelector('text');
          if(!t) continue;
          var raw = norm(t.textContent);
          var isNum = /^\d+$/.test(raw);
          var n = isNum ? parseInt(raw, 10) : 0;
          var c = CM[(t.getAttribute('fill')||'').toLowerCase()] || '';

          if(wantWild){
            if(isNum) continue;
          } else {
            if(!isNum || n !== wantNum || c !== wantColor) continue;
          }

          var bb = g.getBoundingClientRect();
          if(bb.width <= 0 || bb.height <= 0) continue;
          hits.push({ raw:raw, ty:ty, tx:parseFloat(m[1]),
                      sx:bb.left+bb.width/2, sy:bb.top+bb.height/2 });
        }

        if(hits.length <= wantSkip)
          return done(false, '手牌里只找到 ' + hits.length + ' 张 ' + wantNum + ' ' + wantColor);

        hits.sort(function(x,y){ return (x.ty - y.ty) || (x.tx - y.tx); });
        var h = hits[wantSkip];

        // 落到牌的**中心**。
        //
        // 牌是 **9×9 正方形**（<rect width=9 height=9 x=0.5 y=0.5>），
        // 屏幕上也是正方形（实测 38.7×38.7，scaleX == scaleY == 4.298）。
        // 所以中心偏移在 X/Y 上都是 +0.5+4.5 = +5，**两个方向相同**。
        //
        // ⚠ 之前 Y 写成 +10（误以为牌高 20）是致命错误：
        // 落点下移了半格，正好压在两行交界处，页面把它算到下一行，
        // 表现就是「明明放对了却报错位 / 提示这里已经有牌了」。
        var slot = toScreen(slotX + 5, slotY + 5);

        // 起点和终点都必须在视口内，否则 CDP 鼠标事件会被丢弃。
        // 这是最容易被忽略的失败原因：事件发出去了、页面毫无反应、也不报错。
        var inView = function(p){
          return p.x >= 1 && p.x <= window.innerWidth - 1 && p.y >= 1 && p.y <= vh - 1;
        };

        if(!inView({x:h.sx, y:h.sy}))
          return done(false, '手牌起点在视口外 (' + Math.round(h.sx) + ',' + Math.round(h.sy) + ' / ' + vh + ')');
        if(!inView(slot))
          return done(false, '棋盘终点在视口外 (' + Math.round(slot.x) + ',' + Math.round(slot.y) + ' / ' + vh + ')');

        return JSON.stringify({
          ok: true,
          msg: '手牌 ' + h.raw + ' → 棋盘 ' + slotX + ',' + slotY
               + '（滚动 ' + Math.round(window.scrollY) + '，棋盘顶 ' + Math.round(sr2.top) + '）',
          sx: h.sx, sy: h.sy, dx: slot.x, dy: slot.y
        });
        """);

    /// <summary>
    /// 找**场上**（棋盘区）的一张牌，返回它的屏幕中心坐标。
    ///
    /// 重组桌面时要把场上的牌拖出来（比如四张 13 里取一张 13红），
    /// 所以必须能在棋盘区按「数字 + 颜色」精确定位。
    /// 棋盘区 y ∈ [0,130]，手牌区 y ≥ 135。
    /// </summary>
    public static string LocateBoardTile(int num, string color, bool wild, int skip = 0) => Wrap($$"""
        var wantNum = {{num}};
        var wantColor = {{Js(color)}};
        var wantWild = {{(wild ? "true" : "false")}};
        var wantSkip = {{skip}};

        var CM = {'#dc2626':'red','#012':'black','#3b82f6':'blue','#fb923c':'orange'};

        var svg = document.querySelector('svg[viewBox]');
        if(!svg) return done(false, '找不到棋盘 SVG');

        var gs = [].slice.call(svg.querySelectorAll('g'));
        var hits = [];

        for(var i=0;i<gs.length;i++){
          var g = gs[i];
          var tr = g.getAttribute('transform')||'';
          var m = tr.match(/translate\(\s*([-\d.]+)[,\s]+([-\d.]+)\s*\)/);
          if(!m) continue;
          var tx = parseFloat(m[1]), ty = parseFloat(m[2]);
          if(ty >= 135) continue;                      // 只要棋盘区

          var t = g.querySelector('text');
          if(!t) continue;
          var raw = norm(t.textContent);
          var isNum = /^\d+$/.test(raw);
          var n = isNum ? parseInt(raw, 10) : 0;
          var c = CM[(t.getAttribute('fill')||'').toLowerCase()] || '';

          if(wantWild){
            if(isNum) continue;
          } else {
            if(!isNum || n !== wantNum || c !== wantColor) continue;
          }

          var bb = g.getBoundingClientRect();
          if(bb.width <= 0 || bb.height <= 0) continue;

          hits.push({
            raw: raw, tx: tx, ty: ty,
            sx: bb.left + bb.width / 2,
            sy: bb.top + bb.height / 2
          });
        }

        if(hits.length <= wantSkip)
          return done(false, '棋盘上只找到 ' + hits.length + ' 张 ' + wantNum + ' ' + wantColor);

        hits.sort(function(a,b){ return (a.ty - b.ty) || (a.tx - b.tx); });
        var h = hits[wantSkip];

        return JSON.stringify({
          ok: true,
          msg: '找到场上 ' + h.raw + ' @' + h.tx + ',' + h.ty,
          sx: h.sx, sy: h.sy, tx: h.tx, ty: h.ty
        });
        """);

    /// <summary>点「确认摆放」。</summary>
    public static string ConfirmPlacement() => Wrap("""
        var b = btnExact('确认摆放');
        if(!b) return done(false, '没有「确认摆放」按钮');

        // 不可点时同样只有 cursor-not-allowed 标记，disabled 是 false
        var cls = (b.className || '') + ' ' + (b.parentElement ? b.parentElement.className : '');
        if(b.disabled || /cursor-not-allowed|pointer-events-none/.test(cls))
            return done(false, '「确认摆放」当前不可点（没摆牌或不是我的回合）');

        realClick(b);
        return done(true, '已点确认摆放');
        """);

    /// <summary>点「清空本次操作」。</summary>
    public static string ResetTurn() => Wrap("""
        var b = btnExact('清空本次操作') || btnExact('清空本回合操作');
        if(!b) return done(false, '没有「清空」按钮');
        realClick(b);
        return done(true, '已清空');
        """);

    /// <summary>摸一张牌。</summary>
    public static string DrawTile() => Wrap("""
        var b = btnExact('摸一张牌');
        if(!b) return done(false, '没有「摸一张牌」按钮');

        // ⚠ 和「开始游戏」一样：不可点时 disabled 仍是 false，
        // 真正标记是 cursor-not-allowed 这个类。
        //
        // 不检查的后果是**假成功**：日志一直写「已摸一张牌」，
        // 实际一张没摸到，回合也早就转走了。
        // 现场就是这样空转了几十回合，两边手牌一直是 18/19 张。
        var cls = (b.className || '') + ' ' + (b.parentElement ? b.parentElement.className : '');
        if(b.disabled || /cursor-not-allowed|pointer-events-none/.test(cls))
            return done(false, '还没轮到我（摸牌按钮不可点）');

        realClick(b);
        return done(true, '已摸一张牌');
        """);

    /// <summary>整理手牌。</summary>
    public static string SortHand() => Wrap("""
        var b = btnExact('整理手牌');
        if(!b) return done(false, '没有「整理手牌」按钮');
        realClick(b);
        return done(true, '已整理手牌');
        """);

    /// <summary>
    /// 把「不在整格上」的牌拖回手牌。
    ///
    /// 两种来源，都要救：
    ///   1. 掉在棋盘区与手牌区之间空隙里的牌（y 在 131~139，实测 132.6）
    ///   2. 落在棋盘内、但没对准格子的牌（实测 13@19.12,12.32）
    ///
    /// 这种牌会让整盘变成非法状态，之后每一手「确认摆放」都被页面拒绝，
    /// 而「清空本回合操作」也清不掉它（它不属于本回合的操作）。
    /// 现场就是这样彻底卡死的：棋盘上只有一张牌，两个 Bot 都不动了。
    ///
    /// 修法：直接把它拖到手牌区，页面会收回手牌。
    /// </summary>
    public static string RescueStrayTiles() => Wrap("""
        var svg = document.querySelector('svg[viewBox]');
        if(!svg) return done(false, '找不到棋盘 SVG');

        var sr = svg.getBoundingClientRect();
        function toScreen(vx, vy){
          return { x: sr.left + (vx + 2) / 134 * sr.width,
                   y: sr.top  + (vy + 2) / 184 * sr.height };
        }

        // 在整格上？格子间距 10，容差 1.5px
        function onGrid(v){ return Math.abs(v - Math.round(v / 10) * 10) < 1.5; }

        var strays = [];
        [].slice.call(svg.querySelectorAll('g')).forEach(function(g){
          var m = (g.getAttribute('transform')||'').match(/translate\(\s*([-\d.]+)[,\s]+([-\d.]+)\s*\)/);
          if(!m || !g.querySelector('text')) return;
          var x = parseFloat(m[1]), y = parseFloat(m[2]);

          // 手牌区不管
          if(y >= 135) return;

          var bad = false;
          if(y > 130) bad = true;              // 掉进空隙
          else if(!onGrid(x) || !onGrid(y)) bad = true;   // 落在半格

          if(!bad) return;

          var bb = g.getBoundingClientRect();
          if(bb.width <= 0) return;
          strays.push({ sx: bb.left + bb.width/2, sy: bb.top + bb.height/2,
                        label: (g.textContent||'').trim() });
        });

        if(strays.length === 0) return done(true, '没有散牌');

        // 手牌区底部：y=150 那一行
        var target = toScreen(5, 152);
        return JSON.stringify({
          ok: true,
          msg: '发现 ' + strays.length + ' 张散牌: ' + strays.map(function(s){return s.label;}).join(' '),
          tiles: strays.map(function(s){ return { sx: s.sx, sy: s.sy }; }),
          dx: target.x, dy: target.y
        });
        """);

    /// <summary>
    /// 读取牌局当前的提示文字（比如「操作失败。尚未破冰…」）。
    ///
    /// 出牌后必须看这个：页面不会抛异常，只会在这里说一句，
    /// 不看就永远不知道刚才那手到底成功没有。
    /// </summary>
    public static string ReadToast() => Wrap("""
        var body = (document.body.innerText || '');
        var m = body.match(/操作失败[^\n]{0,120}|操作成功[^\n]{0,120}|无效[^\n]{0,80}|不能[^\n]{0,80}/);
        return JSON.stringify({ ok: !!m, msg: m ? norm(m[0]) : '' });
        """);
}
