using System.Text.Json;

namespace RailwayTour.Core.Automation;

/// <summary>
/// 牛头王的页面操作脚本。
///
/// 关键教训（沿用卡坦岛）：
///   · 按钮匹配一律**精确**比较（去 emoji 后 ===），绝不用子串：
///     顶部有「结束游戏」，用 contains('结束') 会把整局终止。
///   · React 受控组件点完不要同步读回状态，确认交给下一轮探测。
/// </summary>
public static class NimmtScripts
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
          function isDisabled(b){
            if(!b) return true;
            if(b.disabled) return true;
            if(b.getAttribute('aria-disabled')==='true') return true;
            return false;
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
          {{body}}
        })();
        """;

    /// <summary>进入指定房间。</summary>
    public static string EnterRoom(string roomId) => Wrap($$"""
        var want = {{Js(roomId)}};
        if(location.pathname.indexOf('/ntw/' + want) >= 0) return done(true, '已在房间');
        location.href = 'https://game.hullqin.cn/ntw/' + encodeURIComponent(want);
        return done(true, '跳转到 ' + want);
        """);

    /// <summary>设置昵称。</summary>
    public static string SetNickname(string nickname) => Wrap($$"""
        var want = {{Js(nickname)}};
        var i = document.querySelector('input[placeholder="新的名字"]');
        if(!i) return done(false, '找不到昵称输入框');
        var setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype,'value').set;
        setter.call(i, want);
        i.dispatchEvent(new Event('input',{bubbles:true}));
        i.dispatchEvent(new Event('change',{bubbles:true}));
        return done(true, '昵称设为 ' + want);
        """);

    /// <summary>坐到某个座位（1 起）。空位的按钮是「加入」或「换位」。</summary>
    public static string SitDown(int seat) => Wrap($$"""
        var idx = {{seat - 1}};
        var el = document.querySelector('#userseat' + idx);
        if(!el) return done(false, '找不到座位 ' + {{seat}});
        var b = el.querySelector('button');
        if(!b) return done(true, '座位 ' + {{seat}} + ' 已是我');
        var t = txt(b);
        if(t.indexOf('加入') < 0 && t.indexOf('换位') < 0)
          return done(false, '座位 ' + {{seat}} + ' 按钮不是加入/换位: ' + t);
        realClick(b);
        return done(true, '已请求坐进座位 ' + {{seat}});
        """);

    /// <summary>设置人数（2..16）。</summary>
    public static string SetPlayerCount(int n) => Wrap($$"""
        var want = {{Js(n + "人")}};
        var radios = [].slice.call(document.querySelectorAll('input[type=radio]'));
        for(var i=0;i<radios.length;i++){
          var lab = radios[i].closest('label') || radios[i].parentElement;
          if(!lab) continue;
          if(norm(lab.innerText) !== want) continue;
          if(radios[i].checked) return done(true, '已经是 ' + want);
          try{ radios[i].click(); }catch(e){}
          if(!radios[i].checked){ try{ lab.click(); }catch(e){} }
          // 不立刻断言：React 受控组件要等重渲染
          return done(true, '已点击 ' + want + '（等生效）');
        }
        return done(false, '找不到 ' + want + ' 选项');
        """);

    /// <summary>选择牌库模式。</summary>
    public static string SetDeckMode(string optionText) => Wrap($$"""
        var want = {{Js(optionText)}};
        var radios = [].slice.call(document.querySelectorAll('input[type=radio]'));
        for(var i=0;i<radios.length;i++){
          var lab = radios[i].closest('label') || radios[i].parentElement;
          if(!lab) continue;
          if(norm(lab.innerText) !== want) continue;
          if(radios[i].checked) return done(true, '已经是 ' + want);
          try{ radios[i].click(); }catch(e){}
          if(!radios[i].checked){ try{ lab.click(); }catch(e){} }
          return done(true, '已点击 ' + want + '（等生效）');
        }
        return done(false, '找不到牌库模式 ' + want);
        """);

    /// <summary>开始游戏。</summary>
    public static string StartGame() => Wrap("""
        var b = btnExact('开始游戏');
        if(!b) return done(false, '找不到开始游戏按钮');
        if(isDisabled(b)) return done(false, '开始游戏按钮不可用（人数不足？）');
        realClick(b);
        return done(true, '已点击开始游戏');
        """);

    /// <summary>读取当前配置（人数 + 牌库模式）。</summary>
    public static string ReadConfig() => Wrap("""
        var players = 0, deck = '';
        var radios = [].slice.call(document.querySelectorAll('input[type=radio]'));
        for(var i=0;i<radios.length;i++){
          if(!radios[i].checked) continue;
          var lab = radios[i].closest('label') || radios[i].parentElement;
          if(!lab) continue;
          var t = norm(lab.innerText);
          var mm = t.match(/^(\d+)人$/);
          if(mm){ players = parseInt(mm[1],10); continue; }
          if(t.indexOf('牌') >= 0 && !deck) deck = t;
        }
        return JSON.stringify({players:players, deck:deck});
        """);

    /// <summary>
    /// 打出某张手牌。
    ///
    /// 实测流程（两步，且按钮文字会变）：
    ///   1. 点手牌 → 该牌加上 border-orange-500 选中态
    ///   2. 底部按钮的文字从「选一张牌打出」变成「出 7」
    /// 所以必须**先点牌、再重新找按钮**，不能一开始就按「选一张牌打出」定位。
    /// </summary>
    public static string ChooseCard(int card) => Wrap($$"""
        var want = {{card}};

        // 找手牌容器：含「我的手牌」标题的那个区块
        var title = null;
        var tw = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
        while(tw.nextNode()){
          if((tw.currentNode.nodeValue||'').indexOf('我的手牌') >= 0){ title = tw.currentNode.parentElement; break; }
        }
        if(!title) return done(false, '找不到手牌区');
        var box = title.parentElement;
        if(!box) return done(false, '找不到手牌容器');

        var cardEl = null;
        var els = [].slice.call(box.querySelectorAll('div.cursor-pointer'));
        for(var i=0;i<els.length;i++){
          var spans = els[i].querySelectorAll('span');
          if(!spans.length) continue;
          var nm = norm(spans[0].textContent).match(/^(\d{1,3})$/);
          if(nm && parseInt(nm[1],10) === want){ cardEl = els[i]; break; }
        }
        if(!cardEl) return done(false, '手牌里没有 ' + want);

        // 第一步：选中
        realClick(cardEl);

        // 第二步：找「出 N」按钮（选中后才会出现这个文字）
        var go = btnExact('出 ' + want);
        if(!go){
          // 有的情况文字还是「选一张牌打出」
          go = btnExact('选一张牌打出');
        }
        if(!go) return done(false, '选中了 ' + want + ' 但找不到出牌按钮');
        if(isDisabled(go)) return done(false, '出牌按钮不可用');

        realClick(go);
        return done(true, '已打出 ' + want);
        """);

    /// <summary>
    /// 已选中牌时，只点「出 N」按钮。
    /// 选中后按钮文字会从「选一张牌打出」变成「出 7」。
    /// </summary>
    public static string ConfirmChosen() => Wrap("""
        for(var i=0;i<btns().length;i++){
          var t = txt(btns()[i]);
          if(!/^出\s*\d{1,3}$/.test(t)) continue;
          if(isDisabled(btns()[i])) return done(false, '出牌按钮不可用');
          realClick(btns()[i]);
          return done(true, '已点 ' + t);
        }
        // 还没变成「出 N」，退回通用按钮
        var go = btnExact('选一张牌打出');
        if(!go) return done(false, '找不到出牌按钮');
        if(isDisabled(go)) return done(false, '出牌按钮不可用');
        realClick(go);
        return done(true, '已点选一张牌打出');
        """);

    /// <summary>
    /// 需要吃行时，选第 N 行（0 起）。
    ///
    /// 实测流程：牌放不进任何行时，**必须先出牌**，
    /// 页面之后才会出现「收第1行（6🐮）」这种专用按钮。
    /// 直接点行容器是无效的（曾经卡在这里反复点同一行）。
    /// </summary>
    public static string TakeRow(int rowIndex) => Wrap($$"""
        var want = {{rowIndex + 1}};
        // 按钮文字形如「收第3行（1🐮）」
        var re = new RegExp('^收第' + want + '行');
        for(var i=0;i<btns().length;i++){
          var t = txt(btns()[i]);
          if(!re.test(t)) continue;
          if(isDisabled(btns()[i])) return done(false, '收行按钮不可用: ' + t);
          realClick(btns()[i]);
          return done(true, '已点 ' + t);
        }
        return done(false, '找不到「收第' + want + '行」按钮');
        """);

    /// <summary>列出当前可选的「收第N行」按钮（用于确认是否已进入吃行阶段）。</summary>
    public static string TakeRowOptions() => Wrap("""
        var out = [];
        for(var i=0;i<btns().length;i++){
          var t = txt(btns()[i]);
          if(/^收第\d+行/.test(t)) out.push(t);
        }
        return JSON.stringify({ok:true, count:out.length, options:out});
        """);

    /// <summary>点掉可能的确认框。</summary>
    public static string ConfirmDialog() => Wrap("""
        var names = ['确定','确认','好','是','吃下'];
        for(var i=0;i<names.length;i++){
          var b = btnExact(names[i]);
          if(b && !isDisabled(b)){ realClick(b); return done(true, '已点 ' + names[i]); }
        }
        return done(true, '没有确认框');
        """);

    /// <summary>
    /// 本轮结束、计分展示阶段 → 点「下一轮」继续。
    /// 不处理这个阶段 Bot 会一直空转（曾经卡在这里，日志只剩循环心跳）。
    /// </summary>
    public static string NextRound() => Wrap("""
        var b = btnExact('下一轮');
        if(!b) return done(false, '找不到「下一轮」按钮');
        if(isDisabled(b)) return done(false, '「下一轮」不可用');
        realClick(b);
        return done(true, '已点下一轮');
        """);

    /// <summary>结束整局（危险操作，只在明确需要时调用）。</summary>
    public static string EndGame() => Wrap("""
        var b = btnExact('结束游戏');
        if(!b) return done(false, '找不到结束游戏按钮');
        realClick(b);
        return done(true, '已点击结束游戏');
        """);

    /// <summary>读阶段文字，供轮询。</summary>
    public static string PhaseText() => Wrap("""
        var t = norm(document.body.innerText);
        var m = t.match(/第\s*\d+\s*轮[^。]{0,60}/);
        return JSON.stringify({ok:true, msg:(m? m[0] : t.slice(0,60))});
        """);
}
