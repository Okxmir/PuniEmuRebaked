using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Bind native save requests to the account's registered device, before any handler mutation.</summary>
public sealed class GameAccountRequestFilter : IEndpointFilter
{
    private const int MaximumBodyBytes = 8 * 1024 * 1024;
    // Bootstrap/master reads have no selected save. Serial confirmation has its own device-bound code.
    private static readonly HashSet<string> Bootstrap = new(StringComparer.OrdinalIgnoreCase)
    {
        "/init.nhn", "/getMaster.nhn", "/ageConfirm.nhn", "/getL5idStatus.nhn", "/serialConfirm.nhn"
    };

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var ctx = invocation.HttpContext;
        string path = ctx.Request.Path.Value?.TrimEnd('/') ?? "";
        if (!HttpMethods.IsPost(ctx.Request.Method) || !path.EndsWith(".nhn", StringComparison.OrdinalIgnoreCase) || Bootstrap.Contains(path))
            return await next(invocation);

        JObject? payload = null;
        try
        {
            ctx.Request.EnableBuffering();
            using var body = new MemoryStream();
            byte[] buffer = new byte[8192];
            int read;
            while ((read = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
            {
                if (body.Length + read > MaximumBodyBytes) throw new InvalidDataException();
                body.Write(buffer, 0, read);
            }
            string? json = NHNCrypt.Logic.NHNCrypt.DecryptRequest(Encoding.UTF8.GetString(body.ToArray()));
            payload = JObject.Parse(json!, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            // Json.NET's request models are case-insensitive; reject ambiguous casing too.
            if (payload.Properties().GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                payload = null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or InvalidDataException or ArgumentException)
        {
            payload = null;
        }
        finally
        {
            if (ctx.Request.Body.CanSeek) ctx.Request.Body.Position = 0;
        }

        if (payload != null && await IsAuthorizedAsync(path, payload))
            return await next(invocation);

        // Do not log GDKey/deviceId/request contents: both identifiers are private credentials.
        Console.WriteLine($"[AccountSecurity] Rejected native account request: {path}");
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
            new MsgBoxResponse("Account verification failed. Please restart the game on the linked device.", "Account verification"))));
        return null;
    }

    private static string? Text(JObject payload, string key) =>
        payload.GetValue(key, StringComparison.OrdinalIgnoreCase) is JValue { Type: JTokenType.String } value ? value.Value<string>() : null;

    private static async Task<bool> MatchesDeviceAsync(string? gdkey, string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(gdkey) || string.IsNullOrWhiteSpace(deviceId) || gdkey.Length > 256 || deviceId.Length > 256)
            return false;
        var account = await UDM.GetAccountFromGdkeyAsync(gdkey);
        return account != null && !string.IsNullOrWhiteSpace(account.Udkey) && string.Equals(account.Udkey, deviceId, StringComparison.Ordinal);
    }

    private static async Task<bool> IsAuthorizedAsync(string path, JObject payload)
    {
        string? deviceId = Text(payload, "deviceId");
        if (path.Equals("/getGdkeyAccounts.nhn", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(deviceId) || payload["gdkeys"] is not JArray keys || keys.Count > 100)
                return false;
            foreach (var entry in keys)
            {
                if (entry is not JObject row || row.Properties().Count() != 1 || !await MatchesDeviceAsync(Text(row, "gdkey"), deviceId))
                    return false;
            }
            return true;
        }
        string? gdkey = Text(payload, "level5UserId");
        string? loginKey = Text(payload, "gdkeyValue");
        if (path.Equals("/login.nhn", StringComparison.OrdinalIgnoreCase))
            gdkey = loginKey;
        else if (!string.IsNullOrEmpty(loginKey) && loginKey != gdkey)
            return false;
        return await MatchesDeviceAsync(gdkey, deviceId);
    }
}
