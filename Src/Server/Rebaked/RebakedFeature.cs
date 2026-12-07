using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using Microsoft.Net.Http.Headers;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.Rebaked;

// Launcher files live outside dataDownload: they do not change game resources.
public static class RebakedFeature
{
    public const string GamePackage = "com.wwrb.game";
    public const string GameCertificate = "a40da80a59d170caa950cf15c18c454d47a39b26989d8b640ecd745ba71bf5dc";
    public const string AndroidBuildHeader = "X-WWRB-Android-Build";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public sealed class Policy
    {
        public bool EnforceAndroidAppVersions { get; set; }
        public long? MinimumAndroidBuild { get; set; }
        public string[] AcceptedAndroidAppVersions { get; set; } = [];
        public string DownloadPage { get; set; } = "https://api.wibwob.shop/rebaked";

        public bool Accepts(string version) =>
            AcceptedAndroidAppVersions.Contains(version, StringComparer.Ordinal);
    }

    public static Policy? ReadAndroidPolicy(int? osType, string? root = null)
    {
        if (osType != 2) return null;
        var path = Path.Combine(root ?? Directory.GetCurrentDirectory(), "Rebaked", "android", "policy.json");
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 16384) return null;
            var policy = JsonSerializer.Deserialize<Policy>(File.ReadAllText(path), JsonOptions);
            if (policy?.AcceptedAndroidAppVersions == null || policy.AcceptedAndroidAppVersions.Length > 100 ||
                policy.MinimumAndroidBuild is <= 0 or > int.MaxValue ||
                !Uri.TryCreate(policy.DownloadPage, UriKind.Absolute, out var url) ||
                url.Scheme != "https" || url.UserInfo.Length > 0) return null;
            return policy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static MsgBoxResponse? UpdateRequired(int? osType, string appVersion, Policy? policy, string? androidBuild = null)
    {
        if (osType != 2 || !(policy?.EnforceAndroidAppVersions ?? false)) return null;
        if (policy.MinimumAndroidBuild is long minimum)
        {
            if (long.TryParse(androidBuild, NumberStyles.None, CultureInfo.InvariantCulture, out var build) &&
                build >= minimum && build <= int.MaxValue) return null;
        }
        else if (policy.Accepts(appVersion)) return null;
        return new MsgBoxResponse("Please update your game\nthrough the Rebaked launcher.", "Update required")
        {
            StoreURL = policy.DownloadPage
        };
    }

    public static void Configure(WebApplication app, string? root = null)
    {
        var folder = Path.Combine(root ?? app.Environment.ContentRootPath, "Rebaked", "android");
        app.MapGet("/rebaked/android/latest.json", () =>
        {
            var path = Path.Combine(folder, "latest.json");
            if (!File.Exists(path)) return Results.NotFound();
            try
            {
                if (new FileInfo(path).Length > 32768) return Results.StatusCode(503);
                var bytes = File.ReadAllBytes(path);
                using var manifest = JsonDocument.Parse(bytes);
                var value = manifest.RootElement;
                if (value.GetProperty("schemaVersion").GetInt32() != 1 ||
                    value.GetProperty("platform").GetString() != "android" ||
                    value.GetProperty("packageName").GetString() != GamePackage ||
                    value.GetProperty("certificateSha256").GetString() != GameCertificate)
                    return Results.StatusCode(503);
                return Results.Bytes(bytes, "application/json; charset=utf-8");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                       KeyNotFoundException or InvalidOperationException or FormatException)
            {
                return Results.StatusCode(503);
            }
        }).AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.HttpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return await next(context);
        });

        app.MapGet("/rebaked/android/releases/{name}", (string name) =>
        {
            if (!Regex.IsMatch(name, @"\Awwrb-[0-9]{1,10}-[a-f0-9]{16}\.apk\z")) return Results.NotFound();
            var path = Path.Combine(folder, "releases", name);
            return File.Exists(path)
                ? Results.File(path, "application/vnd.android.package-archive", name,
                    File.GetLastWriteTimeUtc(path), new EntityTagHeaderValue('"' + name + '"'), enableRangeProcessing: true)
                : Results.NotFound();
        });

        app.MapGet("/rebaked/android/Rebaked.apk", () =>
        {
            var path = Path.Combine(folder, "Rebaked.apk");
            return File.Exists(path)
                ? Results.File(path, "application/vnd.android.package-archive", "Rebaked.apk", enableRangeProcessing: true)
                : Results.NotFound();
        });

        app.MapGet("/rebaked", () => Results.Content("""
            <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Rebaked · WWRB for Android</title><style>body{background:#0e1c31;color:#f4f6f4;font:18px system-ui;max-width:36em;margin:12vh auto;padding:24px}h1{font-size:3em;margin-bottom:0}a{display:inline-block;background:#f3ad48;color:#15263a;padding:16px 24px;border-radius:14px;text-decoration:none;font-weight:700}p{line-height:1.6;color:#bdccdc}</style>
            <h1>Rebaked</h1><p>Install, update and launch Wib Wob Rebaked on Android.</p><a href="/rebaked/android/Rebaked.apk">Download Rebaked</a>
            <p>Install Rebaked, open it, then tap Install game or Update game. Android may ask you to allow installations from Rebaked.</p>
            <p>iPhone and iPad players: continue using the IPA provided by the WWRB team.</p></html>
            """, "text/html; charset=utf-8"));
    }
}
