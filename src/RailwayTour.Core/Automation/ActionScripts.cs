// 动作执行脚本生成器：把 GameAction 变成在页面里跑的 JS。
// 兼容美国版（tlhy）与欧洲版（tlhyoz）。
namespace RailwayTour.Core.Automation;

/// <summary>
/// 页面操作脚本。全部用原生 DOM 事件（click / 设置 value + input 事件），
/// 与人工点击等价，避免依赖坐标。
/// </summary>
public static class ActionScripts
{
    private const string Helpers = """
        function norm(s){return (s||'').replace(/\s+/g,' ').trim();}
        function vis(e){if(!e)return false;var r=e.getBoundingClientRect();return r.width>0&&r.height>0;}
        function cls(e){if(!e)return '';var c=e.className;return (c&&c.baseVal!==undefined?c.baseVal:c)||'';}
        function dis(b){return !b||cls(b).indexOf('cursor-not-allowed')>=0||b.disabled===true||b.disabled===''||b.getAttribute('aria-disabled')==='true';}
        function btns(){return [].slice.call(document.querySelectorAll('button')).filter(vis);}
        function btnExact(t){return btns().filter(function(b){return norm(b.innerText)===t;})[0]||null;}
        function btnHas(t){return btns().filter(function(b){return norm(b.innerText).indexOf(t)>=0;})[0]||null;}
        function btnOneOf(list){for(var i=0;i<list.length;i++){var b=btnExact(list[i]);if(b)return b;}return null;}
        function done(ok,msg){return JSON.stringify({ok:!!ok,msg:msg||''});}
        function fire(el,type){el.dispatchEvent(new MouseEvent(type,{bubbles:true,cancelable:true,view:window}));}
        // SVG 元素（如路线 <g>）没有 .click()，必须用 dispatchEvent
        function realClick(el){
          if(!el)return false;
          fire(el,'pointerdown'); fire(el,'mousedown'); fire(el,'pointerup'); fire(el,'mouseup');
          if(typeof el.click === 'function'){ el.click(); }
          else {
            el.dispatchEvent(new MouseEvent('click',{bubbles:true,cancelable:true,view:window,button:0}));
          }
          return true;
        }
        function isEu(){return location.pathname.indexOf('/tlhyoz')>=0||!!document.querySelector('.tlhyoz-game,.tlhyoz-seat,.tlhyoz-map-svg');}
        function setInput(input,value){
          var proto = input.tagName==='TEXTAREA'?window.HTMLTextAreaElement.prototype:window.HTMLInputElement.prototype;
          var setter = Object.getOwnPropertyDescriptor(proto,'value').set;
          setter.call(input,value);
          input.dispatchEvent(new Event('input',{bubbles:true}));
          input.dispatchEvent(new Event('change',{bubbles:true}));
        }
        // 选项既可能是 <button>，也可能是 span.choice-option-label（点它的外层 label）
        function clickOption(text){
          // 页面配置项是 <label><input type=radio> + <span class="choice-option"> 结构。
          // 选中态由 React 控制（input.checked / class 里的 primary）。
          //
          // 关键坑：React 是**异步重渲染**，点完立刻读还是旧值。
          // 实测：点击后 0ms / 300ms 读都是旧值，1200ms 才更新。
          // 所以不能「点完马上校验」，必须轮询等它生效，
          // 否则会误判成「改不动」，日志谎报失败（用户截图反馈）。
          function findLabel(t){
            var ls = [].slice.call(document.querySelectorAll('label, [role=radio]'));
            for(var i=0;i<ls.length;i++){
              if(norm(ls[i].innerText) === t) return ls[i];
            }
            return null;
          }
          function isOn(lab){
            if(!lab) return false;
            var inp = lab.querySelector('input');
            if(inp) return inp.checked === true;
            var box = lab.querySelector('.choice-option');
            return !!(box && box.classList.contains('primary'));
          }

          var lab = findLabel(text);
          if(!lab) return false;
          if(isOn(lab)) return true;              // 已经选中

          // 依次尝试：label → 内层可点元素 → 原生 input
          var targets = [lab];
          var inner = lab.querySelector('.choice-option') || lab.querySelector('.choice-option-label');
          if(inner) targets.push(inner);
          var inp = lab.querySelector('input');
          if(inp) targets.push(inp);

          for(var k=0;k<targets.length;k++){
            realClick(targets[k]);
            if(isOn(lab)) return true;
          }

          // 轮询等待 React 重渲染（最多约 2 秒）
          return waitFor(function(){ return isOn(findLabel(text)); }, 2000);
        }

        // 同步忙等：探测脚本是同步执行的，用 Date.now 自旋。
        // 页面配置项渲染通常在 1.2 秒内完成。
        function waitFor(pred, timeoutMs){
          var start = Date.now();
          while(Date.now() - start < timeoutMs){
            if(pred()) return true;
            var until = Date.now() + 50;
            while(Date.now() < until){ /* spin */ }
          }
          return pred();
        }

        // 按前缀匹配选项（用于「中地图（建议5-6人）」这类带后缀的选项）。
        function clickOptionStartsWith(prefix){
          function findLabel(){
            var ls = [].slice.call(document.querySelectorAll('label, [role=radio]'));
            for(var i=0;i<ls.length;i++){
              if(norm(ls[i].innerText).indexOf(prefix) === 0) return ls[i];
            }
            return null;
          }
          function isOn(lab){
            if(!lab) return false;
            var inp = lab.querySelector('input');
            if(inp) return inp.checked === true;
            var box = lab.querySelector('.choice-option');
            return !!(box && box.classList.contains('primary'));
          }

          var lab = findLabel();
          if(!lab) return false;
          if(isOn(lab)) return true;

          var targets = [lab];
          var inner = lab.querySelector('.choice-option') || lab.querySelector('.choice-option-label');
          if(inner) targets.push(inner);
          var inp = lab.querySelector('input');
          if(inp) targets.push(inp);

          for(var k=0;k<targets.length;k++){
            realClick(targets[k]);
            if(isOn(lab)) return true;
          }

          return waitFor(function(){ return isOn(findLabel()); }, 2000);
        }
        """;

