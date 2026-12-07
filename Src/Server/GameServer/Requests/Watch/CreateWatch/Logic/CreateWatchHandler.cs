using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.Watch.CreateWatch.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Requests.Watch.CreateWatch.Logic
{
    public static class CreateWatchHandler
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
            var request = JsonConvert.DeserializeObject<CreateWatchRequest>(requestJson);
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Level5UserID) ||
                request.WatchId <= 0)
            {
                await SendMessageAsync(ctx, "Invalid watch request.", "Error");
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
                var userItems = new TableParser<YwpUserItem>(
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                        request.Level5UserID,
                        "ywp_user_item"));

                YwpMstWatch? watchMaster = WatchCraftingManager.GetWatch(request.WatchId);
                IReadOnlyList<WatchManufactRequirement> requirements =
                    WatchCraftingManager.GetRequirements(request.WatchId);
                YwpUserWatch? watch = userWatch.FirstOrDefault(
                    entry => entry.WatchID == request.WatchId);

                if (userData == null || watchMaster == null || watch == null || requirements.Count == 0)
                {
                    await SendMessageAsync(ctx, "Watch not found.", "Error");
                    return;
                }

                // A repeated client request after a successful craft must not
                // consume the materials or money for a second time.
                if (watch.WatchStatus == (int)WatchStatus.Unlocked)
                {
                    await SendSuccessAsync(
                        ctx,
                        request.Level5UserID,
                        userData,
                        userWatch,
                        userItems);
                    return;
                }

                if (!WatchCraftingManager.HasAllItems(userItems, requirements))
                {
                    watch.WatchStatus = (int)WatchStatus.Locked;
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        request.Level5UserID,
                        "ywp_user_watch",
                        userWatch);
                    await SendMessageAsync(ctx, "Not enough items.", "Error");
                    return;
                }

                if (userData.YMoney < watchMaster.ManufactMoney)
                {
                    await SendMessageAsync(ctx, "Not enough Y-Money.", "Error");
                    return;
                }

                foreach (WatchManufactRequirement requirement in requirements)
                {
                    ItemManager.RemoveItem(
                        userItems,
                        requirement.ItemId,
                        requirement.ItemCount);
                }

                userData.YMoney -= watchMaster.ManufactMoney;
                watch.WatchStatus = (int)WatchStatus.Unlocked;
                watch.EquipFlag = 0;
                watch.ReadFlag = 0;

                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    request.Level5UserID,
                    "ywp_user_item",
                    userItems.ToString());
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    request.Level5UserID,
                    "ywp_user_watch",
                    userWatch);
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    request.Level5UserID,
                    "ywp_user_data",
                    userData);

                // Crafting consumes rare items. Persist it before responding so
                // a process restart cannot restore the ingredients.
                await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(
                    request.Level5UserID);

                await SendSuccessAsync(
                    ctx,
                    request.Level5UserID,
                    userData,
                    userWatch,
                    userItems);
            }
            catch (Exception exception)
            {
                Console.WriteLine(
                    $"[CreateWatch] Failed for {request.Level5UserID}: {exception}");
                await SendMessageAsync(ctx, "Could not create the watch.", "Error");
            }
            finally
            {
                accountLock.Release();
            }
        }

        private static async Task SendSuccessAsync(
            HttpContext ctx,
            string gdkey,
            YwpUserData userData,
            List<YwpUserWatch> userWatch,
            TableParser<YwpUserItem> userItems)
        {
            var response = new CreateWatchResponse
            {
                UserData = userData,
                UserWatch = userWatch,
                UserItem = userItems.ToString(),
            };
            string responseJson = JsonConvert.SerializeObject(response);
            await ctx.Response.WriteAsync(
                NHNCrypt.Logic.NHNCrypt.EncryptResponse(responseJson));
        }

        private static async Task SendMessageAsync(
            HttpContext ctx,
            string message,
            string title)
        {
            string responseJson = JsonConvert.SerializeObject(
                new MsgBoxResponse(message, title));
            await ctx.Response.WriteAsync(
                NHNCrypt.Logic.NHNCrypt.EncryptResponse(responseJson));
        }
    }
}
