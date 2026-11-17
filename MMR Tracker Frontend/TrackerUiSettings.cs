using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using MMR_Tracker_Core.NetCode;

namespace MMR_Tracker_Frontend
{
    public enum TrackerUiLayout
    {
        Vertical,
        Horizontal,
        Compact,
    }

    public enum TrackerDisplayList
    {
        Locations,
        Checked,
        Entrances,
    }

    [Serializable]
    public sealed class TrackerUiOptions
    {
        public bool CheckForUpdate { get; set; } = true;
        public bool CheckHintMarkItem { get; set; } = true;
        public bool CompressSave { get; set; } = true;
        public bool ShowUnavailableMarkedLocations { get; set; } = true;
        public bool SeperateUnavailableMarkedLocations { get; set; } = true;
        public bool ShowMacroExitsPathfinder { get; set; }
        public bool ShowRedundantPathfinder { get; set; }
        public bool AutoCheckCoupleEntrances { get; set; } = true;
        public bool EntranceRandoFeatures { get; set; } = true;
        public int MaxUndo { get; set; } = 10;
        public TrackerDisplayList? ShowOptionsInListBox { get; set; }
        public TrackerWebOptions Web { get; set; } = new();
        public HashSet<string> MinimizedHeaders { get; set; } =
            new(StringComparer.Ordinal) { "Hidden Locations:::Locations" };
        public TrackerWinFormOptions WinformData { get; set; } = new();

        public TrackerUiOptions Copy() => JsonSerializer.Deserialize<TrackerUiOptions>(
            JsonSerializer.Serialize(this, TrackerUiOptionsStore.JsonOptions),
            TrackerUiOptionsStore.JsonOptions) ?? new TrackerUiOptions();

        public TrackerUiOptions ToggleUpdateCheck(bool value) { CheckForUpdate = value; return this; }
        public TrackerUiOptions ToggleHintMarkItem(bool value) { CheckHintMarkItem = value; return this; }
        public TrackerUiOptions ToggleCompressSave(bool value) { CompressSave = value; return this; }
        public TrackerUiOptions ToggleShowUnavailableMarked(bool value) { ShowUnavailableMarkedLocations = value; return this; }
        public TrackerUiOptions ToggleSeperateUnavailableMarked(bool value) { SeperateUnavailableMarkedLocations = value; return this; }
        public TrackerUiOptions TogglePathfinderMacros(bool value) { ShowMacroExitsPathfinder = value; return this; }
        public TrackerUiOptions ToggleRedundantPaths(bool value) { ShowRedundantPathfinder = value; return this; }
        public TrackerUiOptions ToggleCheckCoupled(bool value) { AutoCheckCoupleEntrances = value; return this; }
        public TrackerUiOptions ToggleEntranceFeatures(bool value) { EntranceRandoFeatures = value; return this; }
        public TrackerUiOptions SetUILayout(TrackerUiLayout value) { WinformData.UILayout = value; return this; }
        public TrackerUiOptions SetEntryTooltip(bool value) { WinformData.ShowEntryNameTooltip = value; return this; }
        public TrackerUiOptions SetFont(string value) { WinformData.FormFont = value; return this; }

        public TrackerUiOptions SetColumnSize(float value)
        {
            WinformData.ColumnSize = Math.Clamp(value, 20F, 80F);
            return this;
        }

        public TrackerUiOptions SetRowSize(float value)
        {
            WinformData.RowSize = Math.Clamp(value, 20F, 80F);
            return this;
        }

        public TrackerUiOptions SetMaxUndos(int value)
        {
            MaxUndo = Math.Max(0, value);
            return this;
        }
    }

    [Serializable]
    public sealed class TrackerWinFormOptions
    {
        public string FormFont { get; set; } = string.Empty;
        public TrackerUiLayout UILayout { get; set; } = TrackerUiLayout.Vertical;
        public float RowSize { get; set; } = 50F;
        public float ColumnSize { get; set; } = 50F;
        public bool ShowEntryNameTooltip { get; set; } = true;
    }

    [Serializable]
    public sealed class TrackerWebOptions
    {
        public string ModuleId { get; set; } = "coop";
        public Dictionary<string, TrackerConnectionOptions> Connections { get; set; } = new();
    }

    public static class TrackerUiOptionsStore
    {
        internal static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
        };

        public static string OptionsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MMRTracker",
            "options.txt");

        public static TrackerUiOptions Read(bool writeIfUnreadable = true)
        {
            var options = new TrackerUiOptions();
            var valid = false;
            if (File.Exists(OptionsPath))
            {
                try
                {
                    options = JsonSerializer.Deserialize<TrackerUiOptions>(File.ReadAllText(OptionsPath), JsonOptions)
                        ?? new TrackerUiOptions();
                    valid = true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Could not parse UI options: {ex.Message}");
                }
            }

            if (!valid && writeIfUnreadable) Write(options);
            return options;
        }

        public static TrackerUiOptions Write(TrackerUiOptions options)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OptionsPath)!);
            File.WriteAllText(OptionsPath, JsonSerializer.Serialize(options, JsonOptions));
            return options;
        }
    }

    public sealed record TrackerDivider(string Text)
    {
        public override string ToString() => Text;
    }
}

