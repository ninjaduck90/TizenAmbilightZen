namespace TizenAmbilight
{
    /// <summary>The pages of <see cref="WebPanel"/>. Plain strings: no file access, nothing from outside
    /// the TV. All texts and values go in with textContent, never as HTML. The page asks for the state every
    /// 2 s, and only while it is really visible.</summary>
    static class WebPages
    {
        const string Head = @"<!doctype html><html lang=en><head><meta charset=utf-8>
<meta name=viewport content='width=device-width,initial-scale=1'><title>TizenAmbilightZen</title><style>
:root{color-scheme:dark;--bg:#0e0f12;--panel:#18191d;--line:#2b2d33;--dim:#9ea1a8;--fg:#f2f2f2;--on:#2f7bf5;--bad:#ff7a7a}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--fg);font:16px/1.45 system-ui,sans-serif}
h1{font-size:20px;margin:0}h2{font-size:26px;margin:0 0 4px}p{margin:0}
button,input,select{font:inherit;color:inherit}button{cursor:pointer}
:focus-visible{outline:3px solid var(--on);outline-offset:2px}
.b{background:#34363c;border:0;border-radius:10px;padding:10px 16px;min-height:44px}.b.p{background:var(--fg);color:#111;font-weight:600}
.f{background:var(--bg);border:1px solid #4a4c52;border-radius:10px;padding:9px 12px;min-height:44px;width:100%;min-width:0}
.e{color:var(--bad)}.dim{color:var(--dim)}
.login{max-width:420px;margin:0 auto;padding:40px 20px}.login label{display:block;margin:24px 0 8px}
.login .f{font-size:26px;letter-spacing:.3em;text-align:center}.login .b{width:100%;margin:14px 0}
</style>";

        public const string Login = Head + @"</head><body><main class=login><h1>TizenAmbilightZen</h1>
<form method=post action=/login><label for=p>PIN from the Settings app on the TV</label>
<input class=f id=p name=pin inputmode=numeric pattern='[0-9]{6}' maxlength=6 autocomplete=off required autofocus>
<button class='b p'>Open</button><p class=e role=alert><!--MSG--></p></form></main></body></html>";

        // not a redirect: the new cookie is SameSite=Strict, and this works the same in every browser
        public const string LoggedIn = Head + "</head><body><main class=login><p><a href=/ style=color:inherit>Continue</a></p></main><script>location.replace('/')</script></body></html>";

        public const string Panel = Head + @"<style>
header{position:sticky;top:0;z-index:2;background:var(--panel);border-bottom:1px solid var(--line)}
.top{display:flex;align-items:center;gap:12px;padding:12px 16px 6px}.top div{flex:1;min-width:0}
#s{font-size:14px;overflow-wrap:anywhere}
#t{display:flex;align-items:center;gap:12px;padding:8px 16px;background:#1d3a70}#t span{flex:1}[hidden]{display:none!important}
nav{display:flex;overflow-x:auto;padding:6px 10px 10px;gap:4px}
nav button{flex:none;background:none;border:0;border-radius:10px;padding:8px 14px;min-height:44px;text-align:left}
nav button[aria-current]{background:var(--fg);color:#111}
main{max-width:720px;padding:22px 16px 60px;margin:0 auto}.rows{margin-top:18px;background:var(--panel);border-radius:14px}
.r{padding:14px 16px;border-bottom:1px solid var(--line)}.r:last-child{border:0}
.h{display:flex;align-items:center;gap:14px}.h .n{flex:1;min-width:0;font-weight:600}.h .v{text-align:right;color:var(--dim)}
.r.off .n,.r.off .v,.r.off .c{opacity:.5}.c{margin-top:10px;display:flex;gap:10px;align-items:center}
.c input[type=range]{flex:1;min-width:0;height:44px;accent-color:var(--on)}.c .b{min-width:48px}
.y{font-size:14px;margin-top:6px}.i{font-size:14px;color:var(--dim);margin-top:6px;overflow-wrap:anywhere}.r .e{font-size:14px;margin-top:6px}
.sw{appearance:none;flex:none;width:56px;height:32px;border-radius:16px;background:#6b6e76;margin:6px 0;position:relative;cursor:pointer}
.sw::after{content:'';position:absolute;left:4px;top:4px;width:24px;height:24px;border-radius:12px;background:#fff;transition:left .15s}
.sw:checked{background:var(--on)}.sw:checked::after{left:28px}
.adv{margin-top:18px;display:flex;align-items:center;gap:14px;padding:0 16px}.adv label{flex:1}
dialog{background:#26272c;color:inherit;border:0;border-radius:16px;max-width:420px;padding:22px}dialog::backdrop{background:#000a}
dialog div{display:flex;gap:10px;justify-content:flex-end;margin-top:20px}
@media(min-width:900px){body{display:grid;grid-template-columns:270px 1fr}header{height:100vh;border:0}
header{overflow:auto}.top{flex-direction:column;align-items:flex-start}nav{flex-direction:column;overflow:visible}main{width:100%;margin:0;padding:40px}#t{flex-wrap:wrap}}
@media(prefers-reduced-motion:reduce){.sw::after{transition:none}}
</style></head><body>
<header><div class=top><div><h1>TizenAmbilightZen</h1><p id=s class=dim role=status>Loading...</p></div>
<button class=b id=out>Log out</button></div>
<div id=t hidden><span>Test pattern running</span><button class=b id=stop>Stop</button></div><nav id=n aria-label=Pages></nav></header>
<main id=m></main>
<dialog id=q><h2 id=qt></h2><p id=qx></p><div><button class=b id=qn>Cancel</button><button class='b p' id=qy></button></div></dialog>
<script>
const $=i=>document.getElementById(i),el=(t,c,x)=>{const e=document.createElement(t);if(c)e.className=c;if(x!=null)e.textContent=x;return e};
let menu=[],vals={},info={},rev='',rows=[],page=0,adv=false,gone=false,left={},sending=false;
const wait=new Map();

async function get(p){const r=await fetch(p);if(r.status==401){location.reload();throw 0}if(!r.ok)throw 0;return r.json()}
function take(j){rev=j.rev;vals=j.values;rows.forEach(r=>r.show())}

// One change at a time, the newest value of a setting wins.
function set(key,value){wait.set(key,String(value));pump()}
async function pump(){
  if(sending||!wait.size)return;sending=true;
  const [key,value]=wait.entries().next().value;wait.delete(key);
  let err='';
  try{
    const r=await fetch('/set',{method:'POST',headers:{'X-Panel':'1'},body:new URLSearchParams({key,value})});
    if(r.status==401){location.reload();return}
    if(r.ok){const j=await r.json();sending=false;take(j)}else err=await r.text();
    if(r.ok&&key=='webPanel'&&value=='0')bye('The Web Panel is switched off. You can turn it on again in the Settings app on the TV.')
  }catch(e){err='Not saved: the TV does not answer.'}
  sending=false;
  rows.forEach(r=>{if(r.key==key){r.err.textContent=err;if(err)r.show()}});
  if(key=='_reset'&&!err)$('s').textContent='Settings were reset.';
  poll();pump()
}
function bye(x){gone=true;$('m').replaceChildren(el('p','',x));$('n').replaceChildren();$('t').hidden=true;$('s').textContent=''}

let polling=false;
async function poll(){
  if(document.hidden||gone||polling)return;polling=true;
  try{const j=await get('/status.json');info=j.info;$('s').textContent=info._status||'';$('t').hidden=!j.test;
    if(j.rev!=rev&&!sending&&!wait.size)take(await get('/values.json'));else rows.forEach(r=>r.kind=='info'&&r.show())}
  catch(e){if(!gone)$('s').textContent='The TV does not answer. It may be off.'}
  polling=false
}

function ask(title,text,yes,run){$('qt').textContent=title;$('qx').textContent=text;$('qy').textContent=yes;$('qy').onclick=()=>{$('q').close();run()};$('q').showModal()}

function row(it){
  const r=el('div','r'),h=el('div','h'),n=el('span','n',it.title),v=el('span','v'),err=el('p','e'),y=el('p','y'),c=el('div','c'),id='x'+rows.length;
  n.id=id;err.setAttribute('role','alert');h.append(n);r.append(h);
  const o={key:it.key,kind:it.kind,err,show(){}};
  const busy=()=>wait.has(it.key)||left[it.key];
  y.id=id+'y';y.hidden=true;
  const off=(d,...a)=>{r.classList.toggle('off',!!d);y.textContent=d||'';y.hidden=!d;a.forEach(x=>{x.disabled=!!d;d?x.setAttribute('aria-describedby',y.id):x.removeAttribute('aria-describedby')})};
  if(it.tv){h.append(v);r.append(el('p','i',it.tv))}
  else if(it.kind=='info'){const t=el('p','i');t.style.fontSize='16px';r.append(t);o.show=()=>t.textContent=info[it.key]||''}
  else if(it.kind=='toggle'){
    const i=el('input','sw');i.type='checkbox';i.setAttribute('role','switch');i.setAttribute('aria-labelledby',id);h.append(i);
    i.onchange=()=>{if(it.key=='webPanel'&&!i.checked){i.checked=true;
      ask('Switch the Web Panel off?','This page stops working. Only the Settings app on the TV can turn it on again.','Switch off',()=>set(it.key,0))}
      else set(it.key,i.checked?1:0)};
    o.show=()=>{const x=vals[it.key];if(!x||busy())return;i.checked=x[0];off(x[2],i)}}
  else if(it.kind=='choice'){
    const i=el('select','f');i.setAttribute('aria-labelledby',id);it.choices.forEach((k,j)=>{const p=el('option','',it.labels[j]);p.value=k;i.append(p)});
    c.append(i);r.append(c);i.onchange=()=>set(it.key,i.value);
    o.show=()=>{const x=vals[it.key];if(!x||busy())return;i.value=x[0];off(x[2],i)}}
  else if(it.kind=='ip'){
    const i=el('input','f'),b=el('button','b','Save');i.inputMode='decimal';i.autocomplete='off';i.setAttribute('aria-labelledby',id);c.append(i,b);r.append(c);
    let edit=false;i.oninput=()=>edit=true;b.onclick=()=>{edit=false;set(it.key,i.value.trim())};i.onkeydown=e=>{if(e.key=='Enter')b.click()};
    o.show=()=>{const x=vals[it.key];if(!x||edit||busy()||err.textContent)return;i.value=x[0];off(x[2],i,b)}}
  else if(it.kind=='text'){
    const i=el('input','f'),b=el('button','b','Save');i.maxLength=128;i.autocapitalize='off';i.spellcheck=false;i.autocomplete=it.secret?'new-password':'off';
    if(it.secret)i.type='password';i.setAttribute('aria-labelledby',id);c.append(i,b);r.append(c);
    let edit=false;i.oninput=()=>edit=true;b.onclick=()=>{edit=false;set(it.key,i.value)};i.onkeydown=e=>{if(e.key=='Enter')b.click()};
    o.show=()=>{const x=vals[it.key];if(!x||edit||busy()||err.textContent)return;i.value=x[0];i.placeholder=x[1];off(x[2],i,b)}}
  else if(it.kind=='number'){
    const wide=(it.max-it.min)/it.step>1000,i=el('input',wide?'f':''),a=el('button','b','\u2212'),b=el('button','b','+');let max=it.max,t=0;
    i.type=wide?'number':'range';i.min=it.min;i.max=max;i.step=it.step;i.setAttribute('aria-labelledby',id);
    a.setAttribute('aria-label','Lower '+it.title);b.setAttribute('aria-label','Raise '+it.title);
    h.append(v);c.append(a,i,b);r.append(c);
    const text=x=>x==0&&it.zero?it.zero:x.toFixed(it.dec)+(it.unit?' '+it.unit:'');
    const later=()=>{const x=+i.value;v.textContent=text(x);i.setAttribute('aria-valuetext',text(x));left[it.key]=1;clearTimeout(t);
      t=setTimeout(()=>{delete left[it.key];if(i.value!=='')set(it.key,+(+i.value).toFixed(it.dec))},300)};
    const by=d=>{let x=+i.value+d*it.step;if(it.gap&&x>0&&x<it.gap)x=d>0?it.gap:0;i.value=Math.min(max,Math.max(it.min,x)).toFixed(it.dec);later()};
    i.oninput=later;a.onclick=()=>by(-1);b.onclick=()=>by(1);
    o.show=()=>{const x=vals[it.key];if(!x||busy())return;max=x[3];i.max=max;i.value=x[0];v.textContent=x[1];i.setAttribute('aria-valuetext',x[1]);off(x[2],i,a,b)}}
  else if(it.kind=='action'){
    const b=el('button','b','Reset');h.append(b);b.onclick=()=>ask('Reset settings?','Every setting goes back to the value installed with the app, the WLED address too. The Web Panel and its PIN stay, the local API and MQTT are turned off.','Reset',()=>set(it.key,1))}
  r.append(y);
  if(it.help)r.append(el('p','i',it.help));
  r.append(err);rows.push(o);return r
}
function draw(){
  const p=menu[page],box=el('div','rows');rows=[];
  $('m').replaceChildren(el('h2','',p.title),el('p','dim',p.desc),box);
  p.items.forEach(it=>{if(!it.adv||adv)box.append(row(it))});
  if(p.items.some(it=>it.adv)){const d=el('div','adv'),l=el('label','','Show Advanced Settings'),i=el('input','sw');
    i.type='checkbox';i.setAttribute('role','switch');i.id='av';l.htmlFor='av';i.checked=adv;i.onchange=()=>{adv=i.checked;draw();$('av').focus()};d.append(l,i);box.before(d)}
  [...$('n').children].forEach((b,i)=>{if(i==page){b.setAttribute('aria-current','page');b.scrollIntoView({block:'nearest',inline:'nearest'})}else b.removeAttribute('aria-current')});
  rows.forEach(r=>r.show())
}
$('qn').onclick=()=>$('q').close();
$('stop').onclick=()=>set('_stopTests',1);
$('out').onclick=()=>fetch('/logout',{method:'POST',headers:{'X-Panel':'1'}}).finally(()=>location.reload());
(async()=>{
  try{menu=await get('/menu.json');take(await get('/values.json'))}catch(e){$('s').textContent='The TV does not answer. Reload the page to try again.';return}
  menu.forEach((p,i)=>{const b=el('button','',p.title);b.onclick=()=>{page=i;draw();scrollTo(0,0)};$('n').append(b)});
  draw();poll();setInterval(poll,2000);document.addEventListener('visibilitychange',poll)
})()
</script></body></html>";
    }
}
