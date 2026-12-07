using Newtonsoft.Json;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic;

public sealed class TerrorPointProgress
{
    public const string TableName = "server_terror_points_v1";

    [JsonProperty("points")]
    public int Points { get; set; }

    [JsonProperty("lifetimePoints")]
    public int LifetimePoints { get; set; }

    [JsonProperty("purchases")]
    public Dictionary<int, int> Purchases { get; set; } = new();

    public static async Task<TerrorPointProgress> LoadAsync(string gdkey) =>
        await UDM.GetYwpUserAsync<TerrorPointProgress>(gdkey, TableName)
        ?? new TerrorPointProgress();

    public async Task<string> SaveAsync(string gdkey)
    {
        await UDM.SetYwpUserAsync(gdkey, TableName, this);
        var events = new TableParser<YwpUserEvent>(
            await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_event") ?? "");
        ApplyToUserEvents(events);
        string encoded = events.ToString();
        await UDM.SetYwpUserAsync(gdkey, "ywp_user_event", encoded);
        return encoded;
    }

    // PuzzleEventData reads this row during loading without a null check.
    // Login must send it even for players who have never opened the shop.
    public void ApplyToUserEvents(TableParser<YwpUserEvent> events)
    {
        if (!TerrorEventData.IsEnabled)
        {
            events.Items.RemoveAll(row => HalloweenRetirement.IsEvent(row.EventId));
            return;
        }
        foreach(int eventId in TerrorPointData.EventIds)
        {
        var row = events.Items.FirstOrDefault(x => x.EventId == eventId);
        if (row == null)
        {
            row = new YwpUserEvent
            {
                EventId = eventId,
                EventNo = 1,
                ChanceTimeSec = "",
                ChanceTimeOpenFlg = "",
                GeneralStringValue1 = "",
                GeneralStringValue2 = "",
                GeneralStringValue3 = "",
                GeneralStringValue4 = "",
                GeneralStringValue5 = ""
            };
            events.AddItem(row);
        }
        row.EventNo = 1;
        row.GeneralIntValue1 = Points;
        row.GeneralIntValue2 = LifetimePoints;
        }
    }
}
