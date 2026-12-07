using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.Requests.News.Logic;
using System.Reflection;

using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.GachaContents.Logic;
using Puniemu.Src.Server.GameServer.Requests.YoKaiCircles.Logic;

namespace Puniemu.Src.Server.GameServer.Requests.DefaultHandler.Logic
{
    public class DefaultHandler
    {
        private const string SupportEndBannerPath = "/news-assets/32bit-support-end.png";
        private const string SupportEndBannerUrl = SupportEndBannerPath + "?v=1";
        private const string NewsBannerPath = "/news-assets/mini-event-bingo-oni.png";
        private const string NewsBannerUrl = NewsBannerPath + "?v=2";
        private const string MysteryWayBannerPath = "/news-assets/mystery-way-coins.png";
        private const string MysteryWayBannerUrl = MysteryWayBannerPath + "?v=1";
        private const string MysteryWayArticlePath = "/news/mystery-way-coins";
        private const string MysteryWayCoinDropsPath = "/news-assets/mystery-way-coin-drops.png";
        private const string MysteryWayFusionDropsPath = "/news-assets/mystery-way-fusion-drops.png";
        private static readonly HashSet<long> MysteryWayRewardItemIds =
        [
            20903, 20905, 20914,
            24001, 24002, 24003, 24004, 24005, 24006, 24007, 24008,
            24009, 24010, 24011, 24012, 24013, 24014, 24015, 24016,
            25007, 25008, 25009, 25010, 25037
        ];

        public static async Task HandleAsync(HttpContext ctx)
        {
            try
            {
                if (HttpMethods.IsGet(ctx.Request.Method)
                    && (ctx.Request.Path.Equals(NewsBannerPath, StringComparison.OrdinalIgnoreCase)
                        || ctx.Request.Path.Equals(SupportEndBannerPath, StringComparison.OrdinalIgnoreCase)
                        || ctx.Request.Path.Equals(MysteryWayBannerPath, StringComparison.OrdinalIgnoreCase)
                        || ctx.Request.Path.Equals(MysteryWayCoinDropsPath, StringComparison.OrdinalIgnoreCase)
                        || ctx.Request.Path.Equals(MysteryWayFusionDropsPath, StringComparison.OrdinalIgnoreCase)))
                {
                    if (ctx.Request.Path.Equals(SupportEndBannerPath, StringComparison.OrdinalIgnoreCase))
                        await SendSupportEndNewsBannerAsync(ctx);
                    else if (ctx.Request.Path.Equals(MysteryWayBannerPath, StringComparison.OrdinalIgnoreCase))
                        await SendMysteryWayNewsBannerAsync(ctx);
                    else if (ctx.Request.Path.Equals(MysteryWayCoinDropsPath, StringComparison.OrdinalIgnoreCase))
                        await SendMysteryWayCoinDropsAsync(ctx);
                    else if (ctx.Request.Path.Equals(MysteryWayFusionDropsPath, StringComparison.OrdinalIgnoreCase))
                        await SendMysteryWayFusionDropsAsync(ctx);
                    else
                        await SendNewsBannerAsync(ctx);
                    return;
                }

                if (HttpMethods.IsGet(ctx.Request.Method)
                    && ctx.Request.Path.Equals(MysteryWayArticlePath, StringComparison.OrdinalIgnoreCase))
                {
                    await SendMysteryWayArticleAsync(ctx);
                    return;
                }

                if (GachaContentsHandler.CanHandle(ctx))
                {
                    await GachaContentsHandler.HandleAsync(ctx);
                    return;
                }

                if (YoKaiCirclesHandler.CanHandle(ctx))
                {
                    await YoKaiCirclesHandler.HandlePageAsync(ctx);
                    return;
                }

                if (HttpMethods.IsGet(ctx.Request.Method) && IsNewsWebView(ctx))
                {
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.Headers.CacheControl = "no-store";
                    await ctx.Response.WriteAsync(BuildNewsHtml(ctx));
                    return;
                }

                var acceptsHtml = ctx.Request.Headers.Accept.ToString()
                    .Contains("text/html", StringComparison.OrdinalIgnoreCase);
                var isWebDocument = ctx.Request.Headers["Sec-Fetch-Dest"].ToString()
                    .Equals("document", StringComparison.OrdinalIgnoreCase);

                if (HttpMethods.IsGet(ctx.Request.Method) && (acceptsHtml || isWebDocument))
                {
                    // Other unimplemented WebViews must remain normal HTML pages.
                    // Returning the encrypted API error here would display encoded garbage.
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.Headers.CacheControl = "no-store";
                    await ctx.Response.WriteAsync("<!doctype html><html><body></body></html>");
                    return;
                }

                var path = ctx.Request.Path;
                var formattedMsg = $"Unimplemented request:\n{path}";
                var msgStruct = new MsgBoxResponse(formattedMsg, DataManager.Logic.DataManager.ServerName!);
                var msgJson = JsonConvert.SerializeObject(msgStruct);
                var encrypted = NHNCrypt.Logic.NHNCrypt.EncryptResponse(msgJson);
                ctx.Response.Headers.ContentType = "application/json";
                await ctx.Response.WriteAsync(encrypted);
            }
            catch
            {
                ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await ctx.Response.WriteAsync("Internal server error");
            }
        }

