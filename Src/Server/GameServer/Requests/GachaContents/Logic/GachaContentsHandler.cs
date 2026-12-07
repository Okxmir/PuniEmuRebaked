using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.Requests.ExecuteGacha.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.ExecuteGacha.Logic;

namespace Puniemu.Src.Server.GameServer.Requests.GachaContents.Logic;

public static class GachaContentsHandler
{
    private const int OniBingoGachaId = 500055;
    private const int MysteryCroissantGachaId = 9117;

    private sealed record YoukaiDisplay(long Id, string Name, int Rank, int Tribe);
    private sealed record YoukaiCard(YoukaiDisplay Youkai, double Chance);
    private sealed record ItemDisplay(long Id, string Name, string IconName);
    private sealed record CoinDisplay(int GachaId, long ItemId, string Name);

    private static readonly ConcurrentDictionary<long, byte[]> IconBytesCache = new();
    private static readonly ConcurrentDictionary<long, byte[]> ItemIconBytesCache = new();
    private static readonly ConcurrentDictionary<int, string> TribeIconPathCache = new();
    private static readonly IReadOnlyDictionary<string, string> SectionHeaderResources =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ss"] = "Puniemu.Resources.GachaContents.rank_ss.png",
            ["s"] = "Puniemu.Resources.GachaContents.rank_s.png",
            ["a"] = "Puniemu.Resources.GachaContents.rank_a.png",
            ["b"] = "Puniemu.Resources.GachaContents.rank_b.png",
            ["c"] = "Puniemu.Resources.GachaContents.rank_c.png",
            ["d"] = "Puniemu.Resources.GachaContents.rank_d.png",
            ["e"] = "Puniemu.Resources.GachaContents.rank_e.png",
            ["items"] = "Puniemu.Resources.GachaContents.items.png"
        };
    private static readonly Lazy<Dictionary<long, YoukaiDisplay>> YoukaiCache = new(LoadYoukai);
    private static readonly Lazy<Dictionary<long, ItemDisplay>> ItemCache = new(LoadItems);
    private static readonly IReadOnlyDictionary<long, long> IconFallbackIds =
        new Dictionary<long, long>
        {
            [2157000] = 2158000, // Walkappa -> Appak (portrait absent from downloads)
            [2190010] = 2190020, // Legacy malformed ID -> Bruff
            [4152900] = 2152900  // Legacy malformed ID -> Jibanyan S
        };

    public static bool CanHandle(HttpContext ctx)
    {
        if (!HttpMethods.IsGet(ctx.Request.Method))
            return false;

        var target = $"{ctx.Request.Path}{ctx.Request.QueryString}";
        var isCrankContentsWebView = IsGachaContentsWebView(ctx);

        // Do not treat every HTML/WebView request as a gacha page: the News
        // WebView uses the same host and was therefore displaying this list.
        // The client identifies Crank-a-kai Contents with webviewId=GASHA,
        // while the separate News screen uses webviewId=NOTICE.
        return target.Contains("gacha", StringComparison.OrdinalIgnoreCase)
            || target.Contains("crank", StringComparison.OrdinalIgnoreCase)
            || isCrankContentsWebView
            || IsOniContentsPath(ctx);
    }

    private static bool IsWebView(HttpContext ctx, string expectedWebViewId)
    {
        return ctx.Request.Query.TryGetValue("webviewId", out var values)
            && values.Any(value => value.Equals(
                expectedWebViewId,
                StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsGachaContentsWebView(HttpContext ctx)
    {
        return IsWebView(ctx, "GASHA")
            || IsWebView(ctx, "GAHSAUSA")
            || IsWebView(ctx, "GAHSACOLLABO")
            || IsOniEventWebView(ctx);
    }

    private static bool IsOniEventWebView(HttpContext ctx)
    {
        // These GAHSA spellings are intentional: they are the identifiers
        // hard-coded by the original Wib Wob client.
        return IsWebView(ctx, "GAHSACOLLABO")
            || IsWebView(ctx, "GAHSA_EVENT")
            || IsWebView(ctx, "GAHSAUSA_EVENT")
            || IsWebView(ctx, "GAHSACOLLABO_EVENT")
            || IsWebView(ctx, "GASHA_EVENT");
    }

    public static async Task HandleAsync(HttpContext ctx)
    {
        GachaPoolManager.EnsureLoaded();

        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";

        if (IsCoinCatalogPath(ctx))
        {
            await ctx.Response.WriteAsync(BuildCoinCatalogHtml());
            return;
        }

        var isOniContentsPath = IsOniContentsPath(ctx);
        var gachaId = isOniContentsPath ? OniBingoGachaId : FindGachaId(ctx);

        // The champion coin remains usable, but its contents are a surprise.
        // Apply this to direct URLs as well as the coin catalog.
        if (gachaId == MysteryCroissantGachaId)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            await ctx.Response.WriteAsync("The contents of this coin are a mystery.");
            return;
        }

        if (!GachaPoolManager.Gachas.TryGetValue(gachaId, out var gacha)
            || gacha is null
            || gacha.Weights is not { Count: > 0 })
        {
            var fallback = GachaPoolManager.Gachas
                .First(entry => entry.Key != MysteryCroissantGachaId
                    && entry.Value?.Weights is { Count: > 0 });
            gachaId = fallback.Key;
            gacha = fallback.Value;
        }

        bool showFeverRates = gachaId == OniBingoGachaId
            && ctx.Request.Query.TryGetValue("fever", out var feverValues)
            && feverValues.Any(value => value == "1");
        bool openedFromCoinCatalog = ctx.Request.Query.TryGetValue("coin", out var coinValues)
            && coinValues.Any(value => value == "1");
        var (pool, feverWeights) = GachaPoolManager.ResolvePool(gacha);
        await ctx.Response.WriteAsync(BuildHtml(pool, showFeverRates, openedFromCoinCatalog, showFeverRates ? feverWeights : null));
    }

    public static async Task HandleIconAsync(HttpContext ctx, long youkaiId)
    {
        var iconBytes = IconBytesCache.GetOrAdd(youkaiId, LoadIconBytes);
        if (iconBytes.Length == 0)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ctx.Response.ContentType = "image/png";
        ctx.Response.ContentLength = iconBytes.Length;
        ctx.Response.Headers.CacheControl = "public,max-age=86400";
        await ctx.Response.Body.WriteAsync(iconBytes);
    }

    public static async Task HandleItemIconAsync(HttpContext ctx, long itemId)
    {
        var iconBytes = ItemIconBytesCache.GetOrAdd(itemId, LoadItemIconBytes);
        if (iconBytes.Length == 0)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ctx.Response.ContentType = "image/png";
        ctx.Response.ContentLength = iconBytes.Length;
        ctx.Response.Headers.CacheControl = "public,max-age=86400";
        await ctx.Response.Body.WriteAsync(iconBytes);
    }

    public static async Task HandleTribeIconAsync(HttpContext ctx, int tribe)
    {
        var iconPath = TribeIconPathCache.GetOrAdd(tribe, FindTribeIconPath);
        await SendPngAsync(ctx, iconPath);
    }

    public static async Task HandleSectionHeaderAsync(HttpContext ctx, string header)
    {
        if (!SectionHeaderResources.TryGetValue(header, out var resourceName))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await using var resource = typeof(GachaContentsHandler).Assembly
            .GetManifestResourceStream(resourceName);
        if (resource is null)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ctx.Response.ContentType = "image/png";
        ctx.Response.Headers.CacheControl = "no-store,no-cache,must-revalidate";
        ctx.Response.Headers.Pragma = "no-cache";
        await resource.CopyToAsync(ctx.Response.Body);
    }

    private static int FindGachaId(HttpContext ctx)
    {
        foreach (var key in new[] { "gachaId", "gacha_id", "id" })
        {
            if (int.TryParse(ctx.Request.Query[key], out var id)
                && GachaPoolManager.Gachas.ContainsKey(id))
                return id;
        }

        foreach (var value in ctx.Request.Query.SelectMany(entry => entry.Value))
        {
            foreach (var part in value.Split(
                         new[] { '&', '=', '/', '_', '-' },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(part, out var id)
                    && GachaPoolManager.Gachas.ContainsKey(id))
                    return id;
            }
        }

        foreach (var part in ctx.Request.Path.Value?.Split(
                     new[] { '/', '_', '-' },
                     StringSplitOptions.RemoveEmptyEntries)
                 ?? Array.Empty<string>())
        {
            if (int.TryParse(part, out var id)
                && GachaPoolManager.Gachas.ContainsKey(id))
                return id;
        }

        if (IsOniEventWebView(ctx))
            return OniBingoGachaId;

        return 1001;
    }

    private static bool IsOniContentsPath(HttpContext ctx)
    {
        var path = ctx.Request.Path.Value?.TrimEnd('/');
        return path?.EndsWith("/web/gg002", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool IsCoinCatalogPath(HttpContext ctx)
    {
        var path = ctx.Request.Path.Value?.TrimEnd('/');
        return path?.EndsWith("/gacha-content/coins", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static string BuildHtml(
        GachaPoolItem gacha,
        bool showFeverRates,
        bool openedFromCoinCatalog,
        IReadOnlyDictionary<string, double>? feverWeights)
    {
        var displayedWeights = feverWeights ?? gacha.Weights;
        var html = new StringBuilder();
        html.Append("""
            <!doctype html>
            <html lang="en">
            <head>
              <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1">
              <style>
                *{box-sizing:border-box}
                html,body{margin:0;padding:0;background:transparent;color:#151515}
                body{font-family:"Arial Rounded MT Bold","Trebuchet MS",Arial,sans-serif;padding:8px 12px 28px}
                .mode-title{text-align:center;margin:2px 0 10px;font-size:25px;font-weight:900;
                  color:#ff3e82;-webkit-text-stroke:1px #45215a;text-shadow:0 2px 0 #ffd92f}
                .catalog{padding:10px 6px 16px;border:1px solid rgba(104,80,35,.32);border-radius:14px;
                  background:rgba(255,255,255,.96)}
                section{margin:0 0 13px}
                .rank{margin:2px 0 8px;text-align:center;font-size:27px;font-weight:900;line-height:1.1;
                  color:#fff;-webkit-text-stroke:2px #252525;text-shadow:0 2px 0 #252525}
                .rank span{color:#29a9e8;-webkit-text-stroke:2px #252525}
                .rank .rank-a{color:#ffd928}
                .rank .rank-b{color:#f28a28}
                .rank-banner{height:58px;display:flex;align-items:center;justify-content:center;margin:0 auto 5px}
                .rank-banner img{display:block;width:88%;max-width:352px;height:auto;max-height:56px;object-fit:contain}
                .grid{display:flex;flex-wrap:wrap;justify-content:center;align-items:flex-start}
                .card{width:31%;min-width:92px;margin:6px 1%;text-align:center;overflow:hidden}
                .portrait-shell{width:78px;height:78px;margin:0 auto 4px;
                  display:flex;align-items:center;justify-content:center}
                .portrait{width:68px;height:68px;object-fit:contain}
                .item-icon{width:68px;height:68px;object-fit:contain}
                .name{display:block;font-size:14px;font-weight:900;line-height:1.05;white-space:nowrap;
                  overflow:hidden;text-overflow:ellipsis;padding:0 2px}
                .chance{display:block;margin-top:2px;font-size:14px;font-weight:900;white-space:nowrap;color:#16608c}
                .items{margin-top:10px;border-top:2px solid rgba(20,90,130,.24);padding-top:8px}
                .nav{display:block;width:88%;margin:18px auto 2px;padding:13px 8px;border:3px solid #7a531c;
                  border-radius:18px;background:linear-gradient(#fff4a8,#ffc927);color:#2b2218;
                  text-align:center;text-decoration:none;font-size:24px;font-weight:900;
                  box-shadow:inset 0 2px 0 #fff,0 3px 0 rgba(70,45,15,.35)}
              </style>
            </head>
            <body><main class="catalog">
            """);

        if (showFeverRates)
            html.Append("<div class=\"mode-title\">Fever Time Rates</div>");

        // A few original coin pools place a Yo-kai in a probability bucket whose
        // numeric key does not match its real rank (for example Slitheref in the
        // 1-Star Coin). The bucket must still determine its unchanged pull rate,
        // but the Contents page must group it under the rank stored in the Yo-kai
        // master table.
        var displayedYoukai = (gacha.Yokais ?? new Dictionary<string, List<long>>())
            .Where(entry => displayedWeights.TryGetValue(entry.Key, out var weight) && weight > 0)
            .SelectMany(bucket =>
            {
                var fallbackRank = int.TryParse(bucket.Key, out var parsedRank)
                    ? parsedRank
                    : 0;

                return bucket.Value.Distinct().Select(youkaiId =>
                {
                    if (!YoukaiCache.Value.TryGetValue(youkaiId, out var youkai))
                    {
                        youkai = new YoukaiDisplay(
                            youkaiId,
                            $"Yo-kai {youkaiId}",
                            fallbackRank,
                            0);
                    }

                    return new YoukaiCard(
                        youkai,
                        CalculateYoukaiChance(gacha, bucket.Key, youkaiId, displayedWeights));
                });
            })
            .GroupBy(card => card.Youkai.Id)
            .Select(group => new YoukaiCard(
                group.First().Youkai,
                group.Sum(card => card.Chance)))
            .GroupBy(card => card.Youkai.Rank)
            .OrderByDescending(group => group.Key);

        foreach (var rankGroup in displayedYoukai)
        {
            var rank = rankGroup.Key;
            if (rank <= 0)
                continue;

            var rankName = RankName(rank);
            html.Append("<section>");
            if (SectionHeaderResources.ContainsKey(rankName))
            {
                html.Append("<div class=\"rank-banner\"><img src=\"/gacha-content/header/")
                    .Append(rankName.ToLowerInvariant())
                    .Append("?v=20260811-2\" alt=\"Rank ")
                    .Append(rankName)
                    .Append("\"></div>");
            }
            else
            {
                html.Append("<div class=\"rank\">Rank <span class=\"rank-")
                    .Append(rankName.ToLowerInvariant())
                    .Append("\">")
                    .Append(rankName)
                    .Append("</span></div>");
            }

            html.Append("<div class=\"grid\">");

            foreach (var card in rankGroup)
            {
                var youkai = card.Youkai;
                var format = gacha.GachaId == OniBingoGachaId && rank == 5 ? "0.####" : "0.##";
                var chance = card.Chance.ToString(format, CultureInfo.InvariantCulture);

                html.Append("<div class=\"card\"><div class=\"portrait-shell\"><img class=\"portrait\" src=\"/gacha-content/icon/")
                    .Append(youkai.Id)
                    .Append("\" alt=\"\"></div><span class=\"name\">")
                    .Append(WebUtility.HtmlEncode(youkai.Name))
                    .Append("</span><span class=\"chance\">(")
                    .Append(chance)
                    .Append("%)</span></div>");
            }

            html.Append("</div></section>");
        }

        if (gacha.Items is { Count: > 0 })
        {
            var format = gacha.GachaId == OniBingoGachaId ? "0.###" : "0.##";
            html.Append("<section class=\"items\"><div class=\"rank-banner\"><img src=\"/gacha-content/header/items?v=20260811-2\" alt=\"Items\"></div><div class=\"grid\">");
            foreach (var itemId in gacha.Items.Values.SelectMany(ids => ids).Distinct())
            {
                var itemName = ItemCache.Value.TryGetValue(itemId, out var item)
                    ? item.Name
                    : $"Item {itemId}";
                var chance = CalculateItemChance(gacha, itemId, displayedWeights)
                    .ToString(format, CultureInfo.InvariantCulture);

                html.Append("<div class=\"card\"><div class=\"portrait-shell\"><img class=\"item-icon\" src=\"/gacha-content/item/")
                    .Append(itemId)
                    .Append("\" alt=\"\"></div><span class=\"name\">")
                    .Append(WebUtility.HtmlEncode(itemName))
                    .Append("</span><span class=\"chance\">(")
                    .Append(chance)
                    .Append("%)</span></div>");
            }
            html.Append("</div></section>");
        }

        if (gacha.GachaId == OniBingoGachaId)
        {
            html.Append(showFeverRates
                ? "<a class=\"nav\" href=\"?webviewId=GAHSACOLLABO\">Normal Rates</a>"
                : "<a class=\"nav\" href=\"?webviewId=GAHSACOLLABO&amp;fever=1\">Fever Time</a>");
        }

        html.Append(openedFromCoinCatalog
            ? "<a class=\"nav\" href=\"/gacha-content/coins\">Back to Coin Drop Rate List</a>"
            : "<a class=\"nav\" href=\"/gacha-content/coins\">Coin Drop Rate List</a>");

        html.Append("</main></body></html>");
        return html.ToString();
    }

    private static double CalculateYoukaiChance(
        GachaPoolItem gacha,
        string bucketKey,
        long youkaiId,
        IReadOnlyDictionary<string, double>? weightOverride = null)
    {
        var weights = weightOverride ?? gacha.Weights;
        if (!weights.TryGetValue(bucketKey, out var bucketWeight))
            return 0;

        var totalPoolWeight = weights.Values.Sum();
        if (totalPoolWeight <= 0
            || !gacha.Yokais.TryGetValue(bucketKey, out var candidates)
            || candidates.Count == 0)
            return 0;

        double candidateWeight;
        double totalCandidateWeight;

        if (gacha.RateUp is not { Count: > 0 })
        {
            candidateWeight = candidates.Count(candidate => candidate == youkaiId);
            totalCandidateWeight = candidates.Count;
        }
        else
        {
            totalCandidateWeight = candidates.Sum(candidate =>
                gacha.RateUp.TryGetValue(candidate, out var rate) ? rate : 1.0);

            if (totalCandidateWeight <= 0)
            {
                candidateWeight = candidates.Count(candidate => candidate == youkaiId);
                totalCandidateWeight = candidates.Count;
            }
            else
            {
                candidateWeight = candidates
                    .Where(candidate => candidate == youkaiId)
                    .Sum(candidate =>
                        gacha.RateUp.TryGetValue(candidate, out var rate) ? rate : 1.0);
            }
        }

        return bucketWeight / totalPoolWeight
            * candidateWeight / totalCandidateWeight
            * 100.0;
    }

    private static double CalculateItemChance(
        GachaPoolItem gacha,
        long itemId,
        IReadOnlyDictionary<string, double>? weightOverride = null)
    {
        var weights = weightOverride ?? gacha.Weights;
        var totalPoolWeight = weights.Values.Sum();
        if (totalPoolWeight <= 0 || gacha.Items is not { Count: > 0 })
            return 0;

        double chance = 0;
        foreach (var bucket in gacha.Items)
        {
            if (!weights.TryGetValue(bucket.Key, out var bucketWeight)
                || bucketWeight <= 0
                || bucket.Value.Count == 0)
                continue;

            var occurrences = bucket.Value.Count(candidate => candidate == itemId);
            chance += bucketWeight / totalPoolWeight
                * occurrences / bucket.Value.Count;
        }

        return chance * 100.0;
    }

    private static string BuildCoinCatalogHtml()
    {
        var html = new StringBuilder();
        html.Append("""
            <!doctype html>
            <html lang="en">
            <head>
              <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1">
              <style>
                *{box-sizing:border-box}
                html,body{margin:0;padding:0;background:transparent;color:#2a1b0b}
                body{font-family:"Arial Rounded MT Bold","Trebuchet MS",Arial,sans-serif;padding:8px 12px 28px}
                .catalog{padding:15px 7px 18px;border:1px solid rgba(104,80,35,.32);border-radius:14px;
                  background:rgba(255,255,255,.96)}
                h1{margin:0;text-align:center;color:#82570b;font-size:27px;font-weight:900}
                .subtitle{margin:3px 0 15px;text-align:center;color:#9a7035;font-size:15px}
                .coin-grid{display:flex;flex-wrap:wrap;justify-content:center;align-items:flex-start}
                .coin-card{display:block;width:31%;min-width:92px;margin:7px 1%;padding:4px 1px 7px;
                  color:#211303;text-align:center;text-decoration:none;border-radius:13px}
                .coin-card:active{background:#fff0bd}
                .coin-card img{display:block;width:70px;height:70px;margin:0 auto 3px;object-fit:contain}
                .coin-card span{display:block;font-size:13px;font-weight:900;line-height:1.08}
                .nav{display:block;width:88%;margin:18px auto 2px;padding:12px 8px;border:3px solid #7a531c;
                  border-radius:18px;background:linear-gradient(#fff4a8,#ffc927);color:#2b2218;
                  text-align:center;text-decoration:none;font-size:18px;font-weight:900;
                  box-shadow:inset 0 2px 0 #fff,0 3px 0 rgba(70,45,15,.35)}
              </style>
            </head>
            <body><main class="catalog">
              <h1>Crank-a-kai Coins</h1>
              <div class="subtitle">Available Coin Pools</div>
              <div class="coin-grid">
            """);

        foreach (var coin in LoadCoinDisplays())
        {
            html.Append("<a class=\"coin-card\" href=\"/gacha-content?gachaId=")
                .Append(coin.GachaId)
                .Append("&amp;coin=1\"><img src=\"/gacha-content/item/")
                .Append(coin.ItemId)
                .Append("\" alt=\"\"><span>")
                .Append(WebUtility.HtmlEncode(coin.Name))
                .Append("</span></a>");
        }

        html.Append("""
              </div>
              <a class="nav" href="/gacha-content">Back to Crank-a-kai Contents</a>
            </main></body></html>
            """);
        return html.ToString();
    }

    private static List<CoinDisplay> LoadCoinDisplays()
    {
        var result = new List<CoinDisplay>();
        var json = JObject.Parse(
            DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_gacha"]);
        var tableData = json.Value<string>("tableData") ?? string.Empty;

        foreach (var row in tableData.Split('*', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = row.Split('|');
            if (fields.Length < 5
                || fields[3] != "2"
                || !int.TryParse(fields[0], out var gachaId)
                || gachaId == MysteryCroissantGachaId
                || !long.TryParse(fields[4], out var itemId)
                || !GachaPoolManager.Gachas.TryGetValue(gachaId, out var pool)
                || pool is null
                || pool.Weights is not { Count: > 0 }
                || pool.Weights.Values.Sum() <= 0
                || (pool.Yokais is not { Count: > 0 }
                    && pool.Items is not { Count: > 0 }))
                continue;

            var itemName = ItemCache.Value.TryGetValue(itemId, out var item)
                ? item.Name
                : $"Coin {itemId}";
            result.Add(new CoinDisplay(gachaId, itemId, itemName));
        }

        return result
            .GroupBy(coin => coin.GachaId)
            .Select(group => group.First())
            .OrderBy(coin => CoinSortKey(coin.GachaId))
            .ToList();
    }

    private static int CoinSortKey(int gachaId) => gachaId switch
    {
        7001 => 0, // 1-Star Coin
        3001 => 1, // Five-Star Coin
        5001 => 2, // Mystery Coin
        2001 => 3, // Special Coin
        6001 => 4, // Thrill Coin
        4001 => 5, // Cheerful Coin
        >= 8001 and <= 8008 => 100 + (gachaId - 8001) * 2,
        >= 8009 and <= 8016 => 101 + (gachaId - 8009) * 2,
        _ => 1000 + gachaId
    };

    private static string RankName(int rank) => rank switch
    {
        1 => "E",
        2 => "D",
        3 => "C",
        4 => "B",
        5 => "A",
        6 => "S",
        7 => "SS",
        8 => "SSS",
        9 => "Z",
        10 => "ZZ",
        11 => "ZZZ",
        12 => "UZ",
        13 => "UZ+",
        _ => rank.ToString()
    };

    private static Dictionary<long, YoukaiDisplay> LoadYoukai()
    {
        var result = new Dictionary<long, YoukaiDisplay>();
        var json = JObject.Parse(
            DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai"]);
        var tableData = json.Value<string>("tableData") ?? string.Empty;

        foreach (var row in tableData.Split('*', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = row.Split('|');
            if (fields.Length < 5
                || !long.TryParse(fields[0], out var id)
                || !int.TryParse(fields[3], out var rank)
                || !int.TryParse(fields[4], out var tribe))
                continue;

            result[id] = new YoukaiDisplay(id, fields[1], rank, tribe);
        }

        return result;
    }

    private static Dictionary<long, ItemDisplay> LoadItems()
    {
        var result = new Dictionary<long, ItemDisplay>();
        var json = JObject.Parse(
            DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_item"]);
        var tableData = json.Value<string>("tableData") ?? string.Empty;

        foreach (var row in tableData.Split('*', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = row.Split('|');
            if (fields.Length > 2 && long.TryParse(fields[0], out var id))
            {
                var iconName = fields.Length > 6 ? fields[6].Trim() : string.Empty;
                result[id] = new ItemDisplay(id, fields[2], iconName);
            }
        }

        return result;
    }

    private static byte[] LoadItemIconBytes(long itemId)
    {
        if (!ItemCache.Value.TryGetValue(itemId, out var item)
            || string.IsNullOrWhiteSpace(item.IconName))
            return Array.Empty<byte>();

        var dataRoot = Path.Combine(Directory.GetCurrentDirectory(), "dataDownload");
        if (!Directory.Exists(dataRoot))
            return Array.Empty<byte>();

        var iconPath = Directory.EnumerateFiles(
                dataRoot,
                item.IconName,
                SearchOption.AllDirectories)
            .FirstOrDefault();

        return string.IsNullOrEmpty(iconPath)
            ? Array.Empty<byte>()
            : File.ReadAllBytes(iconPath);
    }

    private static string FindIconPath(long youkaiId)
    {
        var dataRoot = Path.Combine(Directory.GetCurrentDirectory(), "dataDownload");
        foreach (var fileName in new[]
                 {
                     $"bl_{youkaiId}.png",
                     $"title2_bl_{youkaiId}.png",
                     $"mypuni_{youkaiId}.png"
                 })
        {
            var iconPath = Directory.EnumerateFiles(
                    dataRoot,
                    fileName,
                    SearchOption.AllDirectories)
                .FirstOrDefault();
            if (!string.IsNullOrEmpty(iconPath))
                return iconPath;
        }

        return string.Empty;
    }

    private static byte[] LoadIconBytes(long youkaiId)
    {
        var candidates = new List<long> { youkaiId };
        if (IconFallbackIds.TryGetValue(youkaiId, out var fallbackId))
            candidates.Add(fallbackId);

        foreach (var candidateId in candidates)
        {
            var looseIconPath = FindIconPath(candidateId);
            if (!string.IsNullOrEmpty(looseIconPath))
                return File.ReadAllBytes(looseIconPath);

            var archivedIcon = LoadArchivedIcon(candidateId);
            if (archivedIcon.Length > 0)
                return archivedIcon;
        }

        return Array.Empty<byte>();
    }

    private static byte[] LoadArchivedIcon(long youkaiId)
    {
        var dataRoot = Path.Combine(Directory.GetCurrentDirectory(), "dataDownload");
        foreach (var archivePath in Directory.EnumerateFiles(
                     dataRoot,
                     $"{youkaiId}.ayd",
                     SearchOption.AllDirectories))
        {
            try
            {
                using var archive = ZipFile.OpenRead(archivePath);
                var expectedName = $"bl_{youkaiId}.png";
                var entry = archive.Entries.FirstOrDefault(item =>
                    item.Name.Equals(expectedName, StringComparison.OrdinalIgnoreCase));
                if (entry is null)
                    continue;

                using var input = entry.Open();
                using var output = new MemoryStream();
                input.CopyTo(output);
                return output.ToArray();
            }
            catch (InvalidDataException)
            {
                // Try another archive if this download is incomplete.
            }
            catch (IOException)
            {
                // Try another archive if this one cannot be read.
            }
        }

        return Array.Empty<byte>();
    }

    private static string FindTribeIconPath(int tribe)
    {
        if (tribe is < 1 or > 8)
            return string.Empty;

        var dataRoot = Path.Combine(Directory.GetCurrentDirectory(), "dataDownload");
        return Directory.EnumerateFiles(
                dataRoot,
                $"all_icon_kind01_{tribe:00}.png",
                SearchOption.AllDirectories)
            .FirstOrDefault() ?? string.Empty;
    }

    private static async Task SendPngAsync(HttpContext ctx, string iconPath)
    {
        if (string.IsNullOrEmpty(iconPath))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ctx.Response.ContentType = "image/png";
        ctx.Response.Headers.CacheControl = "public,max-age=86400";
        await ctx.Response.SendFileAsync(iconPath);
    }
}