    /// <summary>进入房间：设置输入框并点“进入房间”。</summary>
    public static string EnterRoom(string roomId) => Wrap($$"""
        var input = document.querySelector('input[placeholder*="房间号"], input[placeholder*="房间"]');
        if(!input) return done(false,'找不到房间号输入框');
        setInput(input, {{Js(roomId)}});
        var btn = btnHas('进入房间');
        if(!btn) return done(false,'找不到进入房间按钮');
        if(dis(btn)) return done(false,'进入房间按钮不可用');
        realClick(btn);
        return done(true,'已进入房间 ' + {{Js(roomId)}});
        """);

    /// <summary>设置昵称。</summary>
    public static string SetNickname(string nickname) => Wrap($$"""
        var input = document.querySelector('input[placeholder*="名字"], input[placeholder*="昵称"]');
        if(!input) return done(false,'找不到昵称输入框');
        setInput(input, {{Js(nickname)}});
        input.blur();
        return done(true,'昵称已设为 ' + {{Js(nickname)}});
        """);

    /// <summary>坐进指定座位（1-based）；seat=0 表示最小可坐座位。</summary>
    public static string SitDown(int seat) => Wrap($$"""
        var want = {{seat}};
        var joins = btns().filter(function(b){return norm(b.innerText)==='加入' && !dis(b);});
        if(!joins.length) return done(false,'没有可坐的座位');
        if(want <= 0){ realClick(joins[0]); return done(true,'已坐下（最小可坐座位）'); }
        for(var i=0;i<joins.length;i++){
            var host = joins[i].parentElement;
            for(var k=0;k<3 && host;k++){
                var m = norm(host.innerText).match(/(\d+)\s*$/);
                if(m && parseInt(m[1],10)===want){ realClick(joins[i]); return done(true,'已坐下 #'+want); }
                host = host.parentElement;
            }
        }
        realClick(joins[0]);
        return done(true,'目标座位不可用，已坐最小可坐座位');
        """);

