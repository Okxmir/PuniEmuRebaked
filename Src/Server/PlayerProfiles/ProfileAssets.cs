using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Puniemu.Src.Server.SkinShop;

namespace Puniemu.Src.Server.PlayerProfiles;

public sealed partial class ProfileAssets(string root, Func<string> manifest)
{
    private readonly ConcurrentDictionary<string, byte[]> cache = new();
    private readonly object manifestGate = new();
    private string? manifestSource;
    private Dictionary<string, string[]> manifestRows = new(StringComparer.Ordinal);
    private static readonly Encoding TextureEncoding = CodePagesEncodingProvider.Instance.GetEncoding(932)!;
    private string[]? Resource(string name)
    {
        var source = manifest();
        lock (manifestGate)
        {
            if (!ReferenceEquals(source, manifestSource))
            {
                manifestRows = new(StringComparer.Ordinal);
                foreach (var row in source.Split('*').Select(s => s.Split('|')))
                    if (row.Length >= 6) manifestRows.TryAdd(Path.GetFileName(row[1]).Normalize(NormalizationForm.FormKC), row);
                manifestSource = source;
            }
            return manifestRows.GetValueOrDefault(name);
        }
    }
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$")] private static partial Regex FileName();
    public byte[] Read(string name)
    {
        if (!FileName().IsMatch(name) || name.Contains("..") || name.Length > 160) return [];
        // Only master-advertised game assets and the dedicated exported bundle.
        // An arbitrary path supplied by the browser can never become a file IO.
        var row = Resource(name);
        var path = row == null ? "" : Path.GetFullPath(Path.Combine(root, "dataDownload", row[5], row[3], row[1]));
        var dataRoot = Path.GetFullPath(Path.Combine(root, "dataDownload")) + Path.DirectorySeparatorChar;
        if (path.Length > 0 && !path.StartsWith(dataRoot, StringComparison.OrdinalIgnoreCase)) return [];
        if (!File.Exists(path)) path = Path.Combine(root, "PlayerProfiles", "assets", name);
        if (!File.Exists(path)) return [];
        var file = new FileInfo(path); if (file.Length > 8 * 1024 * 1024) return [];
        return cache.GetOrAdd(path + ":" + file.LastWriteTimeUtc.Ticks, _ => File.ReadAllBytes(path));
    }
    public byte[] Portrait(long id)
    {
        if (id is <= 0 or > 99999999) return [];
        var key = id.ToString();
        if (key.Length == 7 && key[0] is >= '3' and <= '8') key = "129129"[key[0] - '3'] + key[1..];
        var loose = Read("bl_" + key + ".png"); if (loose.Length > 0) return loose;
        foreach (var archive in new[] { "bl_" + key + ".ayd", key + ".ayd" })
        {
            var bytes = Read(archive); if (bytes.Length == 0) continue;
            try
            {
                using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                var entry = zip.Entries.FirstOrDefault(e => e.Name == "bl_" + key + ".png");
                if (entry == null || entry.Length > 4 * 1024 * 1024) continue;
                using var input = entry.Open(); using var output = new MemoryStream(); input.CopyTo(output); return output.ToArray();
            }
            catch (InvalidDataException) { }
        }
        return [];
    }
    public byte[] SkinPortrait(SkinDefinition skin)
    {
        var url = !string.IsNullOrEmpty(skin.Portrait) ? skin.Portrait
            : skin.Preview[..(skin.Preview.LastIndexOf('/') + 1)] + "wibwob.png";
        if (!Regex.IsMatch(url, @"^/eal/4\.0\.7/[0-9]+/skins/[a-z0-9_/-]+\.png$") || url.Contains("..")) return [];
        var dataRoot = Path.GetFullPath(Path.Combine(root, "dataDownload")) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(dataRoot, url[5..].Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(dataRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return [];
        var file = new FileInfo(path); if (file.Length > 4 * 1024 * 1024) return [];
        return cache.GetOrAdd(path + ":" + file.LastWriteTimeUtc.Ticks, _ => File.ReadAllBytes(path));
    }
    // FlashData native reader: layer length is an exclusive end frame, angles
    // are degrees, and sparse frames hold their last value (no tweening).
    public object? Effect(string name)
    {
        var bytes = Read(name); if (bytes.Length < 10) return null;
        try
        {
            using var br = new BinaryReader(new MemoryStream(bytes));
            int U16() { var a = br.ReadByte(); return a * 256 + br.ReadByte(); }
            float F32() { var b = br.ReadBytes(4); if (b.Length != 4) throw new EndOfStreamException(); Array.Reverse(b); return BitConverter.ToSingle(b); }
            var version = U16(); var fps = U16(); var width = U16(); var height = U16(); var count = U16();
            if (version is < 1 or > 2 || count > 1000 || width is < 1 or > 4096 || height is < 1 or > 4096) return null;
            var layers = new List<object>(); var duration = 1;
            for (var j = 0; j < count; j++)
            {
                br.ReadBytes(U16()); var length = U16();
                var texture = TextureEncoding.GetString(br.ReadBytes(U16()));
                if (version >= 2) br.ReadBytes(4);
                var frames = U16(); if (frames > 10000) return null;
                var values = new List<float[]>();
                for (var k = 0; k < frames; k++)
                {
                    var frame = new float[14]; frame[0] = U16();
                    for (var c = 1; c <= 8; c++) frame[c] = F32();
                    for (var c = 9; c < 14; c++) frame[c] = br.ReadByte();
                    if (frame.Any(v => !float.IsFinite(v))) return null;
                    values.Add(frame);
                }
                // The engine's loop ends at the largest layer end (length-1).
                // Keep flags as a compatibility alias for earlier profile JS.
                duration = Math.Max(duration, length - 1);
                var file = texture.Split('/').Last().Normalize(NormalizationForm.FormKC);
                if (FileName().IsMatch(file) && file.EndsWith(".png") && values.Count > 0)
                    layers.Add(new { texture = file, flags = length, duration = length, frames = values });
            }
            if (br.BaseStream.Position != bytes.Length) return null;
            return new { fps = Math.Clamp(fps, 1, 60), width, height, duration, layers };
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ArgumentException) { return null; }
    }
}
