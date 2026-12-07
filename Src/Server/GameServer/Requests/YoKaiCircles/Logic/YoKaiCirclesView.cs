using System.Net;
using System.Text.Json;
using System.Collections.Concurrent;

namespace Puniemu.Src.Server.GameServer.Requests.YoKaiCircles.Logic;

/// <summary>Presentation only. The handler authorizes and persists every reward.</summary>
public static class YoKaiCirclesView
{
    public sealed record CircleMember(long Id, string Name, string Position, int TribeId = 0);
    public sealed record CircleDefinition(string Id, string Name, long RewardYoukaiId,
        string RewardName, CircleMember[] Members, string? RewardArtworkResource = null);
    private static readonly Lazy<JsonDocument> Artwork = new(() =>
    {
        using var source = typeof(YoKaiCirclesView).Assembly.GetManifestResourceStream("YoKaiCircles.art.json")
            ?? throw new InvalidOperationException("Missing original Circles artwork.");
        return JsonDocument.Parse(source);
    });
    private static string H(string value) => WebUtility.HtmlEncode(value);
    private static readonly ConcurrentDictionary<string, string> EmbeddedPngs = new();
    private static string PngUrl(string resource) => EmbeddedPngs.GetOrAdd(resource, key =>
    {
        using var stream = typeof(YoKaiCirclesView).Assembly.GetManifestResourceStream(key)
            ?? throw new InvalidOperationException("Missing Circles artwork: " + key);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return "data:image/png;base64," + Convert.ToBase64String(bytes.ToArray());
    });
    private static string Url(string account, int index) =>
        "/yo-kai-circles?accountRef=" + Uri.EscapeDataString(account) + "&circle=" + index;
    private static string Tribe(CircleMember member)
    {
        var art = Artwork.Value.RootElement;
        string? kind = member.TribeId != 0 ? member.TribeId.ToString() :
            art.GetProperty("kinds").TryGetProperty(member.Id.ToString(), out var value) ? value.ToString() : null;
        if (kind == null) return "";
        string url;
        if (art.GetProperty("tribes").TryGetProperty(kind, out var texture))
            url = art.GetProperty("images").GetProperty(texture.GetString()!).GetString()!;
        else if (kind is "1" or "8")
            url = PngUrl($"YoKaiCircles.tribe.{kind}.png");
        else return "";
        return "<img alt=\"\" src=\"" + H(url) + "\">";
    }
    public static string Render(IReadOnlyList<CircleDefinition> circles, string account,
        IReadOnlySet<long> owned, IReadOnlySet<string> claimedIds, int index, bool celebrate)
    {
        index = Math.Clamp(index, 0, circles.Count - 1);
        var circle = circles[index];
        var rewardUrl = circle.RewardArtworkResource == null
            ? "/gacha-content/icon/" + circle.RewardYoukaiId
            : PngUrl(circle.RewardArtworkResource);
        var count = circle.Members.Count(m => owned.Contains(m.Id));
        var complete = count == circle.Members.Length;
        var claimed = claimedIds.Contains(circle.Id);
        var members = string.Join("", circle.Members.Select((m, i) => $$"""
            <div class="member {{(owned.Contains(m.Id) ? "owned" : "missing")}} slot-{{i}}">
              <span class="tribe">{{Tribe(m)}}</span><span class="name">{{H(m.Name)}}</span>
              <span class="sr-only">{{(owned.Contains(m.Id) ? "Befriended" : "Not befriended")}}</span>
            </div>
            """));
        var action = !complete || claimed
            ? $"<button class=\"redeem\" disabled>{(claimed ? "Redeemed" : "Redeem")}</button>"
            : $$"""
              <form method="post" action="/yo-kai-circles/claim" onsubmit="this.querySelector('button').disabled=true">
                <input type="hidden" name="accountRef" value="{{H(account)}}"><input type="hidden" name="circle" value="{{index}}">
                <button class="redeem" type="submit">Redeem</button>
              </form>
              """;
        var pages = string.Join("", circles.Select((c, i) =>
            $"<a href=\"{H(Url(account, i))}\" aria-label=\"{H(c.Name)}\" {(i == index ? "aria-current=\"page\"" : "")}>{i + 1}</a>"));
        var celebration = celebrate && claimed ? $$"""
            <section class="release" aria-label="Circle reward unlocked">
              <div class="release-seal" aria-hidden="true"></div>
              <canvas id="release" width="640" height="1136" aria-hidden="true"></canvas>
              <div id="release-result"><img class="reward-portrait" src="{{H(rewardUrl)}}" alt="{{H(circle.RewardName)}}"><h2>{{H(circle.RewardName)}}</h2><p>joined you!</p>
                <a class="redeem" href="{{H(Url(account, index))}}">OK</a></div>
            </section>
            <script id="legend-art" type="application/json">{{Artwork.Value.RootElement.GetRawText()}}</script>
            <script>const rewardUrl={{JsonSerializer.Serialize(rewardUrl)}};{{ReleaseScript}}</script>
            """ : "";
        return $$"""
            <!doctype html><html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <meta name="referrer" content="origin"><title>Yo-kai Circles</title>
            <style>{{Styles}}</style></head><body style="background:#73bbe9 url('{{Artwork.Value.RootElement.GetProperty("background").GetString()}}') center top / 102.564103% auto no-repeat">
              <main class="app">
                <header><h1>Yo-kai Circles</h1></header>
                <section class="circle" aria-labelledby="circle-title">
                  <div class="title-strip">
                    <a href="{{H(Url(account, (index + circles.Count - 1) % circles.Count))}}" aria-label="Previous circle">‹</a>
                    <h2 id="circle-title">{{H(circle.Name)}}</h2>
                    <a href="{{H(Url(account, (index + 1) % circles.Count))}}" aria-label="Next circle">›</a>
                  </div>
                  <div class="board members-{{circle.Members.Length}}"><div class="ring" aria-hidden="true"></div>{{members}}</div>
                </section>
                <div class="status">{{count}} / {{circle.Members.Length}} befriended</div>
                <nav aria-label="Choose a circle">{{pages}}</nav>
                <div class="action">
                  <div class="reward-preview"><img class="reward-portrait" src="{{H(rewardUrl)}}" alt="{{H(circle.RewardName)}}">
                    <div><span class="reward-label">Reward</span><strong>{{H(circle.RewardName)}}</strong></div>
                  </div>{{action}}
                </div>
              </main>{{celebration}}
            </body></html>
            """;
    }
    // Original release-effect textures and keyframes, adapted to the Circles
    // page. This visual player never invokes the legend reward protocol.
    private const string ReleaseScript = """
        (()=>{
          const art=JSON.parse(document.getElementById('legend-art').textContent), seq=art.animation;
          const canvas=document.getElementById('release'),ctx=canvas.getContext('2d'),imgs={};
          const sources={...art.images,'$reward':rewardUrl},result=document.getElementById('release-result');
          function finish(){result.hidden=false;result.querySelector('a').focus();}
          Promise.all(Object.entries(sources).map(([key,url])=>new Promise(resolve=>{
            const img=new Image();img.onload=()=>{imgs[key]=img;resolve();};img.onerror=resolve;img.src=url;
          }))).then(()=>{
            if(!imgs.$reward){finish();return;}
            const silhouette=document.createElement('canvas');silhouette.width=imgs.$reward.width;silhouette.height=imgs.$reward.height;
            const tint=silhouette.getContext('2d');tint.drawImage(imgs.$reward,0,0);tint.globalCompositeOperation='source-in';tint.fillStyle='#000';tint.fillRect(0,0,silhouette.width,silhouette.height);
            result.hidden=true;
            let begin;
            function sample(frames,time){
              let a=frames[0],b=a;
              for(let i=1;i<frames.length;i++){b=frames[i];if(b[0]>time)break;a=b;}
              const t=b[0]>a[0]&&a[3]&&b[3]?Math.min(1,(time-a[0])/(b[0]-a[0])):0;
              return a.map((v,i)=>i>0&&i<13?v+(b[i]-v)*t:v);
            }
            function draw(now){
              if(begin===undefined)begin=now;
              const frame=Math.min(150,79+Math.max(0,now-begin-600)*seq.fps/1000);
              ctx.clearRect(0,0,640,1136);
              for(const layer of [...seq.layers].reverse()){
                let img=imgs[layer.texture];if(!img)continue;
                const f=sample(layer.frames,frame);if(!f[3]||!f[4]||!f[9])continue;
                if(layer.texture==='$reward'&&layer.name.endsWith('_1'))img=silhouette;
                ctx.save();ctx.globalAlpha=f[9]/255;ctx.globalCompositeOperation=f[13]===1&&layer.texture!=='$reward'?'lighter':'source-over';
                ctx.transform(Math.cos(f[6])*f[3],Math.sin(f[6])*f[3],-Math.sin(f[5])*f[4],Math.cos(f[5])*f[4],f[1],f[2]);
                const scale=layer.texture==='$reward'?300/img.width:1;
                ctx.drawImage(img,-img.width*scale*f[7],-img.height*scale*f[8],img.width*scale,img.height*scale);ctx.restore();
              }
              if(frame<150)requestAnimationFrame(draw);else finish();
            }
            if(matchMedia('(prefers-reduced-motion: reduce)').matches){begin=performance.now()-5000;draw(performance.now());}
            else requestAnimationFrame(draw);
          }).catch(finish);
        })();
        """;
    private const string Styles = """
        :root{font-family:'Arial Rounded MT Bold','Trebuchet MS',Arial,sans-serif;color:#191d2b;font-synthesis:none}
        *{box-sizing:border-box}html,body{margin:0;min-height:100%;height:100%}body{background:linear-gradient(#8980c5,#73bbe9);overflow-x:hidden;overflow-y:auto}button,a{-webkit-tap-highlight-color:transparent;font:inherit}a{color:inherit;text-decoration:none}a:focus-visible,button:focus-visible{outline:3px solid #273773;outline-offset:2px}
        .app{height:100%;min-height:580px;display:flex;flex-direction:column;margin:auto;max-width:760px;background:none}
        header{padding:9px 14px 7px}h1{font-size:22px;color:#fff;margin:0;text-shadow:0 2px #424c80}h2{margin:0;font-size:19px;line-height:1.15;font-weight:bold}
        .circle{margin:0 4px;flex:1 0 230px;min-height:230px;display:flex;flex-direction:column;border:2px solid #464475;box-shadow:inset 0 0 0 2px #ddd6fc55;background:#a6b8e41a}
        .title-strip{height:42px;flex-shrink:0;display:flex;align-items:center;justify-content:space-between;gap:4px;background:linear-gradient(90deg,#c7bbdce6,#efeff4f0 30%,#efeff4f0 70%,#c7bbdce6);text-align:center;border-bottom:2px solid #a0a5d3}
        .title-strip a{height:100%;width:42px;font-size:30px;font-weight:bold;display:grid;place-items:center;background:radial-gradient(#745baf66 1.6px,transparent 2px) 0 0/6px 6px}
        .board{position:relative;flex:1;min-height:180px;max-height:500px;margin:auto 0}.ring{position:absolute;width:53%;aspect-ratio:1;max-height:90%;border:5px solid #b8ffff;border-radius:50%;left:50%;top:50%;transform:translate(-50%,-50%);box-shadow:0 0 10px 5px #8dfff5aa,inset 0 0 10px 3px #98fff3aa;background:#76bee51c}
        .member{position:absolute;width:45%;height:38px;border-radius:24px;display:flex;align-items:center;background:linear-gradient(90deg,#eef3f3e6,#f1f0f2d9);font-weight:bold;font-size:15px;z-index:1;padding:0 5px 0 36px}.member.owned{background:linear-gradient(90deg,#f6fbb4,#e5ef9cd9)}.tribe{position:absolute;left:-3px;top:50%;transform:translateY(-50%);width:37px;height:37px;border-radius:50%;background:#ae84d8;border:2px solid #7970ad;display:grid;place-items:center}.tribe img{max-width:91%;max-height:91%;object-fit:contain}.owned .tribe{background:#f2d36b;border-color:#c6a557}.name{flex:1;text-align:center;line-height:1.05}.slot-0{left:7%;top:12%}.slot-1{right:2%;top:40%}.slot-2{left:2%;top:70%}.members-4 .slot-0{left:7%;top:12%}.members-4 .slot-1{right:2%;top:35%}.members-4 .slot-2{left:2%;top:58%}.members-4 .slot-3{right:7%;top:81%}
        .status{text-align:center;font-size:15px;font-weight:bold;padding:12px 0 2px;color:#fff;text-shadow:0 1px 2px #51517f}nav{display:flex;gap:14px;justify-content:center;padding:8px 0}nav a{width:28px;height:28px;display:grid;place-items:center;border-radius:50%;background:#dde8f3;border:2px solid #eee;font-size:14px;font-weight:bold}nav a[aria-current]{background:#ffe264;border-color:#faf6bd;box-shadow:0 0 7px #ffff8c}
        .action{padding:6px 15% 18px;flex-shrink:0}.reward-preview{display:flex;align-items:center;justify-content:center;margin-bottom:9px;color:#191d2b;background:#eff8ffde;border:2px solid #8380b4;border-radius:12px;padding:4px 8px;min-height:64px}.reward-portrait{display:block;width:56px;height:56px;object-fit:contain}.reward-preview .reward-portrait{margin-right:10px}.reward-preview strong,.reward-label{display:block}.reward-label{font-size:12px;margin-bottom:3px}.reward-preview strong{font-size:16px;line-height:1.1}.redeem{display:block;width:100%;border:2px solid #837140;border-radius:14px;background:linear-gradient(#fff5c0 0%,#ffdf60 55%,#ffd34b);box-shadow:inset 0 0 0 3px #fff4b0,0 3px #736344;color:#000;font-weight:bold;font-size:23px;text-align:center;padding:11px 8px;cursor:pointer}.redeem:disabled{opacity:.52;cursor:default}.sr-only{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0,0,0,0)}
        .release{position:fixed;top:0;right:0;bottom:0;left:0;background:radial-gradient(ellipse at 50% 45%,#bba7ed,#5564ac);z-index:10;overflow:auto}.release canvas{width:100%;height:100%;object-fit:cover}.release-seal{position:absolute;left:25%;top:26%;width:50%;aspect-ratio:1;border:7px solid #c4ffff;border-radius:50%;box-shadow:0 0 25px #aaffee,inset 0 0 25px #aaffee;animation:unlock-seal .8s ease-in forwards}.release #release-result{position:absolute;left:10%;right:10%;bottom:6%;text-align:center;color:white;text-shadow:0 2px 2px #273159}.release #release-result .reward-portrait{margin:0 auto 8px}.release h2{font-size:30px}.release p{font-size:20px;margin:8px 0 18px}.release .redeem{text-shadow:none}@keyframes unlock-seal{0%{transform:scale(1);opacity:1}70%{transform:scale(.12);opacity:1}100%{transform:scale(1.6);opacity:0}}@media(prefers-reduced-motion:reduce){.release-seal{display:none}}
        @media(max-width:350px){.member{font-size:12px;height:33px;padding-left:30px}.tribe{width:33px;height:33px}h2{font-size:16px}}@media(min-width:540px){header{padding:16px 22px}h1{font-size:32px}.title-strip{height:60px}h2{font-size:28px}.member{height:55px;font-size:22px;padding-left:53px}.tribe{width:55px;height:55px}.status{font-size:21px}.redeem{font-size:30px;padding:17px}}@media(max-height:510px){header{padding:5px 12px}h1{font-size:18px}.title-strip{height:35px}.status{padding-top:6px;font-size:13px}nav{padding:5px}.action{padding-bottom:10px}.redeem{font-size:20px;padding:8px}}
        """;
}