    /// <summary>房主修改本局配置（人数 / 牌组 / 地图尺寸），不开始游戏。</summary>
    public static string ConfigureGame(int players, string? deck, string? size = null) => Wrap($$"""
        var changed = [];
        var failed = [];
        var wantPlayers = {{players}};
        var wantDeck = {{Js(deck ?? string.Empty)}};
        var wantSize = {{Js(size ?? string.Empty)}};

        // 先判断配置面板在不在。
        // 面板只在「还没开始游戏」时存在；开始后 React 会把它整个移除，
        // 此时不是「改不动」，而是「已经开始了，改不了」——
        // 这两种情况必须分开报，否则日志会误导成「你不是房主」。
        function hasPanel(){
          if(document.querySelector('.game-settings')) return true;
          var ls = [].slice.call(document.querySelectorAll('label, [role=radio]'));
          for(var i=0;i<ls.length;i++){
            if(/^([2-9]|1[0-6])人$/.test(norm(ls[i].innerText))) return true;
          }
          return false;
        }

        if(!hasPanel()){
          return done(false, '配置面板不存在：游戏已经开始，人数/牌组只能在开始前修改');
        }

        if(wantPlayers >= 2 && wantPlayers <= 16){
            if(clickOption(wantPlayers+'人')) changed.push(wantPlayers+'人');
            else failed.push(wantPlayers+'人');
        }
        if(wantDeck){
            if(clickOption(wantDeck)) changed.push(wantDeck);
            else failed.push(wantDeck);
        }
        // 卡坦岛地图尺寸（小/中/大）。选项文字带人数建议，
        // 例如「中地图（建议5-6人）」，所以按前缀匹配。
        if(wantSize){
            if(clickOptionStartsWith(wantSize)) changed.push(wantSize);
            else failed.push(wantSize);
        }

        // 必须如实反映结果：之前 clickOption 只检查「找到元素」就返回 true，
        // 于是日志一直报「3人 / 基础」成功，但页面根本没变（用户截图反馈）。
        if(failed.length > 0){
            return done(false, '改不动：' + failed.join(',') +
                (changed.length ? '（已生效：' + changed.join(',') + '）' : '') +
                '。可能你不是房主，或配置面板已锁定');
        }
        return done(true, changed.join(' / '));
        """);

    /// <summary>房主开始游戏（可指定人数、牌组、地图尺寸）。</summary>
    public static string StartGame(int players, string? deck, string? size = null) => Wrap($$"""
        var wantPlayers = {{players}};
        var wantDeck = {{Js(deck ?? string.Empty)}};
        var wantSize = {{Js(size ?? string.Empty)}};

        var notes = [];
        var failed = [];
        if(wantPlayers >= 2 && wantPlayers <= 16){
            if(clickOption(wantPlayers+'人')) notes.push('人数='+wantPlayers);
            else failed.push(wantPlayers+'人');
        }
        if(wantDeck){
            if(clickOption(wantDeck)) notes.push('牌组='+wantDeck);
            else failed.push(wantDeck);
        }
        if(wantSize){
            if(clickOptionStartsWith(wantSize)) notes.push('地图='+wantSize);
            else failed.push(wantSize);
        }

        // 配置没改成功就别急着开始，否则开出来的局人数不对
        if(failed.length > 0){
            return done(false, '配置改不动：' + failed.join(',') +
                '。可能你不是房主，或配置面板已锁定' +
                (notes.length ? '（已生效：' + notes.join(',') + '）' : ''));
        }

        var start = btnExact('开始游戏');
        if(!start) return done(false,'找不到开始游戏按钮（可能不是房主）');
        if(dis(start)) return done(false,'开始游戏按钮不可用：' + notes.join(','));
        realClick(start);
        return done(true,'已开始游戏（' + notes.join(' / ') + '）');
        """);

