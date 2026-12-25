using System;
using System.Linq;
using System.Net;
using System.Text;

namespace Refill
{
    // The page the phone opens when there is more than one file. One plain page: nothing is loaded from the internet, nothing is remembered.
    static class PhonePage
    {
        static string H(string s) => WebUtility.HtmlEncode(s ?? "");

        const string Style = @"
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
html{background:#000;color:#f4f4f5;font:16px/1.4 -apple-system,system-ui,'Segoe UI',Roboto,sans-serif;-webkit-text-size-adjust:100%}
body{margin:0 auto;max-width:720px;padding:24px 16px calc(112px + env(safe-area-inset-bottom))}
h1{font-size:26px;line-height:1.2;margin:0;font-weight:700;letter-spacing:-.02em}
p{margin:6px 0 0;color:#a1a1aa}
.grid{display:grid;grid-template-columns:repeat(3,1fr);gap:6px;margin-top:20px}
@media(min-width:560px){.grid{grid-template-columns:repeat(4,1fr)}}
.grid a{position:relative;aspect-ratio:1;border-radius:12px;overflow:hidden;background:#1c1c1f;display:flex;align-items:center;justify-content:center;color:#a1a1aa;text-decoration:none}
.grid img{width:100%;height:100%;object-fit:cover;display:block;-webkit-touch-callout:none}
.grid svg{position:absolute;left:8px;bottom:8px;width:24px;height:24px;filter:drop-shadow(0 1px 3px rgba(0,0,0,.7))}
.grid span{padding:10px;font-size:13px;overflow:hidden;overflow-wrap:anywhere;text-align:center;max-height:100%}
.list{margin-top:20px;border-radius:16px;background:#141416;overflow:hidden}
.list a,.up{display:flex;align-items:center;gap:12px;padding:12px 16px;min-height:60px;color:inherit;text-decoration:none}
.list a+a,.up+.up{border-top:1px solid #232326}
.list a:active,.grid a:active{opacity:.7}
.name{flex:1;min-width:0}
.name b{display:block;font-weight:500;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.name small{color:#a1a1aa;font-size:13px}
.ext{width:40px;height:40px;border-radius:10px;background:#232326;color:#d4d4d8;font-size:11px;font-weight:600;display:flex;align-items:center;justify-content:center;flex:none;overflow:hidden}
.bar{position:fixed;left:0;right:0;bottom:0;padding:12px 16px calc(12px + env(safe-area-inset-bottom));background:rgba(0,0,0,.86);-webkit-backdrop-filter:blur(14px);backdrop-filter:blur(14px);display:flex;justify-content:center;gap:10px}
.bar>*{flex:1;max-width:340px}
button,.btn{appearance:none;border:0;border-radius:999px;min-height:52px;padding:0 20px;font:600 17px/1 inherit;font-family:inherit;display:flex;align-items:center;justify-content:center;background:#26262a;color:#f4f4f5;text-decoration:none;cursor:pointer;width:100%}
.main{background:#f4f4f5;color:#09090b}
button:active,.btn:active{opacity:.75}
button:focus-visible,a:focus-visible{outline:2px solid #fff;outline-offset:2px}
button:disabled{opacity:.5}
#ups{margin-top:20px;border-radius:16px;background:#141416;overflow:hidden}
#ups:empty{display:none}
.line{height:4px;border-radius:2px;background:#2b2b2f;margin-top:8px;overflow:hidden}
.line i{display:block;height:100%;width:0;background:#f4f4f5;border-radius:2px}
.up button{width:auto;min-height:44px;font-size:15px;padding:0 16px}
#off{display:none;position:fixed;inset:0;background:#000;z-index:5;align-items:center;justify-content:center;text-align:center;padding:32px}
#off.on{display:flex}";

        static string Top(string title) => "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1,viewport-fit=cover\"><meta name=\"color-scheme\" content=\"dark\"><meta name=\"theme-color\" content=\"#000000\"><meta name=\"robots\" content=\"noindex\"><link rel=\"icon\" href=\"data:,\"><title>" + H(title) + "</title><style>" + Style + "</style></head><body>";

        public static string Note(string title, string text) => Top(title) + "<h1>" + H(title) + "</h1><p>" + H(text) + "</p></body></html>";

        public static string Html(PhoneServer s)
        {
            string go = "/" + s.Code + "/";
            var files = s.Files.Select((f, i) => (f, i, pic: f.Mime.StartsWith("image/") && f.Mime != "image/svg+xml", film: f.Mime.StartsWith("video/"))).ToList();
            var looks = files.Where(x => x.pic || x.film).ToList(); var rest = files.Where(x => !x.pic && !x.film).ToList();
            string Link(int i, string name) => go + "f/" + i + "/" + H(Uri.EscapeDataString(name));
            var b = new StringBuilder(Top("From your PC"));
            if (files.Count == 0) b.Append("<h1>Send to your PC</h1><p>Pick photos or files. They land in Downloads and on Refill's Shelf.</p>");
            else b.Append("<h1>").Append(files.Count).Append(" files</h1><p id=\"hint\">").Append(H(Fmt.Bytes(files.Sum(x => x.f.Size)))).Append(" from your PC</p>");
            if (looks.Count > 0)
            {
                b.Append("<div class=\"grid\">");
                foreach (var x in looks)
                    b.Append("<a href=\"").Append(Link(x.i, x.f.Name)).Append("\" aria-label=\"").Append(H(x.f.Name)).Append("\"><img loading=\"lazy\" alt=\"\" src=\"").Append(go).Append("t/").Append(x.i).Append("\" data-n=\"").Append(H(x.f.Name)).Append("\">")
                        .Append(x.film ? "<svg viewBox=\"0 0 24 24\" fill=\"#fff\" aria-hidden=\"true\"><path d=\"M7 4.8v14.4c0 .8.9 1.3 1.6.8l11-7.2c.6-.4.6-1.2 0-1.6l-11-7.2c-.7-.5-1.6 0-1.6.8z\"/></svg>" : "").Append("</a>");
                b.Append("</div>");
            }
            if (rest.Count > 0)
            {
                b.Append("<div class=\"list\">");
                foreach (var x in rest)
                {
                    string ext = System.IO.Path.GetExtension(x.f.Name).TrimStart('.').ToUpperInvariant();
                    b.Append("<a href=\"").Append(Link(x.i, x.f.Name)).Append("\"><span class=\"ext\">").Append(H(ext.Length == 0 || ext.Length > 5 ? "FILE" : ext)).Append("</span><span class=\"name\"><b>").Append(H(x.f.Name)).Append("</b><small>").Append(H(Fmt.Bytes(x.f.Size))).Append("</small></span></a>");
                }
                b.Append("</div>");
            }
            b.Append("<div id=\"ups\" aria-live=\"polite\"></div><input id=\"pick\" type=\"file\" multiple hidden><div class=\"bar\"><button id=\"send\"").Append(files.Count == 0 ? " class=\"main\"" : "").Append(">Send to PC</button>");
            if (files.Count > 0) b.Append("<button id=\"all\" class=\"main\">Save all</button>");
            b.Append("</div><div id=\"off\" role=\"alert\"><div><h1>Refill closed this</h1><p>On your PC, press Send to phone again and scan the new code.</p></div></div>");
            b.Append("<script>var go='").Append(go).Append("',links=[").Append(string.Join(",", files.Select(x => "'" + go + "f/" + x.i + "/" + Uri.EscapeDataString(x.f.Name).Replace("'", "%27") + "?d'"))).Append("],pics=").Append(looks.Any(x => x.pic) ? "true" : "false").Append(";").Append(Script).Append("</script></body></html>");
            return b.ToString();
        }

        const string Script = @"
var $=function(i){return document.getElementById(i)},ios=/iPhone|iPad|iPod/.test(navigator.userAgent)||(/Mac/.test(navigator.userAgent)&&navigator.maxTouchPoints>1),busy=0;
document.querySelectorAll('.grid img').forEach(function(m){m.onerror=function(){var s=document.createElement('span');s.textContent=m.dataset.n;m.replaceWith(s)};if(m.complete&&!m.naturalWidth)m.onerror()});
if(ios&&pics&&$('hint'))$('hint').textContent+='. Open a photo and hold it to save it to Photos.';
function get(u){var a=document.createElement('a');a.href=u;a.download='';document.body.appendChild(a);a.click();a.remove()}
if($('all'))$('all').onclick=function(){var b=this;b.disabled=true;
 if(ios){get(go+'z');b.textContent='Saving one zip';setTimeout(function(){b.disabled=false;b.textContent='Save all'},4000);return}
 var i=0;(function next(){if(i<links.length){b.textContent='Saving '+(i+1)+' of '+links.length;get(links[i++]);setTimeout(next,900)}else{b.textContent='Save all';b.disabled=false}})()};
$('send').onclick=function(){$('pick').click()};
var line=[];
$('pick').onchange=function(){Array.prototype.forEach.call(this.files,function(f){
 var r=document.createElement('div');r.className='up';r.innerHTML='<span class=""name""><b></b><small></small><div class=""line""><i></i></div></span>';
 r.querySelector('b').textContent=f.name;$('ups').appendChild(r);line.push([f,r])});this.value='';if($('ups').lastChild)$('ups').lastChild.scrollIntoView({block:'center'});work()};
function say(r,t){r.querySelector('small').textContent=t}
function work(){if(busy)return;var x=line.shift();if(!x)return;busy=1;var f=x[0],r=x[1],h=new XMLHttpRequest(),bar=r.querySelector('i'),l=r.querySelector('.line');
 r.querySelectorAll('button').forEach(function(b){b.remove()});l.style.display='';bar.style.width='0';say(r,'Sending');
 h.open('POST',go+'u');h.setRequestHeader('X-Refill','1');h.setRequestHeader('X-Name',encodeURIComponent(f.name));
 h.upload.onprogress=function(e){if(e.lengthComputable&&e.total){var p=Math.floor(e.loaded/e.total*100);bar.style.width=p+'%';say(r,p<100?'Sending, '+p+'%':'Saving on your PC')}};
 function end(ok,why){busy=0;l.style.display='none';if(ok)say(r,'On your PC');else{say(r,why);var b=document.createElement('button');b.textContent='Try again';b.onclick=function(){line.push([f,r]);work()};r.appendChild(b)}work()}
 h.onload=function(){end(h.status==200,h.responseText||'It did not arrive.')};
 h.onerror=function(){end(false,'It did not arrive. Check that Refill is still open.')};
 h.send(f)}
var miss=0;setInterval(function(){if(document.hidden||busy)return;fetch(go+'s',{cache:'no-store'}).then(function(r){miss=r.ok?0:miss+1},function(){miss++}).then(function(){$('off').classList.toggle('on',miss>1)})},3000);";
    }
}
