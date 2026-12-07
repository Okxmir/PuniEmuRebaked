using System.Text.RegularExpressions;

namespace Puniemu.Src.Server.Security;

/// <summary>
/// Reject browser traffic before routing, including fetch/XHR and preflights.
/// This is a browser barrier, not proof of an unmodified APK: HTTP clients can
/// impersonate these headers. Account, device and reward checks remain required.
/// </summary>
public static partial class GameClientAccessPolicy
{
    private static readonly HashSet<string> GachaWebViewIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "GASHA", "GAHSAUSA", "GAHSACOLLABO", "GAHSA_EVENT", "GAHSAUSA_EVENT",
        "GAHSACOLLABO_EVENT", "GASHA_EVENT"
    };

    [GeneratedRegex(@"\A/eal/4\.0\.7/[0-9]+/skins/[a-z0-9_-]+/(?:preview\.json|[a-z0-9_-]+\.png)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SkinPreviewAsset();

    private static readonly string[] BrowserHeaders =
    [
        "Sec-Fetch-Mode", "Sec-Fetch-Dest", "Sec-Fetch-Site", "Sec-Fetch-User",
        "Sec-CH-UA", "Sec-CH-UA-Mobile", "Sec-CH-UA-Platform", "Origin", "Referer",
        "X-Requested-With", "Access-Control-Request-Method",
        "Access-Control-Request-Headers"
    ];

    private const string VaryHeaders = "User-Agent, X-Requested-With, Referer, " +
        "Sec-Fetch-Mode, Sec-Fetch-Dest, Sec-Fetch-Site, Sec-Fetch-User, " +
        "Sec-CH-UA, Sec-CH-UA-Mobile, Sec-CH-UA-Platform, Origin, " +
        "Access-Control-Request-Method, Access-Control-Request-Headers";

    public static IApplicationBuilder UseGameClientAccess(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            // Apply to allowed responses too: a cache must not serve a native
            // success to a subsequently rejected browser request.
            ctx.Response.Headers.Append("Vary", VaryHeaders);
            if (!IsBlocked(ctx.Request))
            {
                await next(ctx);
                return;
            }

            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            // Do not echo paths, queries, bodies, account IDs or credentials.
            if (!HttpMethods.IsHead(ctx.Request.Method))
                await ctx.Response.WriteAsync("Browser access is disabled. Open this service from the game.");
        });

    public static bool IsBlocked(HttpRequest request)
    {
        if (DataManager.Logic.DataManager.DevInstanceMode &&
            (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
            !request.QueryString.HasValue &&
            string.Equals(request.Path.Value, "/dev-status", StringComparison.OrdinalIgnoreCase))
            return false;
        // Some WebViews cannot be identified reliably. Only the selected UI
        // routes bypass the browser barrier; their handler checks still apply.
        if (IsShopContentsOrProfile(request) || IsUnrestrictedEmbeddedFeature(request)) return false;

        string agent = request.Headers.UserAgent.ToString();
        bool browser = BrowserHeaders.Any(request.Headers.ContainsKey) ||
            agent.Contains("Mozilla/", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("Opera/", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("AppleWebKit/", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("Firefox/", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("Safari/", StringComparison.OrdinalIgnoreCase);
        if (!browser) return false;

        // The game's news, account help, circles and skin shop are themselves
        // WebViews. This exception is restricted to their UI routes, never the
        // native API, bootstrap, login, master or account creation routes.
        return !IsEmbeddedWebView(request, agent) || !IsWebViewRoute(request) ||
            IsExternalWebViewRequest(request);
    }

    private static bool IsShopContentsOrProfile(HttpRequest request)
    {
        string path = NormalizedPath(request).ToLowerInvariant();
        if (HttpMethods.IsPost(request.Method))
            return path is "/skin-shop/buy" or "/skin-shop/equip";
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            return false;

        if (path is "" or "/web/viewpage.nhn")
        {
            var ids = request.Query["webviewId"];
            if (ids.Count != 1 || ids[0] is not string id) return false;
            return id is "SKIN_SHOP" or "PLAYER_PROFILE" or "PLAYER_POPUP" ||
                GachaWebViewIds.Contains(id);
        }

        if (path is "/skin-shop" or "/skin-shop/state" or "/skin-shop/shop.css" or
            "/skin-shop/shop.js" or "/skin-shop/preview.js" or "/skin-shop/blue-background.png" or
            "/web/gg002" or "/gacha-content" or "/gacha-content/coins" or
            "/player-profiles/data" or "/player-profiles/profile.css" or "/player-profiles/profile.js" or
            "/player-profiles/legacy/profile.css" or "/player-profiles/legacy/profile.js")
            return true;

        // Native DataDL archives are outside this namespace. The downloader's
        // separate direct-navigation check still applies to these previews.
        if (path.StartsWith("/eal/", StringComparison.Ordinal))
            return SkinPreviewAsset().IsMatch(path);

        return HasRouteValue(path, "/gacha-content/icon/") || HasRouteValue(path, "/gacha-content/item/") ||
            HasRouteValue(path, "/gacha-content/tribe/") || HasRouteValue(path, "/gacha-content/header/") ||
            HasRouteValue(path, "/player-profile/") || HasRouteValue(path, "/player-profile-popup/") ||
            HasRouteValue(path, "/player-profiles/data/") || HasRouteValue(path, "/player-profiles/asset/") ||
            HasRouteValue(path, "/player-profiles/portrait/") || HasRouteValue(path, "/player-profiles/effect/");
    }

    private static bool HasRouteValue(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.Ordinal) && path.Length > prefix.Length &&
        path.IndexOf('/', prefix.Length) < 0;

    private static bool IsUnrestrictedEmbeddedFeature(HttpRequest request)
    {
        // SkinShop's middleware and DefaultHandler can dispatch another UI by
        // query even on a News/help path. Do not exempt those dispatches.
        var ids = request.Query["webviewId"];
        string query = request.QueryString.Value ?? "";
        if (query.Contains("gacha", StringComparison.OrdinalIgnoreCase) ||
            query.Contains("crank", StringComparison.OrdinalIgnoreCase) ||
            ids.Any(id => id != null && (GachaWebViewIds.Contains(id) ||
                id.Equals("SKIN_SHOP", StringComparison.OrdinalIgnoreCase) ||
                id.Equals("PLAYER_PROFILE", StringComparison.OrdinalIgnoreCase) ||
                id.Equals("PLAYER_POPUP", StringComparison.OrdinalIgnoreCase))))
            return false;

        string path = NormalizedPath(request);
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        {
            if (IsUnder(path, "/news") || IsUnder(path, "/news-assets") ||
                path.Equals("/yo-kai-circles", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/help/inquiry", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/help/inquiry/top.nhn", StringComparison.OrdinalIgnoreCase))
                return true;

            // Only these four existing portraits are used by Circles. Other
            // gacha pages, portraits and download assets keep their barrier.
            if (path.Equals("/gacha-content/icon/2597000", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/gacha-content/icon/2681000", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/gacha-content/icon/2339000", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/gacha-content/icon/2471000", StringComparison.OrdinalIgnoreCase))
                return true;

            if (path.Length != 0 && !path.Equals("/web/viewpage.nhn", StringComparison.OrdinalIgnoreCase))
                return false;
            if (ids.Count != 1) return false;
            string? id = ids[0];
            bool intendedPage = id != null &&
                (id.Equals("NOTICE", StringComparison.OrdinalIgnoreCase) ||
                 id.Equals("NEWS", StringComparison.OrdinalIgnoreCase) ||
                 id.Equals("KUROONI_KIYAKU2", StringComparison.OrdinalIgnoreCase) ||
                 id.Equals("YOKAI_CIRCLES", StringComparison.OrdinalIgnoreCase) ||
                 id.Equals("YO_KAI_CIRCLES", StringComparison.OrdinalIgnoreCase));
            return intendedPage;
        }
        return HttpMethods.IsPost(request.Method) &&
            (path.Equals("/yo-kai-circles/claim", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("/auth/link", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("/auth/restore", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsEmbeddedWebView(HttpRequest request, string agent)
    {
        string requestedWith = request.Headers["X-Requested-With"].ToString();
        bool gamePackage = requestedWith is
            "com.Level5.YWWWUS" or "com.Level5.YWPP" or "com.wwrb.game" ||
            (DataManager.Logic.DataManager.DevInstanceMode && requestedWith == "com.wwrb.dev");
        if (requestedWith.Length != 0 && !gamePackage && requestedWith != "XMLHttpRequest")
            return false;

        // KitKat/early Chromium WebViews use Version/4.0 Chrome without ; wv).
        // Pre-Chromium WebViews need the game's package header as an additional
        // discriminator, since their UA is also used by the stock browser.
        bool android = agent.Contains("Android", StringComparison.OrdinalIgnoreCase) &&
            (agent.Contains("; wv)", StringComparison.OrdinalIgnoreCase) ||
             (agent.Contains("Version/4.0", StringComparison.OrdinalIgnoreCase) &&
              agent.Contains("Chrome/", StringComparison.OrdinalIgnoreCase)) ||
             (gamePackage && agent.Contains("AppleWebKit/", StringComparison.OrdinalIgnoreCase)));
        if (new[] { "SamsungBrowser/", "EdgA/", "EdgiOS/", "OPR/", "OPiOS/", "UCBrowser/", "YaBrowser/", "DuckDuckGo/" }
            .Any(browser => agent.Contains(browser, StringComparison.OrdinalIgnoreCase)))
            return false;
        bool ios = (agent.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ||
                    agent.Contains("iPad", StringComparison.OrdinalIgnoreCase)) &&
            agent.Contains("AppleWebKit/", StringComparison.OrdinalIgnoreCase) &&
            agent.Contains("Mobile/", StringComparison.OrdinalIgnoreCase) &&
            !agent.Contains("Safari/", StringComparison.OrdinalIgnoreCase) &&
            !agent.Contains("CriOS/", StringComparison.OrdinalIgnoreCase) &&
            !agent.Contains("FxiOS/", StringComparison.OrdinalIgnoreCase);
        return android || ios;
    }

    private static bool IsExternalWebViewRequest(HttpRequest request)
    {
        if (request.Headers["Sec-Fetch-Site"].ToString().Equals("cross-site", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (string name in new[] { "Origin", "Referer" })
        {
            if (!request.Headers.TryGetValue(name, out var values)) continue;
            if (values.Count != 1 || !Uri.TryCreate(values[0], UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0 ||
                !string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsWebViewRoute(HttpRequest request)
    {
        string path = NormalizedPath(request);
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        {
            return path.Length == 0 || path.Equals("/web/viewpage.nhn", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/help/inquiry", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/help/inquiry/top.nhn", StringComparison.OrdinalIgnoreCase) ||
                IsUnder(path, "/news") || IsUnder(path, "/news-assets") ||
                IsUnder(path, "/gacha-content") || IsUnder(path, "/yo-kai-circles") ||
                IsUnder(path, "/skin-shop") || IsUnder(path, "/eal") ||
                IsUnder(path, "/player-profile") || IsUnder(path, "/player-profile-popup") ||
                IsUnder(path, "/player-profiles");
        }
        return HttpMethods.IsPost(request.Method) &&
            (path.Equals("/yo-kai-circles/claim", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("/skin-shop/buy", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("/skin-shop/equip", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("/auth/link", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("/auth/restore", StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizedPath(HttpRequest request)
    {
        // This middleware runs before Program's repeated-leading-slash rewrite.
        string path = (request.Path.Value ?? "").TrimEnd('/');
        return path.Length == 0 ? "" : "/" + path.TrimStart('/');
    }

    private static bool IsUnder(string path, string prefix) =>
        path.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
}