    /// <summary>
    /// 只点选车票（不确认）。欧洲版票没有稳定 id，按「分数」匹配更稳：
    /// 选分数最高的若干张。
    /// </summary>
    public static string SelectTopTickets(int count) => Wrap($$"""
        var want = {{count}};
        var eu = isEu();
        var cards = eu
            ? [].slice.call(document.querySelectorAll('.tlhyoz-ticket'))
            : [].slice.call(document.querySelectorAll('[data-testid^="tlhy-ticket-"]'));
        if(!cards.length) return done(false,'找不到车票');

        function isSel(c){
            var k = cls(c);
            return k.indexOf('selected')>=0 || k.indexOf('-sel')>=0 || c.getAttribute('aria-pressed')==='true';
        }
        function points(c){
            var m = norm(c.innerText).match(/(\d+)\s*分/);
            return m ? parseInt(m[1],10) : 0;
        }

        // 分数从高到低，点前 want 张
        var order = cards.map(function(c,i){ return {c:c, i:i, p:points(c)}; })
                         .sort(function(a,b){ return b.p - a.p; });

        var clicked = 0, nowSel = 0;
        for(var k=0;k<order.length;k++){
            var sel = isSel(order[k].c);
            if(sel) nowSel++;
            if(k < want && !sel){ realClick(order[k].c); clicked++; nowSel++; }
        }
        return done(nowSel >= want, '已选 '+nowSel+' 张（本次点击 '+clicked+'）');
        """);

    /// <summary>选车票阶段：点选指定票并确认。</summary>
    public static string KeepTickets(IReadOnlyList<int> ticketIds) => Wrap($$"""
        var want = {{Js(JsonIds(ticketIds))}};
        var eu = isEu();
        var cards = eu
            ? [].slice.call(document.querySelectorAll('.tlhyoz-ticket'))
            : [].slice.call(document.querySelectorAll('[data-testid^="tlhy-ticket-"]'));
        if(!cards.length) return done(false,'找不到车票');
        function isSel(c){return cls(c).indexOf('selected')>=0||cls(c).indexOf('-sel')>=0||c.getAttribute('aria-pressed')==='true';}

        for(var i=0;i<cards.length;i++){
            var c = cards[i];
            // 欧洲版没有 id，用 1-based 序号；美国版用 data-testid 数字
            var id = eu ? (i+1) : parseInt((c.getAttribute('data-testid')||'').replace('tlhy-ticket-',''),10);
            var shouldSel = want.indexOf(id) >= 0;
            if(shouldSel && !isSel(c)) realClick(c);
            else if(!shouldSel && isSel(c)) realClick(c);
        }

        var keep = btnHas('保留选中的车票') || btnHas('确认保留');
        if(!keep) return done(false,'找不到确认按钮');
        if(dis(keep)) return done(false,'确认按钮不可用（至少选 2 张）');
        realClick(keep);
        return done(true,'已保留 ' + want.length + ' 张车票');
        """);

    /// <summary>拿一张明牌（按颜色）。</summary>
    public static string TakeFaceUp(string colorCn) => Wrap($$"""
        var want = {{Js(colorCn)}};
        var eu = isEu();

        // 欧洲版：button.tlhyoz-supply-card，文本「拿取第 N 张明牌， 绿」
        if(eu){
            var cards = [].slice.call(document.querySelectorAll('button.tlhyoz-supply-card'));
            var pick = null, fallback = null;
            for(var i=0;i<cards.length;i++){
                var t = norm(cards[i].innerText);
                if(dis(cards[i])) continue;
                if(!fallback) fallback = cards[i];
                // 火车头只有第一张能拿，优先普通色
                if(want && t.indexOf(want) >= 0 && t.indexOf('火车头') < 0){ pick = cards[i]; break; }
            }
            // 没匹配到颜色：拿第一张非火车头的
            if(!pick){
                for(var j=0;j<cards.length;j++){
                    var t2 = norm(cards[j].innerText);
                    if(!dis(cards[j]) && t2.indexOf('火车头') < 0){ pick = cards[j]; break; }
                }
            }
            if(!pick) pick = fallback;
            if(!pick) return done(false, '没有可拿的明牌');
            realClick(pick);
            return done(true, '已拿明牌: ' + norm(pick.innerText).slice(0, 24));
        }

        // 美国版
        var market = document.querySelector('[data-testid="tlhy-market-cards"]');
        if(!market) return done(false,'找不到明牌区');
        var usCards = [].slice.call(market.querySelectorAll('.tlhy-train-card'));
        for(var k=0;k<usCards.length;k++){
            var a2 = norm(usCards[k].getAttribute('aria-label') || usCards[k].innerText);
            if(a2.indexOf(want) >= 0){
                if(cls(usCards[k]).indexOf('cursor-not-allowed')>=0) return done(false,'该明牌不可拿');
                realClick(usCards[k]);
                return done(true, '已拿明牌 ' + want);
            }
        }
        return done(false, '明牌区没有 ' + want);
        """);

