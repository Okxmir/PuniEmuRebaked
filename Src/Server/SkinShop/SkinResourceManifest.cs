using System.Collections.Concurrent;
using System.Text.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.SkinShop;

public sealed record SkinResourceEntry(int Id, string Name, string Folder, int Version, string PackageVersion, string Sha256);
public sealed record SkinResources(int SchemaVersion, int Revision, SkinResourceEntry[] Resources);

// Cosmetic resources have no Yo-kai/skill/stat rows. Publish files first and
// replace this manifest last; existing resource references are left untouched.
public sealed class SkinResourceManifest(ConcurrentDictionary<string, string> cache, string root, ILogger logger)
{
    private readonly object gate = new();
    private DateTime attempted;
    private int revision;
    public void Refresh()
    {
        lock (gate)
        {
            var path = Path.Combine(root, "SkinShop/resources.json");
            if (!File.Exists(path)) return;
            var modified = File.GetLastWriteTimeUtc(path);
            if (modified == attempted) return;
            attempted = modified;
            try
            {
                var manifest = JsonSerializer.Deserialize<SkinResources>(File.ReadAllText(path), SkinCatalog.Json)
                    ?? throw new InvalidDataException("Empty skin resource manifest");
                if (manifest.SchemaVersion != 1 || manifest.Revision <= revision || manifest.Resources == null
                    || manifest.Resources.Length > 5000 || manifest.Resources.Any(r => r == null)) throw new InvalidDataException("Invalid skin resource revision");
                var table = JObject.Parse(cache["ywp_mst_version_resource"]);
                var rows = table.Value<string>("tableData")!.Split('*').Select(r => r.Split('|')).ToList();
                if (manifest.Resources.Select(r => r.Id).Distinct().Count() != manifest.Resources.Length
                    || manifest.Resources.Select(r => r.Name).Distinct().Count() != manifest.Resources.Length)
                    throw new InvalidDataException("Duplicate cosmetic resource");
                int available = 0;
                foreach (var item in manifest.Resources)
                {
                    if (item.Id < 9900000 || item.Id > 9999999 || item.Name != item.Id + ".ayd"
                        || item.Folder != "youkai/" || item.PackageVersion != "4.0.7" || item.Version <= 0
                        || item.Version > manifest.Revision || item.Sha256 == null || item.Sha256.Length != 64)
                        throw new InvalidDataException("Invalid cosmetic resource row");
                    var file = Path.Combine(root, "dataDownload", item.PackageVersion, item.Version.ToString(), item.Name);
                    // A missing older cosmetic must not prevent newly supplied
                    // resources from being published. Retain any existing row.
                    if (!File.Exists(file))
                    {
                        logger.LogWarning("Cosmetic archive unavailable; retaining existing reference: {Resource}", item.Name);
                        continue;
                    }
                    using var stream = File.OpenRead(file);
                    if (!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Cosmetic archive checksum mismatch: " + item.Name);
                    if (rows.Any(r => r.Length >= 2 && (r[0] == item.Id.ToString() || r[1] == item.Name)
                        && (r[0] != item.Id.ToString() || r[1] != item.Name))) throw new InvalidDataException("Cosmetic resource ID collision");
                    rows.RemoveAll(r => r.Length >= 2 && r[0] == item.Id.ToString());
                    rows.Add([item.Id.ToString(), item.Name, item.Folder, item.Version.ToString(), "1", item.PackageVersion, new FileInfo(file).Length.ToString()]);
                    available++;
                }
                if (available == 0) return;
                var nextVersion = Math.Max(manifest.Revision, checked(table.Value<int>("version") + 1));
                table["version"] = nextVersion.ToString();
                table["tableData"] = string.Join('*', rows.Select(r => string.Join('|', r)));
                var updates = new Dictionary<string, string> { ["ywp_mst_version_resource"] = table.ToString(Newtonsoft.Json.Formatting.None) };
                foreach (var name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
                {
                    if (!cache.TryGetValue(name, out var raw)) continue;
                    var master = JObject.Parse(raw);
                    master["version"] = Math.Max(nextVersion, checked(master.Value<int>("version") + 1)).ToString();
                    master["tableData"] = string.Join('*', master.Value<string>("tableData")!.Split('*')
                        .Select(r => r.StartsWith("ywp_mst_version_resource|") ? "ywp_mst_version_resource|" + nextVersion : r));
                    updates[name] = master.ToString(Newtonsoft.Json.Formatting.None);
                }
                var indexVersions = updates.Where(p => p.Key != "mstVersionMaster")
                    .ToDictionary(p => p.Key, p => JObject.Parse(p.Value).Value<string>("version")!);
                foreach (var name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
                {
                    if (!updates.TryGetValue(name, out var raw)) continue;
                    var master = JObject.Parse(raw);
                    master["tableData"] = string.Join('*', master.Value<string>("tableData")!.Split('*').Select(r =>
                    {
                        var fields = r.Split('|');
                        return fields.Length == 2 && indexVersions.TryGetValue(fields[0], out var version)
                            ? fields[0] + "|" + version : r;
                    }));
                    updates[name] = master.ToString(Newtonsoft.Json.Formatting.None);
                }
                if (cache.TryGetValue("mstVersionMaster", out var global) && int.TryParse(global, out int value))
                    updates["mstVersionMaster"] = Math.Max(value, nextVersion).ToString();
                // Advertise the version only after the complete resource table is ready.
                foreach (var update in updates) cache[update.Key] = update.Value;
                revision = manifest.Revision;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or Newtonsoft.Json.JsonException or ArgumentException or OverflowException)
            { logger.LogError("Skin resources rejected: {Reason}", ex.Message); }
        }
    }
}
