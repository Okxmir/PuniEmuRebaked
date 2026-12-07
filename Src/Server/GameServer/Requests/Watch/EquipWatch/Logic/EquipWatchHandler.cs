using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;
using Puniemu.Src.Server.GameServer.Requests.Watch.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.Watch.EquipWatch.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.TableParser.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.Watch.EquipWatch.Logic
{
    public static class EquipWatchHandler
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> AccountLocks = new();

        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Response.ContentType = "application/json";
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            string encryptedRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

            string requestJson = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encryptedRequest);
            var request = JsonConvert.DeserializeObject<EquipWatchRequest>(requestJson);
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Level5UserID) ||
                request.WatchId <= 0)
            {
                await SendMessageAsync(ctx, "Invalid watch request.");
                return;
            }

            SemaphoreSlim accountLock = AccountLocks.GetOrAdd(
                request.Level5UserID,
                static _ => new SemaphoreSlim(1, 1));
            await accountLock.WaitAsync();

            try
            {
                var userData = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(request.Level5UserID, "ywp_user_data");
                var userWatch = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<YwpUserWatch>>(
                        request.Level5UserID,
                        "ywp_user_watch") ?? [];
                YwpUserWatch? selectedWatch = userWatch.FirstOrDefault(
                    watch => watch.WatchID == request.WatchId);

                if (userData == null ||
                    selectedWatch == null ||
                    selectedWatch.WatchStatus != (int)WatchStatus.Unlocked)
                {
                    await SendMessageAsync(ctx, "This watch has not been created yet.");
                    return;
                }

                var decks = new TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(request.Level5UserID, "ywp_user_youkai_deck"));
                if (!DeckWatches.TryEquip(decks.Items, userWatch, userData, request.DeckId, request.WatchId))
                {
                    await SendMessageAsync(ctx, "Invalid team or unavailable watch.");
                    return;
                }

                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    request.Level5UserID, "ywp_user_youkai_deck", decks.ToString());

                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    request.Level5UserID,
                    "ywp_user_watch",
                    userWatch);
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    request.Level5UserID,
                    "ywp_user_data",
                    userData);
                await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(
                    request.Level5UserID);

                var response = new CommonWatchResponse
                {
                    YwpUserData = userData,
                    YwpUserWatch = userWatch,
                    YwpUserYoukaiDeck = decks.ToString(),
                };
                string responseJson = JsonConvert.SerializeObject(response);
                await ctx.Response.WriteAsync(
                    NHNCrypt.Logic.NHNCrypt.EncryptResponse(responseJson));
            }
            catch (Exception exception)
            {
                Console.WriteLine(
                    $"[EquipWatch] Failed for {request.Level5UserID}: {exception}");
                await SendMessageAsync(ctx, "Could not equip the watch.");
            }
            finally
            {
                accountLock.Release();
            }
        }

        private static async Task SendMessageAsync(HttpContext ctx, string message)
        {
            string responseJson = JsonConvert.SerializeObject(
                new MsgBoxResponse(message, "Error"));
            await ctx.Response.WriteAsync(
                NHNCrypt.Logic.NHNCrypt.EncryptResponse(responseJson));
        }
    }
}