    /// <summary>暗抽（欧洲版叫「盲摸」）。</summary>
    public static string TakeBlind() => Wrap("""
        // 欧洲版：盲摸一张 / 盲摸两张
        var b = btnOneOf(['盲摸一张','盲摸','暗抽一张','暗抽','从牌堆抽一张','摸牌']);
        if(b && !dis(b)){ realClick(b); return done(true,'已暗抽一张: ' + norm(b.innerText)); }
        return done(false,'找不到暗抽/盲摸按钮');
        """);

    /// <summary>抽车票（欧洲版叫「摸车票」）。</summary>
    public static string DrawTickets() => Wrap("""
        var b = btnOneOf(['摸车票','抽取车票','抽车票','选择车票','抽三张车票']);
        if(!b) return done(false,'找不到抽车票按钮');
        if(dis(b)) return done(false,'抽取车票不可用');
        realClick(b);
        return done(true,'已抽车票: ' + norm(b.innerText));
        """);

    /// <summary>
    /// 取一条路线在页面上的中心坐标（给真实鼠标点击用）。
    /// hullqin 只认 isTrusted 指针事件，所以「点线路占线」必须用真实点击。
    /// 注意：元素可能滚出视口，必须先 scrollIntoView 再取坐标。
    /// </summary>
    public static string RouteCenter(int routeId, string? routeLabel = null) => Wrap($$"""
        var wantId = {{routeId}};
        var wantLabel = {{Js(routeLabel ?? string.Empty)}};
        var eu = isEu();

        function center(el){
            if(!el) return null;
            var target = el.querySelector('path') || el;
            // 先滚进视口，否则坐标会落在视口外，真实点击无效
            try { target.scrollIntoView({block:'center', inline:'center'}); } catch(e) { el.scrollIntoView(); }
            var b = target.getBoundingClientRect();
            if(b.width <= 0 || b.height <= 0) return null;
            var x = b.left + b.width/2, y = b.top + b.height/2;
            // 视口外的坐标不能点
            if(y < 0 || y > window.innerHeight || x < 0 || x > window.innerWidth)
                return { outOfView:true, x:x, y:y };
            return { x:x, y:y };
        }

        var el = null;
        if(eu){
            el = document.querySelector('.tlhyoz-map-route[data-route-id="' + wantId + '"]');
            if(!el && wantLabel){
                var all = [].slice.call(document.querySelectorAll('.tlhyoz-map-route'));
                for(var i=0;i<all.length;i++){
                    if(norm(all[i].getAttribute('aria-label')) === wantLabel){ el = all[i]; break; }
                }
            }
            if(!el){
                var els = [].slice.call(document.querySelectorAll('.tlhyoz-map-route'));
                if(wantId >= 1 && wantId <= els.length) el = els[wantId-1];
            }
        } else {
            el = document.querySelector('[data-testid="tlhy-route-' + wantId + '"]');
        }

        var c = center(el);
        if(!c) return JSON.stringify({ok:false, msg:'找不到路线 ' + wantId});
        if(c.outOfView) return JSON.stringify({ok:false, msg:'路线 ' + wantId + ' 不在视口内'});
        return JSON.stringify({ok:true, x:c.x, y:c.y, msg:''});
        """);

    /// <summary>读当前选中的路线 id（没有选中返回 null）。</summary>
    public static string SelectedRouteId() => Wrap("""
        var eu = isEu();
        if(eu){
            var els = [].slice.call(document.querySelectorAll('.tlhyoz-map-route'));
            for(var i=0;i<els.length;i++)
                if(els[i].getAttribute('aria-pressed')==='true')
                    return JSON.stringify({ok:true, id:i+1});
            return JSON.stringify({ok:true, id:null});
        }
        var gs = [].slice.call(document.querySelectorAll('[data-testid^="tlhy-route-"]'));
        for(var j=0;j<gs.length;j++){
            if(gs[j].getAttribute('aria-pressed')==='true'){
                var n = parseInt((gs[j].getAttribute('data-testid')||'').replace('tlhy-route-',''),10);
                return JSON.stringify({ok:true, id:n});
            }
        }
        return JSON.stringify({ok:true, id:null});
        """);

