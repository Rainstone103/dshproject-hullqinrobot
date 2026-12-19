using System.Text.Json;

namespace RailwayTour.Core.Automation;

/// <summary>
/// 截码战的页面操作脚本。
///
/// 沿用牛头王/卡坦岛的两条铁律：
///   1. 按钮匹配一律**精确**比较，绝不用子串
///      （顶部有「结束游戏」，用 contains('结束') 会直接终止整局）
///   2. React 受控输入框必须用**原生 setter + input 事件**才能生效，
///      直接赋 el.value 不会触发 React 的 onChange
/// </summary>
public static class JmzScripts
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
          // React 受控输入：必须用原生 setter，否则 React 不认
          function setNativeValue(el, value){
            var proto = el.tagName === 'TEXTAREA'
              ? window.HTMLTextAreaElement.prototype
              : window.HTMLInputElement.prototype;
            var setter = Object.getOwnPropertyDescriptor(proto, 'value').set;
            setter.call(el, value);
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
          }
          {{body}}
        })();
        """;

    /// <summary>进入指定房间。</summary>
    public static string EnterRoom(string roomId) => Wrap($$"""
        var want = {{Js(roomId)}};
        if(location.pathname.indexOf('/jmz/' + want) >= 0) return done(true, '已在房间');
        location.href = 'https://game.hullqin.cn/jmz/' + encodeURIComponent(want);
        return done(true, '跳转到 ' + want);
        """);

    /// <summary>
    /// 设置昵称。
    ///
    /// 截码战允许「1 个汉字 / 1 个表情 / 2 个英文」，
    /// 和铁路环游的规则一致，所以 NicknameAllocator 的产物可以直接用。
    /// </summary>
    public static string SetNickname(string nickname) => Wrap($$"""
        var want = {{Js(nickname)}};
        var inputs = [].slice.call(document.querySelectorAll('input[type=text],input:not([type])'));
        for(var i=0;i<inputs.length;i++){
          var el = inputs[i];
          var ph = el.placeholder || '';
          if(ph.indexOf('名字') >= 0 || ph.indexOf('昵称') >= 0){
            setNativeValue(el, want);
            return done(true, '昵称设为 ' + want);
          }
        }
        // 没有名字输入框：可能已经设过，或还没进房
        return done(false, '没找到昵称输入框');
        """);

    /// <summary>点「加入」坐到最小的空位。</summary>
    public static string JoinSeat() => Wrap("""
        var cands = [].slice.call(document.querySelectorAll('button,div,span')).filter(function(e){
          return txt(e) === '加入' && e.offsetParent !== null;
        });
        if(cands.length === 0) return done(false, '没有「加入」按钮');
        realClick(cands[0]);
        return done(true, '已坐下（最小可坐座位）');
        """);

    /// <summary>离开座位去观战。</summary>
    public static string LeaveSeat() => Wrap("""
        var b = btnExact('离开座位，观战');
        if(!b) return done(false, '没有「离开座位」按钮');
        realClick(b);
        return done(true, '已离开座位');
        """);

    /// <summary>
    /// 设置人数（房主）。
    ///
    /// 页面上是 <label class="choice"><input class="choice-input" type="radio">
    /// <span class="choice-option">4人</span></label>。
    /// 必须用原生 setter + change 事件，React 才会更新。
    /// </summary>
    public static string ConfigurePlayers(int players) => Wrap($$"""
        var want = {{players}} + '人';
        var labels = [].slice.call(document.querySelectorAll('label.choice'));
        for(var i=0;i<labels.length;i++){
          var lab = labels[i];
          if(txt(lab) !== want) continue;
          var inp = lab.querySelector('input.choice-input') || lab.querySelector('input[type=radio]');
          if(!inp) continue;
          if(inp.checked) return done(true, '人数已是 ' + want);
          var setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'checked').set;
          setter.call(inp, true);
          inp.dispatchEvent(new Event('click', { bubbles: true }));
          inp.dispatchEvent(new Event('change', { bubbles: true }));
          return done(true, '人数设为 ' + want);
        }
        return done(false, '没找到人数选项 ' + want);
        """);

    /// <summary>房主开始游戏。</summary>
    public static string StartGame() => Wrap("""
        var b = btnExact('开始游戏');
        if(!b) return done(false, '没有「开始游戏」按钮（可能人数不够或已开局）');
        realClick(b);
        return done(true, '已点开始游戏');
        """);

    /// <summary>
    /// 提交三条线索。
    ///
    /// 输入框 id 固定为 jmz-clue-0/1/2，顺序就是密码三位。
    /// 填完点「锁定三条线索」。
    /// </summary>
    public static string SubmitClues(IReadOnlyList<string> clues) => Wrap($$"""
        var vals = {{JsonSerializer.Serialize(clues)}};
        var filled = 0;
        for(var i=0;i<3;i++){
          var el = document.getElementById('jmz-clue-' + i);
          if(!el) continue;
          setNativeValue(el, vals[i] || '');
          filled++;
        }
        if(filled === 0) return done(false, '没找到线索输入框');

        // 等 React 把状态吃进去再点锁定
        return new Promise(function(resolve){
          setTimeout(function(){
            var b = btnExact('锁定三条线索');
            if(!b) return resolve(done(false, '填了 ' + filled + ' 条但没找到「锁定三条线索」'));
            realClick(b);
            resolve(done(true, '已提交 ' + filled + ' 条线索'));
          }, 600);
        });
        """);

    /// <summary>
    /// 提交解码密码。
    ///
    /// 解码阶段是点按钮「选择数字 1/2/3/4」依次输入三位，
    /// 然后点「确认提交密码」。不能直接赋值。
    /// </summary>
    public static string SubmitCode(IReadOnlyList<int> code) => Wrap($$"""
        var digits = {{JsonSerializer.Serialize(code)}};
        if(!digits || digits.length !== 3) return done(false, '密码必须是三位');

        // 先撤回已有的（避免叠加）
        for(var g=0; g<5; g++){
          var undo = btnExact('撤回一位');
          if(!undo) break;
          realClick(undo);
        }

        return new Promise(function(resolve){
          var i = 0;
          function step(){
            if(i >= digits.length){
              setTimeout(function(){
                var ok = btnExact('确认提交密码');
                if(!ok) return resolve(done(false, '点完数字但没找到「确认提交密码」'));
                realClick(ok);
                resolve(done(true, '已提交密码 ' + digits.join('-')));
              }, 500);
              return;
            }
            var b = btnExact('选择数字 ' + digits[i]);
            if(!b) return resolve(done(false, '没找到「选择数字 ' + digits[i] + '」'));
            realClick(b);
            i++;
            setTimeout(step, 350);
          }
          step();
        });
        """);
}
