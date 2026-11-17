using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MMR_Tracker_Game_OOTRR;

internal sealed class OotrrSeedDocument : IDisposable
{
    private readonly JsonDocument document;
    public JsonElement Root => document.RootElement;
    public string Seed => Root.GetProperty("seed").GetString()!;
    public string Settings => Root.GetProperty("settings").GetString()!;
    public string Checksum => Root.GetProperty("checksum").GetString()!;
    public SortedDictionary<string, string> Placements { get; }

    public OotrrSeedDocument(string text)
    {
        document = JsonDocument.Parse(text);
        try
        {
            if (Root.ValueKind != JsonValueKind.Object || Root.GetProperty("format").GetString() != "ootrr-seed" || Root.GetProperty("version").GetInt32() != 1)
                throw new FormatException("Expected an OoTRR .ootrr seed file (format version 1).");
            ValidateNoDuplicates(Root);
            var generator = Root.GetProperty("generator").GetString();
            if (generator != "ootrr-core 0.6.2") throw new FormatException($"This pack supports ootrr-core 0.6.2; the seed reports '{generator}'.");
            Placements = new(StringComparer.Ordinal);
            foreach (var p in Root.GetProperty("placements").EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(p.Name) || p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                    throw new FormatException("A seed placement has an empty location or item.");
                Placements.Add(p.Name, p.Value.GetString()!);
            }
            var canonical = new StringBuilder($"ootrr-seed\nversion\t1\nseed\t{Seed}\nsettings\t{Settings}\ngame\t{Root.GetProperty("game").GetString()}\n");
            foreach (var (location, reward) in Placements) canonical.Append($"P\t{location}\t{reward}\n");
            if (Root.TryGetProperty("shops", out var shops))
                foreach (var p in shops.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                {
                    var e = p.Value;
                    bool deal = e.TryGetProperty("deal", out var d) && d.GetBoolean();
                    canonical.Append($"S\t{p.Name}\t{e.GetProperty("item").GetString()}\t{e.GetProperty("price").GetInt64()}\t{(deal ? "true" : "false")}\t{(deal ? e.GetProperty("pool").GetString() : "")}\n");
                }
            if (Root.TryGetProperty("entrances", out var entrances))
                foreach (var p in entrances.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                    canonical.Append($"E\t{p.Name}\t{p.Value.GetString()}\n");
            var actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
            if (!StringComparer.OrdinalIgnoreCase.Equals(actual, Checksum)) throw new FormatException("OoTRR seed checksum does not match; the file was edited or damaged.");
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static void ValidateNoDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in value.EnumerateObject())
            {
                if (!seen.Add(p.Name)) throw new FormatException($"Repeated JSON field '{p.Name}' in OoTRR seed.");
                ValidateNoDuplicates(p.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) ValidateNoDuplicates(item);
    }

    public void Dispose() => document.Dispose();
}
