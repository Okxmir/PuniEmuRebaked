using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Native encrypted transport. Mapping always applies the existing device/account filter.</summary>
public sealed class ScrambleRuntimeHttp(ScrambleNativeRequests requests,
    Func<string, string, JObject, ScrambleNativeResult, long, Task<JObject>> project,
    Func<long> clock)
{
    public void MapRoutes(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("").AddEndpointFilter<GameAccountRequestFilter>();
        foreach (string name in ScrambleNativeRequests.Routes)
        {
            string route = name;
            group.MapPost('/' + route + ".nhn", (HttpContext context) => HandleAsync(context, route));
        }
    }

    public async Task HandleAsync(HttpContext context, string route)
    {
        context.Response.ContentType = "application/json";
        JObject response;
        try
        {
            using var body = new MemoryStream();
            byte[] buffer = new byte[4096];
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) > 0)
            {
                if (body.Length + read > 65536) throw new ScrambleException("This event request is too large.");
                body.Write(buffer, 0, read);
            }
            string? json = NHNCrypt.Logic.NHNCrypt.DecryptRequest(Encoding.UTF8.GetString(body.ToArray()));
            var request = JObject.Parse(json ?? "", new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (request.Properties().GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new ScrambleException("Invalid event request.");
            if (request.GetValue("level5UserId", StringComparison.OrdinalIgnoreCase) is not JValue { Type: JTokenType.String } key ||
                string.IsNullOrWhiteSpace(key.Value<string>()) || key.Value<string>()!.Length > 256)
                throw new ScrambleException("An authenticated account is required.");
            string account = key.Value<string>()!;
            long now = clock();
            // Account authorization is performed by GameAccountRequestFilter on
            // every mapped route. No GDKey, device ID or private save is returned.
            var result = await requests.DispatchAsync(route, account, request, now);
            response = await project(route, account, request, result, now);
        }
        catch (ScrambleException error)
        {
            response = JObject.FromObject(new MsgBoxResponse(error.Message, "Christmas Scramble Battle"));
        }
        catch (Exception error) when (error is JsonException or FormatException or CryptographicException or ArgumentException)
        {
            response = JObject.FromObject(new MsgBoxResponse("Invalid event request. Please reopen the event.", "Christmas Scramble Battle"));
        }
        // Persistence failures propagate as server errors; do not report success
        // or serialize an exception that might contain account/storage details.
        var common = JObject.FromObject(new CommonResponse { ServerDate = checked(clock() * 1000) });
        common.Merge(response);
        response = common;
        await context.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(response.ToString(Formatting.None)));
    }
}
