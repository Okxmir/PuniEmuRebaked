namespace Puniemu.Src.Server.GameServer.Requests.News.Logic;

/// <summary>Self-contained English Halloween notice, served without game/account access.</summary>
public static class HalloweenNewsHandler
{
    public const string ArticlePath = "/news/halloween-hour";
    public const string AssetPath = "/news-assets/halloween/";
    public const string BannerUrl = AssetPath + "banner.png?v=1";
    private const string ResourcePrefix = "Puniemu.Resources.News.news_halloween_";
    private static readonly string[] Pages = ["overview", "terror", "zombie", "lair", "points", "bonuses"];
    // Only embedded images belonging to this article are exposed. No filesystem lookup.
    private static readonly HashSet<string> Assets = typeof(HalloweenNewsHandler).Assembly
        .GetManifestResourceNames()
        .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".png", StringComparison.Ordinal))
        .Select(n => n[ResourcePrefix.Length..]).ToHashSet(StringComparer.Ordinal);

    public static async Task HandleAsync(HttpContext ctx)
    {
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(BuildHtml(ctx.Request.Query["page"].ToString()));
    }

    public static string BuildHtml(string page)
    {
        if (!Pages.Contains(page, StringComparer.Ordinal)) page = "overview";
        using var stream = typeof(HalloweenNewsHandler).Assembly.GetManifestResourceStream(
            "Puniemu.Resources.News.halloween-" + page + ".html")
            ?? throw new InvalidOperationException("Halloween news page is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static async Task SendAssetAsync(HttpContext ctx, string fileName)
    {
        if (!Assets.Contains(fileName)) { ctx.Response.StatusCode = 404; return; }
        await using var stream = typeof(HalloweenNewsHandler).Assembly.GetManifestResourceStream(ResourcePrefix + fileName);
        if (stream == null) { ctx.Response.StatusCode = 404; return; }
        ctx.Response.ContentType = "image/png";
        ctx.Response.ContentLength = stream.Length;
        ctx.Response.Headers.CacheControl = "public,max-age=3600";
        await stream.CopyToAsync(ctx.Response.Body);
    }
}
