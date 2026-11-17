namespace MMR_Tracker_Core;

/// <summary>
/// Stores caller-defined states. Callers own serialization and restoration.
/// </summary>
public sealed class UndoRedo
{
    private int maxUndo = 10;

    public List<string> UndoStringList { get; } = [];
    public List<string> RedoStringList { get; } = [];

    public int MaxUndo
    {
        get => maxUndo;
        set
        {
            maxUndo = Math.Max(0, value);
            if (maxUndo == 0) Clear();
            else TrimUndo();
        }
    }

    public void Clear()
    {
        UndoStringList.Clear();
        RedoStringList.Clear();
    }

    public void SaveState(string previous)
    {
        RedoStringList.Clear();
        if (MaxUndo == 0)
        {
            UndoStringList.Clear();
            return;
        }
        UndoStringList.Add(previous);
        TrimUndo();
    }

    public bool SaveState(string previous, string current)
    {
        if (previous == current) return false;
        SaveState(previous);
        return true;
    }

    public bool DoUndo(string current, Func<string, bool> restore)
    {
        if (UndoStringList.Count == 0 || !restore(UndoStringList[^1])) return false;
        RedoStringList.Add(current);
        UndoStringList.RemoveAt(UndoStringList.Count - 1);
        return true;
    }

    public bool DoRedo(string current, Func<string, bool> restore)
    {
        if (RedoStringList.Count == 0 || !restore(RedoStringList[^1])) return false;
        UndoStringList.Add(current);
        RedoStringList.RemoveAt(RedoStringList.Count - 1);
        TrimUndo();
        return true;
    }

    private void TrimUndo()
    {
        var excess = UndoStringList.Count - MaxUndo;
        if (excess > 0) UndoStringList.RemoveRange(0, excess);
    }
}
