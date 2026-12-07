namespace Puniemu.Src.Server.Development;

public static class DevInstanceFeature
{
    public static void Configure(WebApplication app)
    {
        if (!DataManager.Logic.DataManager.DevInstanceMode)
            return;
        app.MapGet("/dev-status", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(new
            {
                environment = "dev",
                gameServerUrl = DataManager.Logic.DataManager.GameServerBaseUrl,
                dataDownloadUrl = DataManager.Logic.DataManager.DataDownloadURL,
                androidPackage = "com.wwrb.dev"
            });
        });
    }
}