    /// <summary>点「下一条可修」或「上一条可修」，返回是否有按钮可点。</summary>
    public static string CycleRoute(bool forward) => Wrap($$"""
        var label = {{Js(forward ? "下一条可修" : "上一条可修")}};
        var b = btnExact(label);
        if(!b) return JSON.stringify({ok:false, msg:'没有「' + label + '」按钮'});
        if(dis(b)) return JSON.stringify({ok:false, msg:'「' + label + '」不可用'});
        realClick(b);
        return JSON.stringify({ok:true, msg:'已点 ' + label});
        """);

    /// <summary>
    /// 修建当前选中的路线。
    ///
    /// <paramref name="useColorCn"/> 非空时用它指定的颜色。
    /// 为空时不再盲取第一个按钮，而是按「富余度」挑：
    /// 手上的该颜色越多越舍得花，火车头最珍贵放最后。
    /// 这样普通路线也会自动避开你攒着修长路的颜色。
    /// </summary>
    public static string ClaimCurrent(string? useColorCn, string? payPlanJson = null) => Wrap($$"""
        var wantColor = {{Js(useColorCn ?? string.Empty)}};
        var payPlan = {{(string.IsNullOrWhiteSpace(payPlanJson) ? "null" : payPlanJson)}};
        var claimBtns = btns().filter(function(b){
            return !dis(b) && /修建|铺路/.test(norm(b.innerText));
        });
        if(!claimBtns.length)
            return done(false,'当前没有可用的修建按钮（可能不是你的回合或车卡不足）');


        // AI 自己指定的付款组合：直接找文案对得上的按钮
        if(payPlan){
            var wantParts = [];
            for(var pk in payPlan){
                if(payPlan[pk] > 0) wantParts.push(pk + ' ' + payPlan[pk]);
            }
            for(var pi=0; pi<claimBtns.length; pi++){
                var ptxt = norm(claimBtns[pi].innerText);
                var allMatch = wantParts.every(function(w){ return ptxt.indexOf(w) >= 0; });
                if(allMatch){
                    realClick(claimBtns[pi]);
                    return done(true, '按 AI 计划修建：' + ptxt);
                }
            }
            // 没有完全匹配的按钮，继续走下面的启发式
        }
        var target = null;
        if(wantColor){
            for(var i=0;i<claimBtns.length;i++){
                if(norm(claimBtns[i].innerText).indexOf(wantColor)>=0){ target = claimBtns[i]; break; }
            }
        }

        // 没指定颜色（或指定的没找到）：按手牌富余度挑最划算的一个。
        // 按钮文案形如「紫 2 修建」「火车头 1 紫 1 修建」。
        if(!target){
            var hand = {};
            [].slice.call(document.querySelectorAll('.tlhy-train-hand,.tlhyoz-hand-pile')).forEach(function(e){
                var m = norm(e.innerText).match(/^(火车头|紫|白|蓝|黄|橙|黑|红|绿)\s*(\d+)$/);
                if(m) hand[m[1]] = parseInt(m[2], 10);
            });

            var best = null, bestScore = -1;
            for(var j=0;j<claimBtns.length;j++){
                var txt = norm(claimBtns[j].innerText);
                var score = 0;
                var parts = txt.match(/(火车头|紫|白|蓝|黄|橙|黑|红|绿)\s*(\d+)/g) || [];
                for(var k=0;k<parts.length;k++){
                    var pm = parts[k].match(/(火车头|紫|白|蓝|黄|橙|黑|红|绿)\s*(\d+)/);
                    if(!pm) continue;
                    var color = pm[1], need = parseInt(pm[2], 10);
                    var have = hand[color] || 0;
                    // 富余 = 持有 - 需要；火车头大幅降权（万能牌要留）
                    score += (have - need) * (color === '火车头' ? 0.1 : 1);
                }
                if(score > bestScore){ bestScore = score; best = claimBtns[j]; }
            }
            target = best || claimBtns[0];
        }

        var label = norm(target.innerText);
        realClick(target);
        return done(true, '已点修建：' + label);
        """);

