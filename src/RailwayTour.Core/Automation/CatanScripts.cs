namespace RailwayTour.Core.Automation;

/// <summary>
/// 卡坦岛的动作脚本。
///
/// 与铁路的关键差异：
///   - 建造靠**点地图上的顶点/边**（SVG 坐标），不是按钮；
///   - 资源是 5 种（木砖羊麦矿），建造要花资源；
///   - 有掷骰子、交易、发展卡等铁路没有的概念。
///
/// 已验证的页面事实：
///   动作按钮文字：🎲掷骰子 / 🙏买发展卡 / 🛣修道路 / 🏠修村庄 / 🏘️修城市 / 💰交易 / ⏩结束
///   放村庄/城市：circle.cursor-pointer（屏幕坐标可直接点）
///   放道路：相邻顶点的 circle.cursor-pointer
///   座位：#userseatN，「加入」按钮在空位上
///   昵称：input[placeholder="新的名字"]
/// </summary>
public static class CatanScripts
{
    private const string Helpers = """
        function norm(s){return (s||'').replace(/\s+/g,' ').trim();}
        function txt(el){return el? norm(el.innerText||el.textContent||'') : '';}
        function btns(){return [].slice.call(document.querySelectorAll('button'));}
        // 精确匹配：先去掉 emoji 和空白再比。
        // 必须用它来区分「⏩结束」（结束回合）和「结束游戏」——两者都含「结束」，
        // 用子串匹配会误点结束游戏，直接把整局掐掉（真实发生过）。
        // 所以这里**故意不提供**子串匹配的辅助函数，从根上堵住这个坑。
        function stripEmoji(s){
          return (s||'').replace(/[\u{1F000}-\u{1FAFF}\u{2190}-\u{27BF}\u{FE0F}\u{2B00}-\u{2BFF}]/gu,'').replace(/\s+/g,'').trim();
        }
        function btnExact(k){
          var want = stripEmoji(k);
          for(var i=0;i<btns().length;i++){
            var t = stripEmoji(txt(btns()[i]));
            if(t === want) return btns()[i];
          }
          return null;
        }
        function dis(b){
          if(!b) return true;
          if(b.disabled) return true;
          var c=String(b.className||'');
          return c.indexOf('cursor-not-allowed')>=0 || c.indexOf('opacity-50')>=0;
        }
        function fire(el,t){
          if(!el) return;
          el.dispatchEvent(new MouseEvent(t,{bubbles:true,cancelable:true,view:window,button:0}));
        }
        function realClick(el){
          if(!el) return false;
          fire(el,'pointerdown'); fire(el,'mousedown'); fire(el,'pointerup'); fire(el,'mouseup');
          if(typeof el.click==='function'){ el.click(); }
          else { fire(el,'click'); }
          return true;
        }
        function done(ok,msg){return JSON.stringify({ok:!!ok,msg:msg||''});}
        function setVal(inp,v){
          if(!inp) return false;
          var proto = inp.tagName==='TEXTAREA'?window.HTMLTextAreaElement.prototype:window.HTMLInputElement.prototype;
          Object.getOwnPropertyDescriptor(proto,'value').set.call(inp,v);
          inp.dispatchEvent(new Event('input',{bubbles:true}));
          inp.dispatchEvent(new Event('change',{bubbles:true}));
          return true;
        }
        function clickOption(text){
          var labels=[].slice.call(document.querySelectorAll('label,span,button,div'));
          for(var i=0;i<labels.length;i++){
            if(norm(labels[i].innerText)!==text) continue;
            var t=labels[i].closest('label,button,[role=radio]')||labels[i];
            realClick(t); return true;
          }
          return false;
        }
        function svgEl(){ return document.querySelector('svg#svg') || document.querySelector('svg'); }
        // 把 SVG 用户坐标换算成屏幕坐标
        function toScreen(x,y){
          var s=svgEl(); if(!s) return null;
          try{
            var p=s.createSVGPoint(); p.x=x; p.y=y;
            var r=p.matrixTransform(s.getScreenCTM());
            return {x:r.x, y:r.y};
          }catch(e){ return null; }
        }
        // 当前所有可点的顶点（屏幕坐标）
        function vertexTargets(){
          var out=[];
          [].slice.call(document.querySelectorAll('svg circle.cursor-pointer')).forEach(function(c){
            var b=c.getBoundingClientRect();
            if(b.width<=0||b.height<=0) return;
            out.push({cx:parseFloat(c.getAttribute('cx')||'0'),
                      cy:parseFloat(c.getAttribute('cy')||'0'),
                      x:b.x+b.width/2, y:b.y+b.height/2});
          });
          return out;
        }
        """;

