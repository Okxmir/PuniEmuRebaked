using Puniemu.Src.Server.GameServer.Requests.GameEnd;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;

namespace Puniemu.Src.Server.CustomAuth.Requests.Link.Logic
{
    public class InitAccountActionHandler
    {
        public static async Task HandleAsync(HttpContext ctx, bool isLink)
        {
            ctx.Response.ContentType = "application/json";

            string userid = ctx.Request.Query["userId"].ToString().Trim();
            string rawEmail = ctx.Request.Query["email"].ToString();

            if (string.IsNullOrWhiteSpace(userid) ||
                !AuthManager.TryNormalizeEmail(rawEmail, out string email))
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsync(
                    Newtonsoft.Json.JsonConvert.SerializeObject(new
                    {
                        success = false,
                        message = "Invalid user or email address."
                    }));
                return;
            }

            var gdkey = await UserDataManager.Logic.UserDataManager.GetGdkeyFromUserId(userid);

            if (gdkey == string.Empty)
            {
                ctx.Response.StatusCode = 404;
                await ctx.Response.WriteAsync(
                    Newtonsoft.Json.JsonConvert.SerializeObject(new
                    {
                        success = false,
                        message = "Save not found."
                    }));
                return;
            }

            var acc = await UserDataManager.Logic.UserDataManager.GetAccountFromGdkeyAsync(gdkey);

            if (acc == null)
            {
                ctx.Response.StatusCode = 404;
                await ctx.Response.WriteAsync(
                    Newtonsoft.Json.JsonConvert.SerializeObject(new
                    {
                        success = false,
                        message = "Save not found."
                    }));
                return;
            }

            var udkey = acc.Udkey;
            if (string.IsNullOrWhiteSpace(udkey))
            {
                ctx.Response.StatusCode = 409;
                await ctx.Response.WriteAsync(
                    Newtonsoft.Json.JsonConvert.SerializeObject(new
                    {
                        success = false,
                        message = "This save is not attached to a device."
                    }));
                return;
            }

            // Generate the code
            AuthManager.CleanupExpiredCodes();
            int code;
            do
            {
                code = Random.Shared.Next(100000, 1000000);
            }
            while (AuthManager.CodeCache.ContainsKey(code));

            // Store for 15 minutes
            AuthManager.CodeCache[code] = (
                email,
                isLink,
                udkey,
                gdkey,
                DateTime.UtcNow.AddMinutes(15)
            );

            try
            {
                await AuthManager.SendCodeEmail(email, code);
            }
            catch (Exception exception)
            {
                AuthManager.CodeCache.TryRemove(code, out _);
                Console.WriteLine(
                    $"[AccountLink] Could not send confirmation email: {exception.Message}");
                ctx.Response.StatusCode = 502;
                await ctx.Response.WriteAsync(
                    Newtonsoft.Json.JsonConvert.SerializeObject(new
                    {
                        success = false,
                        message = "The confirmation email could not be sent."
                    }));
                return;
            }

            ctx.Response.StatusCode = 200;
            await ctx.Response.WriteAsync(
                Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    success = true,
                    expiresInSeconds = 900
                }));
        }      
    }
}