    /// <summary>
    /// 修路（单步版，保留兼容）：先选中目标路线，再点对应支付颜色的修建按钮。
    /// 欧洲版路线没有 id，按 aria-label 匹配城市对与节数。
    /// </summary>
    public static string ClaimRoute(int routeId, string? useColorCn, string? routeLabel = null) => Wrap($$"""
        var wantId = {{routeId}};
        var wantColor = {{Js(useColorCn ?? string.Empty)}};
        var wantLabel = {{Js(routeLabel ?? string.Empty)}};
        var eu = isEu();

        function selectedId(){
            if(eu){
                var els = [].slice.call(document.querySelectorAll('.tlhyoz-map-route'));
                for(var i=0;i<els.length;i++){
                    if(els[i].getAttribute('aria-pressed')==='true') return i+1;
                }
                return null;
            }
            var gs = [].slice.call(document.querySelectorAll('[data-testid^="tlhy-route-"]'));
            for(var j=0;j<gs.length;j++){
                if(gs[j].getAttribute('aria-pressed')==='true')
                    return parseInt((gs[j].getAttribute('data-testid')||'').replace('tlhy-route-',''),10);
            }
            return null;
        }

        function routeEl(id){
            if(eu){
                var els = [].slice.call(document.querySelectorAll('.tlhyoz-map-route'));
                if(id>=1 && id<=els.length) return els[id-1];
                // 用 aria-label 兜底
                if(wantLabel){
                    for(var k=0;k<els.length;k++){
                        if(norm(els[k].getAttribute('aria-label'))===wantLabel) return els[k];
                    }
                }
                return null;
            }
            return document.querySelector('[data-testid="tlhy-route-'+id+'"]');
        }

        var g = routeEl(wantId);
        if(!g && !eu) return done(false,'找不到路线 '+wantId);

        // 关键：页面不响应「点地图路线」来选中（脚本点击和真实点击都试过，aria-pressed 不变）。
        // 官方交互是：先让某条可修路线处于选中态，再用「上一条/下一条可修」循环，最后点「修建」。
        // 所以这里用循环按钮导航到目标；导航不到就用当前选中的那条（同样合法）。
        var moved = 0;
        if(selectedId() === null){
            // 还没有选中任何路线：点一下循环按钮把选中态唤出来
            var seed = btnExact('下一条可修') || btnExact('上一条可修');
            if(seed && !dis(seed)){ realClick(seed); moved++; }
        }

        if(wantId && selectedId() !== wantId){
            var guard = 0;
            while(selectedId() !== wantId && guard < 150){
                var nb = btnExact('下一条可修');
                if(!nb || dis(nb)) break;
                realClick(nb); moved++; guard++;
            }
            guard = 0;
            while(selectedId() !== wantId && guard < 150){
                var pb = btnExact('上一条可修');
                if(!pb || dis(pb)) break;
                realClick(pb); moved++; guard++;
            }
        }

        // 修建按钮：美国版「火车头 1 紫 1 修建」/「紫 2 修建」
        var claimBtns = btns().filter(function(b){
            return !dis(b) && /修建|铺路/.test(norm(b.innerText));
        });
        if(!claimBtns.length) return done(false,'当前没有可用的修建按钮（可能不是你的回合或车卡不足）');

        var target = null;
        if(wantColor){
            for(var i=0;i<claimBtns.length;i++){
                if(norm(claimBtns[i].innerText).indexOf(wantColor)>=0){ target = claimBtns[i]; break; }
            }
        }
        if(!target) target = claimBtns[0];

        var label = norm(target.innerText);
        var sel = selectedId();
        realClick(target);

        var note = sel === wantId ? '' : ('（目标 ' + wantId + ' 没导航到，改修当前选中的 ' + sel + '）');
        return done(true, '已修建路线 ' + sel + '：' + label + note);
        """);

