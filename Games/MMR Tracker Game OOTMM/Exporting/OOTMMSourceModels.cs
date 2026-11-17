namespace MMR_Tracker_Game_OOTMM.Exporting;

internal sealed class OOTMMWorldAreaSource
{
    public bool? boss { get; set; }
    public bool? age_change { get; set; }
    public string? dungeon { get; set; }
    public string? region { get; set; }
    public string? time { get; set; }
    public Dictionary<string, string>? exits { get; set; }
    public Dictionary<string, string>? events { get; set; }
    public Dictionary<string, string>? locations { get; set; }
    public Dictionary<string, string>? gossip { get; set; }
    public Dictionary<string, string>? stay { get; set; }
}

internal sealed class OOTMMEntranceSource
{
    public string? game { get; set; }
    public string? type { get; set; }
    public string[]? areas { get; set; }
    public string? reverse { get; set; }
}

internal sealed record OOTMMPoolSource(
    string Location,
    string Type,
    string Scene,
    string Item);

internal sealed record OOTMMSettingSource(
    string Key,
    string Name,
    string Category,
    string Type,
    string? Description,
    string? Default,
    long? Minimum,
    long? Maximum,
    IReadOnlyList<(string Value, string Name, string? Description)> Values);

internal sealed record OOTMMTrickSource(
    string Id,
    string Name,
    string? Description);
