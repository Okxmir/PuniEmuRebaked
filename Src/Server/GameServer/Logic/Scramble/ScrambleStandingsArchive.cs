using Newtonsoft.Json;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Immutable final ranks, separate from live ranking caches and reward receipts.</summary>
public sealed class ScrambleStandingsArchive(string directory, ScrambleCalendar calendar)
{
    private readonly object _gate = new();

    public ScrambleStandingsSnapshot OpenOrCreate(int round, long now, Func<ScrambleStandingsSnapshot> calculate)
    {
        var phase = calendar.Round(round);
        if (now < phase.EndAt) throw new ScrambleException("The round has not closed yet.");
        string folder = Path.Combine(directory, calendar.StartedAt.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string destination = Path.Combine(folder, $"round-{round}.json");
        lock (_gate)
        {
            if (File.Exists(destination)) return Read(destination, round);
            var snapshot = calculate();
            Validate(snapshot, round);
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, $".round-{round}-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, leaveOpen: true))
                {
                    writer.Write(JsonConvert.SerializeObject(snapshot));
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                try { File.Move(temp, destination, overwrite: false); }
                catch (IOException) when (File.Exists(destination)) { }
                return Read(destination, round);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    private ScrambleStandingsSnapshot Read(string path, int round)
    {
        ScrambleStandingsSnapshot snapshot;
        try
        {
            snapshot = JsonConvert.DeserializeObject<ScrambleStandingsSnapshot>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Missing final ranks.");
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid final ranks. Restore the archive; do not reset it.", ex); }
        Validate(snapshot, round);
        return snapshot;
    }

    private void Validate(ScrambleStandingsSnapshot snapshot, int round)
    {
        if (snapshot.EventStartedAt != calendar.StartedAt || snapshot.Round != round ||
            snapshot.ClosedAt != calendar.Round(round).EndAt || snapshot.Teams is null || snapshot.Players is null ||
            snapshot.Teams.Count != 3 || snapshot.Teams.Select(t => t.Team).Order().SequenceEqual(new[] { 1, 2, 3 }) == false ||
            snapshot.Players.Select(p => p.UserId).Distinct(StringComparer.Ordinal).Count() != snapshot.Players.Count ||
            snapshot.Players.Any(p => string.IsNullOrWhiteSpace(p.UserId) || p.Team is < 1 or > 3 || p.Rank < 0 || p.Contribution < 0))
            throw new InvalidDataException("Final ranks do not belong to this Christmas round.");
    }
}