    /// <summary>
    /// 按指定方案填付款面板，再确认修建。
    ///
    /// 「推荐支付」只保证合法，不保证划算——它可能吃掉你攒着修长路的颜色
    /// （例如要攒 6 张蓝，它却分了 2 张蓝）。所以这里按外面算好的方案
    /// 逐个颜色格填数字，再点确认。
    ///
    /// <paramref name="planJson"/> 形如 {"蓝":2,"火车头":1}。
    /// </summary>
    public static string PayWithPlan(string planJson) => Wrap($$"""
        var plan = {{planJson}};
        var colorNames = ['火车头','紫','白','黄','橙','黑','红','绿','蓝','棕'];

        function slotInputs(){
            return [].slice.call(document.querySelectorAll('input')).filter(function(el){
                var v = el.value;
                if(v === '' || v === undefined) return false;
                return /^\d{1,3}$/.test(String(v).trim());
            });
        }

        // 给每个数字框找出它对应的颜色（往上找 3 层容器里的颜色文字）
        function slotColor(el){
            var box = el.closest('div,li,label');
            for(var up=0; up<3 && box; up++){
                var tx = norm(box.innerText || '');
                for(var i=0;i<colorNames.length;i++){
                    if(tx.indexOf(colorNames[i]) >= 0) return colorNames[i];
                }
                box = box.parentElement;
            }
            return '';
        }

        function setValue(el, v){
            // React 受控输入：必须走原生 setter 再派发 input 事件，否则值不生效
            var proto = el.tagName === 'SELECT'
                ? window.HTMLSelectElement.prototype
                : window.HTMLInputElement.prototype;
            var setter = Object.getOwnPropertyDescriptor(proto, 'value').set;
            setter.call(el, String(v));
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
        }

        var inputs = slotInputs();
        if(!inputs.length) return done(false, '付款面板里找不到可填的数字格');

        var filled = 0;
        var unknown = [];
        for(var i=0;i<inputs.length;i++){
            var el = inputs[i];
            var c = slotColor(el);
            if(!c){ unknown.push(i); continue; }
            var want = plan[c] || 0;
            if(String(el.value).trim() !== String(want)) { setValue(el, want); filled++; }
        }

        var ok = btnByText('确认修建') || btnByText('确认铺路');
        if(!ok) return done(false, '填完付款后找不到「确认修建」');
        if(dis(ok)) return done(false, '「确认修建」不可用（方案可能不合法）');
        realClick(ok);

        return done(true, '已按方案填 ' + filled + ' 格并确认修建'
            + (unknown.length ? '（' + unknown.length + ' 格未识别颜色）' : ''));
        """);

    /// <summary>
    /// 确认付款面板里的修路。
    ///
    /// 有些路线（英国版「任意同色」等）不走「XX N 修建」按钮，而是：
    /// 选中路线 → 出现颜色格 + 「推荐支付」 + 「确认修建」。
    /// 逐个填颜色格要猜每种颜色填几张，容易填错；
    /// 「推荐支付」是游戏自己算的合法方案，点它再确认最稳。
    /// </summary>
    public static string ConfirmPayment() => Wrap("""
        var rec = btnByText('推荐支付') || btnByText('推荐方案');
        var recClicked = false;
        if(rec && !dis(rec)){ realClick(rec); recClicked = true; }

        var ok = btnByText('确认修建') || btnByText('确认铺路');
        if(!ok) return done(false, '付款面板里找不到「确认修建」');
        if(dis(ok)) return done(false, '「确认修建」不可用（资源可能不够）');
        realClick(ok);

        return done(true, (recClicked ? '已点推荐支付并确认修建' : '已确认修建'));
        """);

    /// <summary>取消当前选择（回到中性状态）。</summary>
    public static string CancelSelection() => Wrap("""
        var b = btnExact('取消');
        if(b && !dis(b)){ realClick(b); return done(true,'已取消'); }
        return done(false,'没有取消按钮');
        """);

    /// <summary>结束游戏（房主在游戏中可用）。</summary>
    public static string EndGame() => Wrap("""
        var b = btnExact('结束游戏');
        if(!b) return done(false,'找不到结束游戏按钮（可能不是房主或不在对局中）');
        if(dis(b)) return done(false,'结束游戏按钮不可用');
        realClick(b);
        return done(true,'已点击结束游戏');
        """);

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

    private static string JsonIds(IReadOnlyList<int> ids) => "[" + string.Join(",", ids) + "]";
}
