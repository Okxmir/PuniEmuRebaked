using System.Reflection;

namespace Puniemu.Src.Server.GameServer.Requests.News.Logic;

public static class BefriendBossNewsHandler
{
    public const string ArticlePath = "/news/befriend-a-boss";
    public const string AssetPath = "/news-assets/befriend-boss/";
    public const string BannerUrl = AssetPath + "banner.png?v=1";
    private static readonly string[] Pages = ["overview", "scores", "points", "bonuses"];
    private static readonly string[] Art = ["slimamander", "snaggerjag", "sproink", "eyedra", "hoggles", "styx", "dedtime"];
    private static readonly HashSet<string> Assets = new(Art.Concat(Art.Select(a => "score-" + a)).Concat(Art.Select(a => "bonus-vs-" + a)).Concat(new[] { "banner", "hint", "fusion", "points", "fusions-original", "fusion-eyedra", "fusion-hoggles", "fusion-styx", "bonus-points-b", "bonus-points-15", "bonus-points-high", "bonus-frequency", "bonus-befriending" }));

    public static async Task SendAssetAsync(HttpContext ctx, string fileName)
    {
        if (!fileName.EndsWith(".png", StringComparison.Ordinal) || !Assets.Contains(fileName[..^4]))
        { ctx.Response.StatusCode = 404; return; }
        await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Puniemu.Resources.News.news_boss_" + fileName);
        if (stream == null) { ctx.Response.StatusCode = 404; return; }
        ctx.Response.ContentType = "image/png";
        ctx.Response.ContentLength = stream.Length;
        ctx.Response.Headers.CacheControl = "public,max-age=3600";
        await stream.CopyToAsync(ctx.Response.Body);
    }

    public static async Task HandleAsync(HttpContext ctx)
    {
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(BuildHtml(ctx.Request.Query["page"].ToString()));
    }

    public static string BuildHtml(string page)
    {
        if (!Pages.Contains(page, StringComparer.Ordinal)) page = "overview";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "Puniemu.Resources.News.befriend-boss-" + page + ".html")
            ?? throw new InvalidOperationException("Archived news page is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
