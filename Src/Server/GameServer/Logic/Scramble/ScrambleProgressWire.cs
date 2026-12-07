using Newtonsoft.Json;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Native UserStealProgress JSON contract, not the private persisted expedition.</summary>
public sealed class ScrambleProgressWire
{
    public static Newtonsoft.Json.Linq.JArray Table(ScrambleSave save, long now,
        Func<ScrambleExpedition, string>? expeditionDeck = null) => new(save.TargetTribes.OrderBy(p => p.Key).Select(p =>
            save.Expeditions.TryGetValue(p.Key, out var trip) && !trip.Claimed && !trip.Cancelled
                ? Newtonsoft.Json.Linq.JToken.FromObject(Expedition(trip, now, expeditionDeck?.Invoke(trip) ??
                    string.Join('*', trip.YoukaiIds.Select(id => $"{id}|0|0"))))
                : Newtonsoft.Json.Linq.JToken.FromObject(Idle(p.Key, p.Value))));

    [JsonProperty("stealPointId")] public int PointId { get; init; }
    [JsonProperty("targetBreedType")] public int TargetTribe { get; init; }
    [JsonProperty("finishSec")] public int TotalSeconds { get; init; }
    [JsonProperty("remainSec")] public int RemainingSeconds { get; init; }
    [JsonProperty("stealStatus")] public int Status { get; init; }
    [JsonProperty("deckInfo")] public string DeckInfo { get; init; } = "";
    [JsonProperty("watchId")] public int WatchId { get; init; }

    public static ScrambleProgressWire Idle(int pointId, int targetTribe) => new()
    {
        PointId = pointId, TargetTribe = targetTribe
    };

    public static ScrambleProgressWire Expedition(ScrambleExpedition trip, long now, string serverDeckInfo)
    {
        if (trip.Claimed || trip.Cancelled) return Idle(trip.PointId, trip.TargetBreed);
        if (trip.DurationSeconds <= 0 || trip.FinishAt != trip.StartedAt + trip.DurationSeconds)
            throw new ScrambleException("Invalid persisted expedition timer.");
        string[] entries = serverDeckInfo.Split('*', StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length != trip.YoukaiIds.Length || entries.Length is < 1 or > 5)
            throw new ScrambleException("Invalid expedition deck representation.");
        var ids = new List<long>();
        foreach (string row in entries)
        {
            string[] fields = row.Split('|');
            if (fields.Length != 3 || !long.TryParse(fields[0], out long id) ||
                !int.TryParse(fields[1], out _) || !int.TryParse(fields[2], out _))
                throw new ScrambleException("The native expedition deck requires three integer fields.");
            ids.Add(id);
        }
        if (!ids.SequenceEqual(trip.YoukaiIds)) throw new ScrambleException("Expedition deck does not match its reserved roster.");
        return new()
        {
            PointId = trip.PointId, TargetTribe = trip.TargetBreed,
            // StealManager::loadUserData copies finishSec as total duration. The
            // client subtracts elapsed time from remainSec locally. Neither field
            // contains a UNIX timestamp; the absolute deadline stays server-only.
            TotalSeconds = trip.DurationSeconds,
            RemainingSeconds = checked((int)Math.Clamp(trip.FinishAt - now, 0, trip.DurationSeconds)),
            Status = 1, DeckInfo = serverDeckInfo, WatchId = trip.WatchId
        };
    }
}