        private static bool IsNewsWebView(HttpContext ctx)
        {
            if (!ctx.Request.Query.TryGetValue("webviewId", out var values))
                return false;

            return values.Any(value =>
                value.Equals("NOTICE", StringComparison.OrdinalIgnoreCase)
                || value.Equals("NEWS", StringComparison.OrdinalIgnoreCase));
        }

        private static string BuildNewsHtml(HttpContext ctx) => $$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1">
              <style>
                *{box-sizing:border-box}
                html,body{margin:0;padding:0;background:transparent}
                body{padding:14px 12px 28px;font-family:"Arial Rounded MT Bold","Trebuchet MS",Arial,sans-serif}
                .banner-link{display:block;text-decoration:none;-webkit-tap-highlight-color:transparent}
                .banner{display:block;width:100%;height:auto;
                  border-radius:13px;box-shadow:0 3px 0 rgba(20,70,105,.35)}
                .banner-link+.banner,.banner-link+.banner-link,.banner+.banner-link{margin-top:10px}
              </style>
            </head>
            <body>
              <img class="banner" src="{{SupportEndBannerUrl}}" alt="End of support for 32-bit — October 22. New version on Discord. Link your account.">
              <a class="banner-link" href="{{HalloweenNewsHandler.ArticlePath}}">
                <img class="banner" src="{{HalloweenNewsHandler.BannerUrl}}" alt="Halloween Hour — October 14 to November 11">
              </a>
              <a class="banner-link" href="{{BefriendBossNewsHandler.ArticlePath}}">
                <img class="banner" src="{{BefriendBossNewsHandler.BannerUrl}}" alt="Befriend-a-Boss Event">
              </a>
              <a class="banner-link" href="{{MysteryWayArticlePath}}">
                <img class="banner" src="{{MysteryWayBannerUrl}}" alt="Mystery Way coin event">
              </a>
              <img class="banner" src="{{NewsBannerUrl}}" alt="Mini-event Bingo-kai — Gloire au Sinistre et au Sombre">
            </body>
            </html>
            """;

        private static string BuildMysteryWayArticleHtml() => $$$"""
            <!doctype html>
            <html lang="fr">
            <head>
              <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1">
              <style>
                :root{--blue:#1269bd;--deep:#073d78;--cyan:#72d9ff;--gold:#ffd44d;--ink:#17334d}
                *{box-sizing:border-box}
                html,body{margin:0;min-height:100%;font-family:"Arial Rounded MT Bold","Trebuchet MS",Arial,sans-serif;color:var(--ink)}
                body{background:
                  radial-gradient(circle at 12px 12px,rgba(255,255,255,.55) 0 5px,transparent 6px) 0 0/34px 34px,
                  linear-gradient(180deg,#dff7ff 0,#bceaff 45%,#eefbff 100%);padding:12px}
                .page{max-width:720px;margin:0 auto;padding-bottom:24px}
                .back{display:inline-flex;align-items:center;gap:7px;margin:2px 0 10px;padding:8px 13px;border-radius:999px;
                  background:#fff;color:var(--deep);font-weight:900;text-decoration:none;border:2px solid #7acbf1;box-shadow:0 3px 0 #3a9dca}
                .event-period{margin:1px 0 12px;text-align:center;color:#e21b1b;font-size:17px;font-weight:900;line-height:1.25}
                .hero{position:relative;overflow:hidden;text-align:center;padding:18px 14px 10px;border:3px solid #fff;border-radius:22px;
                  background:linear-gradient(145deg,#134eae 0%,#187acb 52%,#49c8ed 100%);box-shadow:0 6px 0 rgba(7,61,120,.35)}
                .hero:before,.hero:after{content:"";position:absolute;border-radius:50%;background:rgba(255,255,255,.12)}
                .hero:before{width:170px;height:170px;right:-70px;top:-75px}.hero:after{width:115px;height:115px;left:-45px;bottom:-55px}
                .event-tag{display:inline-block;position:relative;padding:5px 12px;border-radius:999px;background:var(--gold);color:#723b00;
                  font-size:12px;font-weight:900;text-transform:uppercase;letter-spacing:.5px;box-shadow:0 3px 0 #d99400}
                h1{position:relative;margin:12px 0 5px;color:#fff;font-size:clamp(27px,7vw,43px);line-height:.96;
                  text-shadow:0 4px 0 var(--deep),2px 0 0 var(--deep),-2px 0 0 var(--deep)}
                .lead{position:relative;margin:10px auto 4px;max-width:590px;color:#fff;font-size:15px;line-height:1.45;font-weight:700}
                .coin-art{position:relative;width:min(100%,390px);aspect-ratio:304/178;margin:10px auto 0;overflow:hidden}
                .coin-art img{display:block;width:100%;height:auto;margin:0;filter:drop-shadow(0 5px 3px rgba(0,0,0,.25))}
                .coin-caption{position:relative;margin:4px auto 0;max-width:520px;color:#fff;font-size:16px;line-height:1.25;font-weight:900;
                  text-shadow:0 2px 0 var(--deep),1px 0 0 var(--deep),-1px 0 0 var(--deep)}
                .card{margin-top:14px;padding:16px;border:3px solid #fff;border-radius:20px;background:rgba(255,255,255,.94);
                  box-shadow:0 5px 0 rgba(40,120,165,.28)}
                h2{margin:0 0 8px;color:var(--deep);font-size:22px;text-align:center}
                .intro{margin:0;text-align:center;line-height:1.5;font-size:14px}
                .reward-groups{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:10px;margin-top:13px}
                .reward-group{overflow:hidden;border:2px solid #59b8df;border-radius:13px;background:#ccefff;box-shadow:0 2px 0 #318db6}
                .reward-group.wide{grid-column:1/-1}
                .reward-heading{padding:7px 8px;text-align:center;color:#083f6b;background:#78d0ef;border-bottom:2px solid #59b8df;font-size:13px;font-weight:900}
                .reward-row{display:flex;align-items:center;min-height:49px;padding:4px 9px;border-bottom:1px solid rgba(40,139,181,.3);background:rgba(255,255,255,.2)}
                .reward-row:last-child{border-bottom:0}
                .reward-row img{display:block;flex:0 0 42px;width:42px;height:42px;margin-right:9px;object-fit:contain;filter:drop-shadow(0 1px 1px rgba(0,0,0,.18))}
                .reward-row span{color:#122f42;font-size:14px;font-weight:900;line-height:1.15}
                .fusion{background:linear-gradient(180deg,rgba(255,255,255,.97),#effcff)}
                .fusion-illustration{display:block;width:min(100%,340px);height:auto;margin:12px auto 2px;filter:drop-shadow(0 4px 3px rgba(0,0,0,.2))}
                .footer{margin-top:14px;padding:12px;text-align:center;color:#276181;font-size:11px;font-weight:700}
                @media(max-width:430px){.card{padding:13px}.reward-groups{grid-template-columns:1fr}.reward-group.wide{grid-column:auto}}
              </style>
            </head>
            <body>
              <main class="page">
                <a class="back" href="/web/viewpage.nhn/?webviewId=NOTICE">&#8249; Back to News</a>
                <p class="event-period">From August 10 to August 30</p>

                <section class="hero">
                  <span class="event-tag">Limited-edition map</span>
                  <h1>The Treasures of<br>Mystery Way</h1>
                  <p class="lead">Blingos awaits at the end of each section. Win the battle for a chance to earn a rare coin!</p>
                  <div class="coin-art"><img src="{{{MysteryWayCoinDropsPath}}}?v=1" alt="Coins that can be earned from Blingos"></div>
                  <p class="coin-caption">Win the battle for a chance to earn a coin!</p>
                </section>

                <section class="card">
                  <h2>Here is the list of rewards:</h2>
                  <div class="reward-groups">
                    <div class="reward-group">
                      <div class="reward-heading">Standard Coins</div>
                      <div class="reward-row"><img src="/news-assets/items/24001?v=1" alt=""><span>Red Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24002?v=1" alt=""><span>Yellow Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24003?v=1" alt=""><span>Orange Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24004?v=1" alt=""><span>Pink Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24005?v=1" alt=""><span>Green Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24006?v=1" alt=""><span>Blue Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24007?v=1" alt=""><span>Purple Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24008?v=1" alt=""><span>Light-Blue Coin</span></div>
                    </div>
                    <div class="reward-group">
                      <div class="reward-heading">G Coins</div>
                      <div class="reward-row"><img src="/news-assets/items/24009?v=1" alt=""><span>Red Coin G</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24010?v=1" alt=""><span>Yellow Coin G</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24011?v=1" alt=""><span>Orange Coin G</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24012?v=1" alt=""><span>Pink Coin G</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24013?v=1" alt=""><span>Green Coin G</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24014?v=1" alt=""><span>Blue Coin G</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24015?v=1" alt=""><span>Purple Coin G</span></div>
                      <div class="reward-row"><img src="/news-assets/items/24016?v=1" alt=""><span>Light Blue Coin G</span></div>
                    </div>
                    <div class="reward-group wide">
                      <div class="reward-heading">Rare Coins</div>
                      <div class="reward-row"><img src="/news-assets/items/25010?v=1" alt=""><span>1-Star Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/25009?v=1" alt=""><span>Mystery Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/25037?v=1" alt=""><span>Cheerful Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/25007?v=1" alt=""><span>Five-Star Coin</span></div>
                      <div class="reward-row"><img src="/news-assets/items/25008?v=1" alt=""><span>Special Coin</span></div>
                    </div>
                  </div>
                </section>

                <section class="card fusion">
                  <h2>Explore the hidden stages too</h2>
                  <p class="intro">Secret Yo-kai can drop valuable items required for certain fusions.</p>
                  <img class="fusion-illustration" src="{{{MysteryWayFusionDropsPath}}}?v=1" alt="Fusion items from hidden stages">
                  <div class="reward-group">
                    <div class="reward-heading">Fusion Items</div>
                    <div class="reward-row"><img src="/news-assets/items/20903?v=1" alt=""><span>General's Soul</span></div>
                    <div class="reward-row"><img src="/news-assets/items/20905?v=1" alt=""><span>GHz Orb</span></div>
                    <div class="reward-row"><img src="/news-assets/items/20914?v=1" alt=""><span>Shard of Evil</span></div>
                  </div>
                </section>

                <div class="footer">Good luck on Mystery Way!</div>
              </main>
            </body>
            </html>
            """;

        public static async Task SendMysteryWayArticleAsync(HttpContext ctx)
        {
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store";
            await ctx.Response.WriteAsync(BuildMysteryWayArticleHtml());
        }

        public static async Task SendSupportEndNewsBannerAsync(HttpContext ctx)
        {
            await SendEmbeddedNewsBannerAsync(ctx, "news_32bit_support_end.png");
        }

        public static async Task SendNewsBannerAsync(HttpContext ctx)
        {
            await SendEmbeddedNewsBannerAsync(ctx, "mini_event_bingo_oni.png");
        }

        public static async Task SendMysteryWayNewsBannerAsync(HttpContext ctx)
        {
            await SendEmbeddedNewsBannerAsync(ctx, "mystery_way_coins.png");
        }

        public static async Task SendMysteryWayCoinDropsAsync(HttpContext ctx)
        {
            await SendEmbeddedNewsBannerAsync(ctx, "mystery_way_coin_drops.png");
        }

        public static async Task SendMysteryWayFusionDropsAsync(HttpContext ctx)
        {
            await SendEmbeddedNewsBannerAsync(ctx, "mystery_way_fusion_drops.png");
        }

        public static async Task SendMysteryWayRewardIconAsync(HttpContext ctx, long itemId)
        {
            if (!MysteryWayRewardItemIds.Contains(itemId))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await SendEmbeddedNewsBannerAsync(ctx, $"item_{itemId}.png");
        }

        private static async Task SendEmbeddedNewsBannerAsync(HttpContext ctx, string fileName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = $"{assembly.GetName().Name}.Resources.News.{fileName}";
            await using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            ctx.Response.ContentType = "image/png";
            ctx.Response.ContentLength = stream.Length;
            ctx.Response.Headers.CacheControl = "public,max-age=3600";
            await stream.CopyToAsync(ctx.Response.Body);
        }
    }
}
