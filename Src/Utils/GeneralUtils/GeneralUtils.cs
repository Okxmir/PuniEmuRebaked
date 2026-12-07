using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Linq.Expressions;

namespace Puniemu.Src.Utils.GeneralUtils
{
    public static class GeneralUtils
    {
        public static async Task SendBadRequest(HttpContext ctx)
        {
            ctx.Response.Headers.ContentType = "text/plain";
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsync("Bad request");
        }

        public static T DeserializeGameDataToTypeAndCheckValidity<T>(string gamedataName)
        {
            T? output = JsonConvert.DeserializeObject<T>(DataManager.Logic.DataManager.GameDataManager!.GamedataCache[gamedataName]);
            if (output == null) throw new FormatException($"{gamedataName} static gamedata should be a(n) {typeof(T).FullName}");
            return output;
        }

        public static async Task AddTablesToResponse(IEnumerable<string> tables, Dictionary<string,object?> resultDictionary, bool isDownloadOnce, string gdkey = "", long? stageId = null)
        {
            var tableNames = tables.ToArray();
            Server.GameServer.Logic.StageFriendView? stageFriends = null;
            Dictionary<string, object>? userTables = null;

            if(isDownloadOnce && gdkey != string.Empty)
            {
                userTables = (await UserDataManager.Logic.UserDataManager.GetEntireUserData(gdkey))!;
            }
            // Login, map returns and ordinary battle results all use this table
            // adapter. An already connected player also needs the native event
            // notification once the round ends, not only after logging in again.
            if (!string.IsNullOrWhiteSpace(gdkey) && tableNames.Contains("ywp_user_event") &&
                Server.GameServer.Logic.Scramble.ScrambleRuntimeBattles.Current is { } currentScramble)
            {
                var scramble = userTables != null && userTables.TryGetValue(
                    Server.GameServer.Logic.Scramble.ScrambleSave.StorageTable, out var savedScramble) && savedScramble != null
                    ? JToken.FromObject(savedScramble).ToObject<Server.GameServer.Logic.Scramble.ScrambleSave>()!
                    : await currentScramble.ReadSaveAsync(gdkey);
                resultDictionary["responseCodeTeamEvent"] = Server.GameServer.Logic.Scramble.ScrambleRoundTransition.Notification(
                    currentScramble.Workflow.Calendar, scramble, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            foreach(var table in tableNames)
            {
                if (table == "ywp_user_steal_progress" && !string.IsNullOrWhiteSpace(gdkey) &&
                    Server.GameServer.Logic.Scramble.ScrambleRuntimeBattles.Current is { } christmas)
                {
                    resultDictionary[table] = await christmas.ProgressTableAsync(gdkey,
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(gdkey) &&
                    Server.GameServer.Logic.StageFriendData.IsDerivedTable(table))
                {
                    stageFriends ??= await Server.GameServer.Logic.StageFriendData.BuildAsync(
                        gdkey, stageId, includeRankings: tableNames.Contains(
                            Server.GameServer.Logic.StageFriendData.RankingTable));
                    resultDictionary[table] = table == Server.GameServer.Logic.StageFriendData.RankingTable
                        ? stageFriends.Rankings : (object)stageFriends.FriendStages;
                    continue;
                }
                string? tableText = null!;
                object? tableObj = new();
                if (table.StartsWith("ywp_user"))
                {
                    if (gdkey == "" || gdkey == null) continue;
                    if(isDownloadOnce && userTables != null)
                    {
                        // Older imported accounts may lack optional event tables.
                        // Match the individual-table path instead of failing the map response.
                        userTables.TryGetValue(table, out tableObj);
                    }
                    else
                    {
                        tableObj = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<object>(gdkey, table);
                    }
                }
                //Meaning it's constant
                else if (DataManager.Logic.DataManager.GameDataManager!.GamedataCache.TryGetValue(table, out string outData)) 
                {
                    tableText = Puniemu.Src.Server.GameServer.Logic.Scramble.ScrambleRuntimeFeature.PublicMasterJson(table, outData);
                }
                else
                {
                    Console.WriteLine("Table not found: " + table);
                    continue;
                }

                if (tableText != null)
                {
                    //if we can't deserialize json it means it's not a json and we store it as is
                    try
                    {
                        // If was cud structure, only send the data
                        tableObj = JsonConvert.DeserializeObject<object>(tableText);
                        try
                        {
                            var dict = ((JObject)tableObj!).ToObject<Dictionary<string, object>>()!;

                            if (dict!.ContainsKey("data"))
                            {
                                tableObj = dict["data"];
                            }
                            else if (dict.ContainsKey("tableData"))
                            {
                                tableObj = dict["tableData"];
                            }

                        }
                        catch
                        {
                            //Just continue everything as normal if it's not a dict
                        }
                        
                    }
                    catch
                    {
                        tableObj = tableText;
                    }
                }
                if (table == "ywp_user_event")
                    tableObj = Server.GameServer.Logic.UserEventWire.FromStored(tableObj);
                if (table == "ywp_user_map")
                    tableObj = Server.GameServer.Logic.Scramble.ScrambleRuntimeFeature.VisibleUserMaps(tableObj?.ToString());
                if (table == "ywp_user_stage")
                    tableObj = Server.GameServer.Logic.GlobalGlobuleEvent.VisibleUserStages(tableObj?.ToString());
                resultDictionary[table] = tableObj!;
            }
            await Server.SkinShop.SkinShopFeature.AddRankingVisualsAsync(resultDictionary);
        }
    }
}