    private static string Wrap(string body) => $$"""
        (function(){
        {{Helpers}}
        try {
        {{body}}
        } catch(e) { return done(false, '脚本异常: ' + (e && e.message ? e.message : String(e))); }
        })()
        """;

    private static string Js(string s) =>
        System.Text.Json.JsonSerializer.Serialize(s, new System.Text.Json.JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

    // ------------------------------------------------------------ 进入房间 / 入座

    /// <summary>进入指定房间。</summary>
    public static string EnterRoom(string roomId) => Wrap($$"""
        location.href = 'https://game.hullqin.cn/ktd/' + encodeURIComponent({{Js(roomId)}});
        return done(true, '正在进入 ' + {{Js(roomId)}});
        """);

    /// <summary>设置昵称（1 个汉字 / 1 个表情 / 2 个英文）。</summary>
    public static string SetNickname(string nickname) => Wrap($$"""
        var inp = document.querySelector('input[placeholder="新的名字"]');
        if(!inp) return done(false, '找不到昵称输入框');
        setVal(inp, {{Js(nickname)}});
        return done(true, '昵称已设为 ' + {{Js(nickname)}});
        """);

    /// <summary>坐到第 seat 号位（1 起）。</summary>
    public static string SitDown(int seat) => Wrap($$"""
        var want = {{seat}};
        var el = document.getElementById('userseat' + (want - 1));
        if(!el) return done(false, '找不到座位 ' + want);
        var b = el.querySelector('button');
        if(!b) return done(false, '座位 ' + want + ' 已有人');
        if(txt(b).indexOf('加入') < 0) return done(false, '座位 ' + want + ' 没有加入按钮');
        realClick(b);
        return done(true, '已请求坐进座位 ' + want);
        """);

    /// <summary>设置人数（2..8）。</summary>
    public static string SetPlayerCount(int n) => Wrap($$"""
        var want = {{Js(n + "人")}};
        // 人数是 React Aria 的 radio group。
        // 实测：直接 el.click() / label.click() 有效；
        // 但先派发 pointerdown/mousedown 再 click 会被组件吞掉（曾因此「假成功」）。
        // 所以这里用最朴素的 click()，并读回 checked 确认真的改了。
        var radios = [].slice.call(document.querySelectorAll('input[type=radio]'));
        for (var i = 0; i < radios.length; i++) {
          var lab = radios[i].closest('label') || radios[i].parentElement;
          if (!lab) continue;
          if (norm(lab.innerText) !== want) continue;

          if (radios[i].checked) return done(true, '已经是 ' + want);

          try { radios[i].click(); } catch (e) {}
          if (!radios[i].checked) { try { lab.click(); } catch (e) {} }

          // 不要立刻读回 checked 判断成败：React 是受控组件，
          // 点击后要等它重渲染才更新，同步读会读到旧值 → 误报「没选中」。
          // 真正的确认交给 C# 侧下一轮 ReadConfig()。
          return done(true, '已点击 ' + want + '（等生效）');
        }
        return done(false, '找不到 ' + want + ' 选项');
        """);

    /// <summary>选择地图：小/中/大。</summary>
    public static string SetMap(string sizeCn) => Wrap($$"""
        var sizes = { '小': '小地图（建议2-4人）', '中': '中地图（建议5-6人）', '大': '大地图（建议7-8人）' };
        var label = sizes[{{Js(sizeCn)}}] || {{Js(sizeCn)}};

        var radios = [].slice.call(document.querySelectorAll('input[type=radio]'));
        for (var i = 0; i < radios.length; i++) {
          var lab = radios[i].closest('label') || radios[i].parentElement;
          if (!lab) continue;
          if (norm(lab.innerText) !== label) continue;

          if (radios[i].checked) return done(true, '已经是 ' + label);

          try { radios[i].click(); } catch (e) {}
          if (!radios[i].checked) { try { lab.click(); } catch (e) {} }

          return done(true, '已点击 ' + label + '（等生效）');
        }
        return done(false, '找不到地图 ' + label);
        """);

    /// <summary>读取当前选中的「人数」和「地图」，用来确认配置真的生效了。</summary>
    public static string ReadConfig() => Wrap("""
        var out = { players: 0, map: '' };
        var radios = [].slice.call(document.querySelectorAll('input[type=radio]'));
        for (var i = 0; i < radios.length; i++) {
          if (!radios[i].checked) continue;
          var lab = radios[i].closest('label') || radios[i].parentElement;
          var t = norm(lab ? lab.innerText : '');
          var m = t.match(/^(\d+)人$/);
          if (m) { out.players = parseInt(m[1], 10); continue; }
          if (t.indexOf('地图') >= 0) out.map = t;
        }
        return JSON.stringify({ ok:true, players:out.players, map:out.map });
        """);

    /// <summary>房主开始游戏。</summary>
    public static string StartGame() => Wrap("""
        var b = btnExact('开始游戏');
        if(!b) return done(false, '找不到开始游戏按钮');
        if(dis(b)) return done(false, '开始游戏按钮不可用（人数不足？）');
        realClick(b);
        return done(true, '已点击开始游戏');
        """);

    // ------------------------------------------------------------ 回合动作

    /// <summary>掷骰子。</summary>
    public static string RollDice() => Wrap("""
        var b = btnExact('掷骰子');
        if(!b) return done(false, '找不到掷骰子按钮');
        if(dis(b)) return done(false, '掷骰子不可用');
        realClick(b);
        return done(true, '已掷骰子');
        """);

    /// <summary>结束回合（会弹确认框）。</summary>
    public static string EndTurn() => Wrap("""
        // 「⏩结束」去掉 emoji 后正好是「结束」；「结束游戏」不会误匹配
        var b = btnExact('结束');
        if(!b) return done(false, '找不到结束按钮');
        if(dis(b)) return done(false, '结束按钮不可用');
        realClick(b);
        return done(true, '已请求结束回合');
        """);

    /// <summary>确认弹窗里的「确认」。</summary>
    public static string ConfirmDialog() => Wrap("""
        var bs = btns().filter(function(b){ return stripEmoji(txt(b))==='确认' && !dis(b); });
        if(!bs.length) return done(false, '没有确认按钮');
        realClick(bs[0]);
        return done(true, '已确认');
        """);

    /// <summary>
    /// 弃牌：点底部资源卡凑够张数，再点确认。
    ///
    /// 掷出 7 且手牌超过 7 张时必须弃到剩一半（向下取整），
    /// 这一步不做完页面不会让你移强盗。之前完全没实现，
    /// AI 掷出 7 后就卡死在「移动强盗」上——其实在等弃牌。
    ///
    /// <paramref name="counts"/> 是要丢的各资源张数，下标对应 0木 1砖 2羊 3麦 4矿。
    /// </summary>
    public static string DiscardResources(int[] counts) => Wrap($$"""
        var want = {{System.Text.Json.JsonSerializer.Serialize(counts)}};

        // 按 ktd-card-rN 的颜色分类收集底部卡牌
        var byRes = {};
        var cards = [].slice.call(document.querySelectorAll('.ktd-card'));
        for(var i=0;i<cards.length;i++){
          var el = cards[i];
          var r = el.getBoundingClientRect();
          if(r.width < 8 || r.height < 8) continue;
          var cls = (el.className||'').toString();
          var m = cls.match(/ktd-card-r(\d+)/);
          if(!m) continue;
          var res = parseInt(m[1], 10);
          if(!byRes[res]) byRes[res] = [];
          byRes[res].push(el);
        }

        var clicked = 0;
        for(var res2=0; res2<want.length; res2++){
          var need = want[res2] || 0;
          var list = byRes[res2] || [];
          for(var k=0; k<need && k<list.length; k++){
            realClick(list[k]);
            clicked++;
          }
        }

        if(clicked === 0) return done(false, '没有可点的资源卡（可能已弃完）');

        // 确认按钮：文案就是「确认」
        var ok = btns().filter(function(b){ return stripEmoji(txt(b)) === '确认' && !dis(b); });
        if(!ok.length) return done(true, '已选 ' + clicked + ' 张，但没找到确认按钮');

        realClick(ok[0]);
        return done(true, '已弃 ' + clicked + ' 张资源并确认');
        """);

    /// <summary>买发展卡。</summary>
    public static string BuyDevCard() => Wrap("""
        var b = btnExact('买发展卡');
        if(!b) return done(false, '找不到买发展卡按钮');
        if(dis(b)) return done(false, '资源不足，买不了发展卡');
        realClick(b);
        return done(true, '已买发展卡');
        """);

    /// <summary>点建造按钮进入建造模式（修村庄/修城市/修道路）。</summary>
    public static string EnterBuildMode(string what) => Wrap($$"""
        var map = { 'house':'修村庄', 'city':'修城市', 'road':'修道路' };
        var label = map[{{Js(what)}}] || {{Js(what)}};
        var b = btnExact(label);
        if(!b) return done(false, '找不到 ' + label + ' 按钮');
        if(dis(b)) return done(false, label + ' 不可用（资源不足或已建满）');
        realClick(b);
        return done(true, '已进入 ' + label + ' 模式');
        """);

    /// <summary>交易：和银行换资源。</summary>
    public static string OpenTrade() => Wrap("""
        var b = btnExact('交易');
        if(!b) return done(false, '找不到交易按钮');
        if(dis(b)) return done(false, '交易不可用');
        realClick(b);
        return done(true, '已打开交易');
        """);

    /// <summary>
    /// 读游戏内部状态（React fiber 上的 view）。
    /// 比解析 DOM 文本可靠得多，用于判断交易可行性。
    /// </summary>
    public static string GameState() => Wrap("""
        var view = null;
        try {
          var b = btns()[0];
          if(b){
            var fk = Object.keys(b).filter(function(k){return k.indexOf('__reactFiber')===0;})[0];
            var f = fk ? b[fk] : null;
            var d = 0;
            while(f && d < 20){
              var ms = f.memoizedState;
              if(ms && typeof ms==='object' && ms.memoizedState && ms.memoizedState.view){
                view = ms.memoizedState.view; break;
              }
              f = f.return; d++;
            }
          }
        } catch(e){ view = null; }

        if(!view) return JSON.stringify({ ok:false, msg:'读不到游戏状态' });

        var names = ['lumber','brick','wool','grain','ore'];
        var pos = typeof view.position === 'number' ? view.position : 0;
        var me = view.playerData && view.playerData[pos-1];
        var mine = {};
        if(me && me.resources){
          for(var i=0;i<names.length;i++) mine[names[i]] = me.resources[i];
        }
        return JSON.stringify({
          ok:true,
          position:pos,
          mine:mine,
          bank: view.bankData ? view.bankData.resources : null,
          state: view.state,
          robber: view.robber,
          lastDice: view.lastDice
        });
        """);

    /// <summary>
    /// 银行交易：给出 give 资源（够比例的数量），换取 want 资源。
    ///
    /// 页面规则（帮助原文）：「点『交易』，按比例选择同一种给出资源，
    /// 可一次换取多张其他资源，交易对象自动变为银行。」
    /// 所以流程是：点交易 → 在弹层里点「给出」的资源若干次 → 点「换取」的资源 → 确认。
    /// </summary>
    public static string Trade(string give, string want, int ratio) => Wrap($$"""
        var giveEmoji = { lumber:'🌲', brick:'🧱', wool:'🐑', grain:'🌾', ore:'🪨' };
        var wantEmoji = giveEmoji;
        var ge = giveEmoji[{{JsonStr(give)}}];
        var we = wantEmoji[{{JsonStr(want)}}];
        if(!ge || !we) return done(false, '未知资源: ' + {{JsonStr(give)}} + '/' + {{JsonStr(want)}});

        var b = btnExact('交易');
        if(!b) return done(false, '找不到交易按钮');
        if(dis(b)) return done(false, '交易按钮不可用');
        realClick(b);
        return done(true, '已点交易（等弹层）');
        """);

    /// <summary>把字符串安全地嵌进 JS 字面量。</summary>
    private static string JsonStr(string s) =>
        System.Text.Json.JsonSerializer.Serialize(s);

    /// <summary>取消当前操作。</summary>
    public static string Cancel() => Wrap("""
        var b = btnExact('取消');
        if(!b) return done(false, '没有取消按钮');
        realClick(b);
        return done(true, '已取消');
        """);

    // ------------------------------------------------------------ 地图操作

    /// <summary>
    /// 取当前可放置目标的屏幕坐标。kind: vertex（村庄/城市）/ road（道路也用顶点）。
    /// </summary>
    public static string PlaceTargets() => Wrap("""
        var ts = vertexTargets();
        return JSON.stringify({ ok:true, count:ts.length, targets:ts });
        """);

    /// <summary>
    /// 按索引点一个可放置目标（0 起）。
    /// 卡坦岛的地图必须用真实鼠标点击，脚本 click 对 SVG 无效。
    /// </summary>
    public static string PickTargetIndex(int index) => Wrap($$"""
        var ts = vertexTargets();
        var i = {{index}};
        if(i < 0 || i >= ts.length) return done(false, '目标索引越界: ' + i + ' / ' + ts.length);
        return JSON.stringify({ ok:true, x:ts[i].x, y:ts[i].y, msg:'' });
        """);

    /// <summary>点地图上某个 SVG 坐标（用 cx/cy 匹配最近的顶点）。</summary>
    public static string PickTargetByCoord(double cx, double cy) => Wrap($$"""
        var ts = vertexTargets();
        var best = null, bestD = 1e9;
        for(var i=0;i<ts.length;i++){
          var d = Math.abs(ts[i].cx - ({{cx}})) + Math.abs(ts[i].cy - ({{cy}}));
          if(d < bestD){ bestD = d; best = ts[i]; }
        }
        if(!best) return done(false, '没有可放置目标');
        return JSON.stringify({ ok:true, x:best.x, y:best.y, dist:bestD, msg:'' });
        """);

    /// <summary>
    /// 强盗可移动的目标（地块中心，viewport 坐标）。
    /// 掷出 7 之后页面会进入「等待你移动强盗」，不处理就会一直卡住。
    ///
    /// 关键：真正渲染的地块是 <c>&lt;use href="#trN"&gt;</c>，
    /// 而 <c>g#trN</c> 本身在 &lt;defs&gt; 里只是模板（getBoundingClientRect 全是 0）。
    /// 直接查 g#trN 会一个目标都拿不到。
    /// </summary>
    public static string RobberTargets() => Wrap("""
        var svg = document.querySelector('svg#svg');
        if(!svg) return JSON.stringify({ ok:false, msg:'没有棋盘', targets:[] });

        // 强盗在棋盘上的真实位置。
        //
        // 坑：#rob 这个 id 是 <defs> 里的模板定义（宽高为 0，x/y 是模板坐标 -130/45），
        // 直接量它得到的是假坐标，导致「排除强盗地块」完全失效，
        // AI 于是反复点强盗所在的那块地（点了没反应）→ 死循环。
        // 真正的实例是 <use xlink:href="#rob">，必须按这个找。
        var robRect = null;
        var allUse = svg.querySelectorAll('use');
        for(var ri=0; ri<allUse.length; ri++){
          var ru = allUse[ri];
          var rh = ru.getAttribute('href') || ru.getAttribute('xlink:href') || '';
          if(rh !== '#rob') continue;
          var rr = ru.getBoundingClientRect();
          if(rr.width > 2 && rr.height > 2){
            robRect = { cx: rr.left + rr.width/2, cy: rr.top + rr.height/2, w: rr.width };
            break;
          }
        }

        var out = [];
        var uses = svg.querySelectorAll('use');
        for(var i=0;i<uses.length;i++){
          var u = uses[i];
          var href = u.getAttribute('href') || u.getAttribute('xlink:href') || '';
          if(!/^#tr\d+$/.test(href)) continue;

          var r = u.getBoundingClientRect();
          if(r.width < 10 || r.height < 10) continue;

          // 强盗所在的地块不能选。
          // 判据用「强盗图标中心落在地块矩形内」，比比坐标差更可靠：
          // 强盗图标中心常与地块中心差十几个像素，用 6px 阈值根本挡不住。
          if(robRect && robRect.w > 2 &&
             robRect.cx >= r.left && robRect.cx <= r.right &&
             robRect.cy >= r.top && robRect.cy <= r.bottom) continue;

          var cx = r.left + r.width/2, cy = r.top + r.height/2;
          out.push({ i:out.length, tile:href.slice(1), x:cx, y:cy });
        }
        return JSON.stringify({ ok:true, count:out.length, targets:out, hasRobber:!!robRect });
        """);

    /// <summary>按索引点一个强盗目标地块。</summary>
    public static string PickRobberIndex(int index) => Wrap($$"""
        var svg = document.querySelector('svg#svg');
        if(!svg) return done(false, '没有棋盘');

        // 同 RobberTargets：必须找棋盘上的真实实例，不能量 <defs> 里的模板
        var robRect = null;
        var allUse = svg.querySelectorAll('use');
        for(var ri=0; ri<allUse.length; ri++){
          var ru = allUse[ri];
          var rh = ru.getAttribute('href') || ru.getAttribute('xlink:href') || '';
          if(rh !== '#rob') continue;
          var rr = ru.getBoundingClientRect();
          if(rr.width > 2 && rr.height > 2){
            robRect = { cx: rr.left + rr.width/2, cy: rr.top + rr.height/2 };
            break;
          }
        }

        var k = 0, want = {{index}}, found = null;
        var uses = svg.querySelectorAll('use');
        for(var i=0;i<uses.length;i++){
          var u = uses[i];
          var href = u.getAttribute('href') || u.getAttribute('xlink:href') || '';
          if(!/^#tr\d+$/.test(href)) continue;

          var r = u.getBoundingClientRect();
          if(r.width < 10 || r.height < 10) continue;

          if(robRect &&
             robRect.cx >= r.left && robRect.cx <= r.right &&
             robRect.cy >= r.top && robRect.cy <= r.bottom) continue;

          var cx = r.left + r.width/2, cy = r.top + r.height/2;
          if(k === want){ found = { x:cx, y:cy, tile:href.slice(1) }; break; }
          k++;
        }
        if(!found) return done(false, '强盗目标索引越界: ' + want);
        return JSON.stringify({ ok:true, x:found.x, y:found.y, tile:found.tile, msg:'' });
        """);

    /// <summary>等待渲染：返回当前阶段文字，供 C# 侧轮询。</summary>
    public static string PhaseText() => Wrap("""
        var t = norm(document.body.innerText);
        var m = t.match(/等待你[^\s]{1,12}|请[^\s]{1,16}|轮到你|你的回合/);
        return JSON.stringify({ ok:true, status: m? m[0] : '', url:location.href });
        """);

    /// <summary>结束游戏（房主可用）。</summary>
    public static string EndGame() => Wrap("""
        var b = btnExact('结束游戏');
        if(!b) return done(false, '找不到结束游戏按钮');
        realClick(b);
        return done(true, '已点击结束游戏');
        """);
}
