using MMR_Tracker_Core.Logic;

namespace MMR_Tracker_Core.TrackerObjects;

public sealed record HintTrackingChange(HintObject Hint, CheckState State, string? Text);

/// <summary>A hint check with recorded/imported text and parsed claims, not an item-awarding location.</summary>
public sealed class HintObject : CheckableLocation
{
    internal HintObject(TrackerInstance Parent, string ID, string Name,
        IReadOnlyList<CompiledLogicEntry> LogicEntries) : base(Parent, ID, Name, LogicEntries) { }

    public override RandomizedState RandomizedState
    {
        get => base.RandomizedState;
        set => base.RandomizedState = value == RandomizedState.Randomized ? RandomizedState.Randomized : RandomizedState.ForcedJunk;
    }
    public string? HintText { get; set; }
    public string? SpoilerHintText { get; internal set; }
    public string? GetKnownHintText() => CheckState == CheckState.Unchecked ? null : HintText ?? SpoilerHintText;
    /// <summary>Location ID to item ID claims supplied by the game's hint reader.</summary>
    public IReadOnlyDictionary<string, string> ParsedHintData { get; internal set; } = new Dictionary<string, string>();
}
