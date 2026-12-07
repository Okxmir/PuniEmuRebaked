using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Puniemu.Src.Server.SkinShop;
using Accounts = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.PlayerProfiles;

public static class PlayerProfileFeature
{
    public static void Configure(WebApplication app, Func<string, Task<IReadOnlyDictionary<string, object?>?>>? read = null,
        Func<string, string>? table = null, string? root = null, ISkinRankingStore? skinStore = null)
    {
        var production = read == null; root ??= app.Environment.ContentRootPath;
        table ??= name => DataManager.Logic.DataManager.GameDataManager.GetTableStringFromJson(name);
        read ??= async id =>
        {
            var key = await Accounts.GetGdkeyFromUserId(id);
            if (string.IsNullOrEmpty(key)) return null;
            return await Accounts.GetEntireUserData(key);
        };
        if (production) skinStore ??= new SkinStore();
        var englishPath = Path.Combine(root, "PlayerProfiles", "english.json");
        var english = File.Exists(englishPath) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(englishPath)) : null;
        var catalogue = new ProfileCatalogue(table, english);
        var assets = new ProfileAssets(root, () => table("ywp_mst_version_resource"));
        var skins = new SkinCatalog(Path.Combine(root, "SkinShop/catalog.json"), app.Logger);
        static void Headers(HttpContext ctx)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'self'";
        }
        static async Task ProfileError(HttpContext ctx, int status, string message)
        {
            ctx.Response.StatusCode = status;
            await ctx.Response.WriteAsJsonAsync(new { error = message });
        }
        async Task Page(HttpContext ctx, string target, string version)
        {
            Headers(ctx); if (!PlayerProfileProjection.ValidUserId(target)) { ctx.Response.StatusCode = 400; return; }
            // The public target comes from routing, not the WebView's possibly
            // rewritten/base URL. This never embeds native identity parameters.
            var html = await File.ReadAllTextAsync(Path.Combine(root, "PlayerProfiles", version, "index.html"));
            var publicTarget = System.Net.WebUtility.HtmlEncode(target);
            var meta = "<meta name=\"player-profile-target\" content=\"" + publicTarget + "\">";
            html = html.Replace("</head>", meta + "</head>", StringComparison.OrdinalIgnoreCase)
                // Native reinjection can retain only the body under a root URL.
                .Replace("<main class=\"panel\"", "<main class=\"panel\" data-player-id=\"" + publicTarget + "\"", StringComparison.Ordinal)
                .Replace("profile.js\"", "profile.js?v=20261022-copy1\"", StringComparison.Ordinal);
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(html);
        }
        app.Use(async (ctx, next) =>
        {
            if (HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Query["webviewId"] is var view && (view == "PLAYER_PROFILE" || view == "PLAYER_POPUP"))
            {
                Headers(ctx); var target = ctx.Request.Query["target"].ToString();
                if (!PlayerProfileProjection.ValidUserId(target)) { ctx.Response.StatusCode = 400; return; }
                // Strip all native WebView identity/codec parameters before
                // HTML or subresources load. This page exposes only public data.
                ctx.Response.Redirect((view == "PLAYER_POPUP" ? "/player-profile-popup/" : "/player-profile/") + Uri.EscapeDataString(target)); return;
            }
            await next(ctx);
        });
        app.MapGet("/player-profile/{target}", async (HttpContext ctx, string target) =>
        {
            await Page(ctx, target, "legacy");
        });
        app.MapGet("/player-profile-popup/{target}", async (HttpContext ctx, string target) =>
        {
            await Page(ctx, target, "web");
        });
        foreach (var name in new[] { "profile.css", "profile.js" })
        {
            var file = name; app.MapGet("/player-profiles/legacy/" + file, async (HttpContext ctx) =>
            {
                Headers(ctx); ctx.Response.ContentType = file.EndsWith("css") ? "text/css" : "text/javascript";
                await ctx.Response.SendFileAsync(Path.Combine(root, "PlayerProfiles/legacy", file));
            });
        }
        // An empty target used to miss routing and return the native encrypted
        // fallback with HTTP 200, which response.json() cannot parse.
        app.MapGet("/player-profiles/data", async (HttpContext ctx) =>
        {
            Headers(ctx);
            await ProfileError(ctx, 400, "No player was selected. Please close and reopen this profile.");
        });
        app.MapGet("/player-profiles/data/{target}", async (HttpContext ctx, string target) =>
        {
            Headers(ctx);
            if (!PlayerProfileProjection.ValidUserId(target)) { await ProfileError(ctx, 400, "Invalid player profile."); return; }
            var tables = await read(target); if (tables == null) { await ProfileError(ctx, 404, "This player profile is unavailable."); return; }
            var visuals = new Dictionary<long, long>();
            if (skinStore != null)
            {
                try
                {
                    var defs = skins.Read().Skins.Where(s => s.Enabled).ToDictionary(s => s.Id);
                    foreach (var selected in await skinStore.ReadRankingAsync([target]))
                        if (selected.UserId == target && defs.TryGetValue(selected.SkinId, out var skin) && skin.YoukaiIds.Contains(selected.YoukaiId))
                            visuals[selected.YoukaiId] = skin.ResourceId;
                }
                catch (Exception e) when (e is IOException or Npgsql.NpgsqlException or HttpRequestException or TaskCanceledException or JsonException)
                { app.Logger.LogWarning("Profile appearances unavailable ({Type})", e.GetType().Name); }
            }
            var profile = PlayerProfileProjection.Build(target, tables, catalogue, visuals);
            if (profile == null) { await ProfileError(ctx, 404, "This player profile is unavailable."); return; }
            await ctx.Response.WriteAsJsonAsync(profile);
        });
        foreach (var name in new[] { "profile.css", "profile.js" })
        {
            var file = name; app.MapGet("/player-profiles/" + file, async (HttpContext ctx) =>
            {
                Headers(ctx); ctx.Response.ContentType = file.EndsWith("css") ? "text/css" : "text/javascript";
                await ctx.Response.SendFileAsync(Path.Combine(root, "PlayerProfiles/web", file));
            });
        }
        app.MapGet("/player-profiles/asset/{file}", async (HttpContext ctx, string file) =>
        {
            Headers(ctx); if (!file.EndsWith(".png", StringComparison.Ordinal)) { ctx.Response.StatusCode = 404; return; }
            var data = assets.Read(file); if (data.Length == 0) { ctx.Response.StatusCode = 404; return; }
            ctx.Response.Headers.CacheControl = "public,max-age=300"; ctx.Response.ContentType = "image/png"; await ctx.Response.Body.WriteAsync(data);
        });
        app.MapGet("/player-profiles/portrait/{id:long}", async (HttpContext ctx, long id) =>
        {
            Headers(ctx);
            var skin = skins.Read().Skins.FirstOrDefault(s => s.Enabled && s.ResourceId == id);
            var data = skin == null ? [] : assets.SkinPortrait(skin);
            if (data.Length == 0) data = assets.Portrait(id);
            if (data.Length == 0) { ctx.Response.StatusCode = 404; return; }
            ctx.Response.Headers.CacheControl = "public,max-age=300"; ctx.Response.ContentType = "image/png"; await ctx.Response.Body.WriteAsync(data);
        });
        app.MapGet("/player-profiles/effect/{file}", async (HttpContext ctx, string file) =>
        {
            Headers(ctx); if (!Regex.IsMatch(file, @"^friend_ef_kirakira\d+_\d+\.dat$")) { ctx.Response.StatusCode = 404; return; }
            var effect = assets.Effect(file); if (effect == null) { ctx.Response.StatusCode = 404; return; }
            await ctx.Response.WriteAsJsonAsync(effect);
        });
    }
}
