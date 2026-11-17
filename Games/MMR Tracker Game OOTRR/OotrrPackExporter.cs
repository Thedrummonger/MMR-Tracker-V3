using MMR_Tracker_Core;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.Logic;

namespace MMR_Tracker_Game_OOTRR;

/// <summary>Installs/exports the bundled pack through the normal exporter UI.</summary>
public sealed class OotrrPackExporter : ILogicPackExporter
{
    public string Id => "ootrr.logic-pack";
    public string Name => "OoTRR 0.6.2";
    public LogicPackExportResult Export(LogicPackExportRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.SourcePath))
            throw new ArgumentException("Regenerate source data with Tools/export_logic_pack.py; this exporter installs the bundled OoTRR 0.6.2 pack.", nameof(request));
        var pack = LogicPackSerializer.Deserialize(OotrrData.ReadText("OOTRR.logicpack.json"));
        var compilation = new LogicCompiler().Compile(new(pack, new(), new()));
        if (!compilation.Success) throw new InvalidDataException(string.Join(Environment.NewLine, compilation.Diagnostics));
        var output = Path.GetFullPath(request.OutputPath ?? Path.Combine("Logic Packs", "OOTRR.logicpack.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, LogicPackSerializer.Serialize(pack));
        return new(pack, output, ["OoTRR 0.6.2 native logic pack; source revision a32352f."]);
    }
}
