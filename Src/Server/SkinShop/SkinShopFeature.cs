using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Accounts = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.SkinShop;

public sealed record SkinIdentity(string Account, HashSet<long> YoukaiIds);
public delegate Task<SkinIdentity?> SkinAuthenticate(string gdkey);

public static class SkinShopFeature
{
    private static Func<string, Task<string>> nativeVisuals = _ => Task.FromResult("");
    public static Task<string> NativeVisualsAsync(string gdkey) => nativeVisuals(gdkey);
    private static Func<Dictionary<string, object?>, Task> rankingVisuals = _ => Task.CompletedTask;
    public static Task AddRankingVisualsAsync(Dictionary<string, object?> response) => rankingVisuals(response);
    private sealed record Session(string Account, string Csrf, DateTimeOffset Expires);
    private sealed record ActionBody(string RequestId, long Revision, string? OfferId, string? SkinId, long YoukaiId);
    public static void Configure(WebApplication app, ISkinStore? store = null, SkinAuthenticate? authenticate = null, string? root = null)
    {
        var production = store == null && authenticate == null;
        root ??= app.Environment.ContentRootPath;
        store ??= new SkinStore();
        authenticate ??= async key =>
        {
            // Only the secret GDKey is accepted; public user IDs and IP matching cannot authorize purchases.
            if (string.IsNullOrWhiteSpace(key) || key.Length > 256) return null;
            var account = await Accounts.GetAccountFromGdkeyAsync(key);
            if (account == null) return null;
            var rows = await Accounts.GetYwpUserAsync<string>(key, "ywp_user_youkai") ?? "";
            return new SkinIdentity(account.Gdkey, new TableParser<YwpUserYoukai>(rows).Items.Select(x => x.YoukaiId).ToHashSet());
        };
        var catalog = new SkinCatalog(Path.Combine(root, "SkinShop/catalog.json"), app.Logger);
        var ranking = new SkinRankingVisuals(store as ISkinRankingStore, catalog, app.Logger);
        rankingVisuals = ranking.AddToResponseAsync;
        var resources = production ? new SkinResourceManifest(DataManager.Logic.DataManager.GameDataManager.GamedataCache, root, app.Logger) : null;
        var youkaiNames = new Dictionary<long, string>();
        if (production)
            foreach (var row in DataManager.Logic.DataManager.GameDataManager.GetTableStringFromJson("ywp_mst_youkai").Split('*'))
            {
                var fields = row.Split('|');
                if (fields.Length > 1 && long.TryParse(fields[0], out var id)) youkaiNames[id] = fields[1];
            }
        var sessions = new ConcurrentDictionary<string, Session>();
        app.Use(async (ctx, next) =>
        {
            resources?.Refresh();
            if (ctx.Request.Query["webviewId"] == "SKIN_SHOP")
            {
                // Native WebView routing uses a base64 identity. APK64 supplies the
                // secret GDKey here, never the public player number used by News.
                string key;
                try { key = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(ctx.Request.Query["userId"].ToString().Replace(' ', '+'))); }
                catch (FormatException) { ctx.Response.StatusCode = 401; return; }
                ctx.Request.Path = "/skin-shop";
                var filter = ctx.Request.Query["youkai"].ToString();
                ctx.Request.QueryString = QueryString.Create(new Dictionary<string, string?> { ["level5UserId"] = key, ["youkai"] = filter });
                await Page(ctx);
                return;
            }
            await next(ctx);
        });
        Session? GetSession(HttpContext ctx)
        {
            if (!ctx.Request.Cookies.TryGetValue("wwrb_skin", out var token) || !sessions.TryGetValue(token, out var session)) return null;
            if (session.Expires > DateTimeOffset.UtcNow) return session;
            sessions.TryRemove(token, out _); return null;
        }
        static void Headers(HttpContext ctx)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'self'";
        }
        async Task Page(HttpContext ctx)
        {
            Headers(ctx);
            // The native NoticeView supplies the same secret account identifier as game requests.
            var key = ctx.Request.Query["level5UserId"].ToString();
            if (key.Length > 0)
            {
                var identity = await authenticate(key);
                if (identity == null) { ctx.Response.StatusCode = 401; return; }
                foreach (var entry in sessions.Where(x => x.Value.Expires < DateTimeOffset.UtcNow)) sessions.TryRemove(entry.Key, out _);
                if (sessions.Count > 20000) { ctx.Response.StatusCode = 503; return; }
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                sessions[token] = new(identity.Account, Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), DateTimeOffset.UtcNow.AddHours(2));
                ctx.Response.Cookies.Append("wwrb_skin", token, new CookieOptions { HttpOnly = true, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/skin-shop", MaxAge = TimeSpan.FromHours(2) });
                var filter = long.TryParse(ctx.Request.Query["youkai"], out var id) && id > 0 ? "?youkai=" + id : "";
                ctx.Response.Redirect("/skin-shop" + filter); return;
            }
            if (GetSession(ctx) == null) { ctx.Response.StatusCode = 401; await ctx.Response.WriteAsync("Open Skin Shop from Wib Wob."); return; }
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.SendFileAsync(Path.Combine(root, "SkinShop/web/index.html"));
        }
        app.MapGet("/skin-shop", Page);
        foreach (var file in new[] { "shop.css", "shop.js", "preview.js", "blue-background.png" })
        {
            var filename = file;
            app.MapGet("/skin-shop/" + filename, async (HttpContext ctx) =>
            {
                Headers(ctx); ctx.Response.ContentType = filename.EndsWith("png") ? "image/png" : filename.EndsWith("css") ? "text/css" : "text/javascript";
                await ctx.Response.SendFileAsync(Path.Combine(root, "SkinShop/web", filename));
            });
        }
        async Task<JsonObject> State(Session session, SkinCatalogData snapshot, CancellationToken token)
        {
            var state = await store.Execute(session.Account, "state", new(), token);
            var owned = state["owned"]!.AsArray().Select(x => x!.GetValue<string>()).ToHashSet();
            var visible = snapshot.Offers.Where(o => SkinCatalog.OnSale(o, DateTimeOffset.UtcNow)
                && snapshot.Skins.Any(s => s.Id == o.SkinId && s.Enabled)).OrderBy(o => o.Order).ToArray();
            var skins = snapshot.Skins.Where(s => owned.Contains(s.Id) || visible.Any(o => o.SkinId == s.Id)).ToArray();
            state["catalog"] = JsonSerializer.SerializeToNode(new { snapshot.Revision, skins, offers = visible }, SkinCatalog.Json);
            state["csrf"] = session.Csrf;
            var identity = await authenticate(session.Account);
            state["youkaiIds"] = JsonSerializer.SerializeToNode(identity?.YoukaiIds ?? []);
            state["youkaiNames"] = JsonSerializer.SerializeToNode((identity?.YoukaiIds ?? [])
                .ToDictionary(id => id.ToString(), id => youkaiNames.GetValueOrDefault(id, "Yo-kai " + id)));
            // Disabled or incompatible entries remain owned, but render as the original model.
            state["visuals"] = JsonSerializer.SerializeToNode(state["equipped"]!.AsObject().Select(e => new
            { YoukaiId = long.Parse(e.Key), Skin = snapshot.Skins.SingleOrDefault(s => s.Id == e.Value?.GetValue<string>()) })
                .Where(e => e.Skin != null && e.Skin.Enabled && e.Skin.YoukaiIds.Contains(e.YoukaiId) && identity?.YoukaiIds.Contains(e.YoukaiId) == true)
                .OrderBy(e => e.YoukaiId).Take(1024)
                .ToDictionary(e => e.YoukaiId.ToString(), e => e.Skin!.ResourceId));
            return state;
        }
        nativeVisuals = async key =>
        {
            try
            {
                if (await authenticate(key) == null) return "";
                var state = await State(new Session(key, "", DateTimeOffset.UtcNow), catalog.Read(), CancellationToken.None);
                return string.Concat(state["visuals"]!.AsObject().OrderBy(e => e.Key).Select(e => e.Key + "," + e.Value + ";"));
            }
            catch (Exception ex) when (ex is IOException or NpgsqlException or HttpRequestException or TaskCanceledException)
            {
                // A missing migration or temporary shop outage must not prevent game login.
                app.Logger.LogWarning("Skin appearance sync unavailable ({Type})", ex.GetType().Name);
                return "";
            }
        };
        app.MapGet("/skin-shop/state", async (HttpContext ctx) =>
        {
            Headers(ctx); var session = GetSession(ctx);
            if (session == null) return Results.Unauthorized();
            try { return Results.Json(await State(session, catalog.Read(), ctx.RequestAborted)); }
            catch (Exception ex) when (ex is IOException or NpgsqlException or HttpRequestException or TaskCanceledException)
            { app.Logger.LogWarning("Skin storage unavailable ({Type})", ex.GetType().Name); return Results.Json(new { error = "temporarily_unavailable" }, statusCode: 503); }
        });
        app.MapPost("/skin-shop/{operation:regex(^(buy|equip)$)}", async (HttpContext ctx, string operation) =>
        {
            Headers(ctx); var session = GetSession(ctx);
            if (session == null) return Results.Unauthorized();
            if (ctx.Request.Headers["X-Skin-CSRF"] != session.Csrf) return Results.StatusCode(403);
            if (ctx.Request.ContentLength is > 4096) return Results.StatusCode(413);
            try
            {
                // Bound chunked requests too, before the JSON parser allocates their contents.
                var bytes = new byte[4097]; var length = 0;
                while (length < bytes.Length)
                {
                    var read = await ctx.Request.Body.ReadAsync(bytes.AsMemory(length), ctx.RequestAborted);
                    if (read == 0) break;
                    length += read;
                }
                if (length > 4096) return Results.StatusCode(413);
                var body = JsonSerializer.Deserialize<ActionBody>(bytes.AsSpan(0, length), SkinCatalog.Json);
                if (body == null || !Guid.TryParse(body.RequestId, out _)) return Results.BadRequest(new { error = "invalid_request" });
                var snapshot = catalog.Read();
                if (body.Revision != snapshot.Revision) return Results.Conflict(new { error = "catalog_changed" });
                var args = new JsonObject { ["requestId"] = body.RequestId };
                if (operation == "buy")
                {
                    var offer = snapshot.Offers.SingleOrDefault(o => o.Id == body.OfferId && SkinCatalog.OnSale(o, DateTimeOffset.UtcNow));
                    if (offer == null || !snapshot.Skins.Any(s => s.Id == offer.SkinId && s.Enabled)) return Results.Conflict(new { error = "offer_unavailable" });
                    args["skinId"] = offer.SkinId; args["price"] = offer.Price;
                }
                else
                {
                    var identity = await authenticate(session.Account);
                    if (identity == null || !identity.YoukaiIds.Contains(body.YoukaiId)) return Results.BadRequest(new { error = "youkai_not_owned" });
                    if (!string.IsNullOrEmpty(body.SkinId) && !snapshot.Skins.Any(s => s.Id == body.SkinId && s.Enabled && s.YoukaiIds.Contains(body.YoukaiId)))
                        return Results.BadRequest(new { error = "incompatible_skin" });
                    args["skinId"] = body.SkinId ?? ""; args["youkaiId"] = body.YoukaiId;
                }
                await store.Execute(session.Account, operation, args, ctx.RequestAborted);
                return Results.Json(await State(session, snapshot, ctx.RequestAborted));
            }
            catch (SkinRequestException ex) { return Results.Conflict(new { error = ex.Message }); }
            catch (PostgresException ex) when (ex.MessageText is "insufficient_credits" or "skin_not_owned" or "request_id_conflict")
            { return Results.Conflict(new { error = ex.MessageText }); }
            catch (JsonException) { return Results.BadRequest(new { error = "invalid_request" }); }
            catch (Exception ex) when (ex is IOException or NpgsqlException or HttpRequestException or TaskCanceledException)
            { app.Logger.LogWarning("Skin action unavailable ({Type})", ex.GetType().Name); return Results.Json(new { error = "temporarily_unavailable" }, statusCode: 503); }
        });
    }
}
