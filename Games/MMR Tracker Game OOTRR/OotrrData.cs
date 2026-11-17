using System.Text.Json;

namespace MMR_Tracker_Game_OOTRR;

internal static class OotrrData
{
    private static readonly Lazy<JsonDocument> Source = new(() => Read("Data.SourceMetadata.json"));
    private static readonly Lazy<JsonDocument> Schema = new(() => Read("Data.SettingsSchema.json"));
    public static JsonElement Metadata => Source.Value.RootElement;
    public static JsonElement Settings => Schema.Value.RootElement.GetProperty("settings");

    public static string ReadText(string suffix)
    {
        var assembly = typeof(OotrrData).Assembly;
        var name = assembly.GetManifestResourceNames().Single(x => x.EndsWith(suffix, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static JsonDocument Read(string suffix) => JsonDocument.Parse(ReadText(suffix));
}
