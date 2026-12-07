using Newtonsoft.Json;
using Puniemu.Src.Server.CustomAuth;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.Rename.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.SerialConfirm.DataClasses;
using System.Buffers;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Requests.SerialConfirm.Logic
{
    public class SerialConfirmHandler
    {
        //NOTE: this is not an implementation of the actual serialConfirm.
        //in WWR, we are using serialConfirm as the auth gateway
        //this the auth logic, the true serialConfirm will be implemented later and you will be able to toggle between the 2
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<SerialConfirmRequest>(requestJsonString!);
            ctx.Response.ContentType = "application/json";

            if (deserialized == null ||
                string.IsNullOrWhiteSpace(deserialized.SerialCode) ||
                string.IsNullOrWhiteSpace(deserialized.DeviceId))
            {
                await WriteMessageAsync(
                    ctx,
                    "Invalid confirmation request.",
                    "Error");
                return;
            }

            if (!int.TryParse(deserialized.SerialCode.Trim(), out int code))
            {
                await WriteMessageAsync(
                    ctx,
                    "Invalid code. It must contain only numbers.",
                    "Error");
                return;
            }

            AuthManager.CleanupExpiredCodes();
            if (!AuthManager.CodeCache.TryGetValue(code, out var val))
            {
                await WriteMessageAsync(
                    ctx,
                    "This code is invalid or has expired.",
                    "Error");
                return;
            }

            if (DateTime.UtcNow > val.expires)
            {
                AuthManager.CodeCache.TryRemove(code, out _);
                await WriteMessageAsync(
                    ctx,
                    "This code has expired. Request a new one.",
                    "Error");
                return;
            }

            if (!string.Equals(
                    val.udkey,
                    deserialized.DeviceId,
                    StringComparison.Ordinal))
            {
                await WriteMessageAsync(
                    ctx,
                    "This code belongs to another device.",
                    "Error");
                return;
            }

            try
            {
                // A confirmation code is single-use for both linking and
                // restoring, preventing a completed action from being replayed.
                AuthManager.CodeCache.TryRemove(code, out _);

                if (val.isLink)
                {
                    // Make sure the latest in-memory version of the save is in
                    // Supabase before its device is linked to the email.
                    await UserDataManager.Logic.UserDataManager
                        .FlushAccountNowAsync(val.gdkey);
                    await UserDataManager.Logic.UserDataManager
                        .AddOrEditEmail(val.email, val.udkey);
                    await WriteMessageAsync(
                        ctx,
                        "Save successfully linked to this email.",
                        "Success");
                    return;
                }

                var linkedData = await UserDataManager.Logic.UserDataManager
                    .GetDataByMail(val.email);
                if (linkedData == null ||
                    string.IsNullOrWhiteSpace(linkedData.CurrentUdkey))
                {
                    await WriteMessageAsync(
                        ctx,
                        "No save is linked to this email.",
                        "Error");
                    return;
                }

                string oldUdkey = linkedData.CurrentUdkey;
                string newUdkey = val.udkey;
                if (string.Equals(
                        oldUdkey,
                        newUdkey,
                        StringComparison.Ordinal))
                {
                    await WriteMessageAsync(
                        ctx,
                        "This save is already connected to this device.",
                        "Error");
                    return;
                }

                await UserDataManager.Logic.UserDataManager
                    .TransferGdkeys(oldUdkey, newUdkey);
                await UserDataManager.Logic.UserDataManager
                    .AddOrEditEmail(val.email, newUdkey);
                await WriteMessageAsync(
                    ctx,
                    "Cloud save restored on this device.\nPlease restart the game.",
                    "Success");
            }
            catch (Exception exception)
            {
                Console.WriteLine(
                    $"[AccountLink] Confirmation failed: {exception}");
                await WriteMessageAsync(
                    ctx,
                    "The account action failed. Please request a new code and try again.",
                    "Error");
            }
        }

        private static async Task WriteMessageAsync(
            HttpContext ctx,
            string message,
            string title)
        {
            var response = new MsgBoxResponse(message, title);
            await ctx.Response.WriteAsync(
                NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                    JsonConvert.SerializeObject(response)));
        }
    }
}
