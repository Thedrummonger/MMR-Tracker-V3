using System.Security.Cryptography;
using System.Text;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.Logic;

namespace MMR_Tracker_Game_MMR.Exporting;

public sealed class MmrPackExporter : ILogicPackExporter
{
    public string Id => "mmr.logic-pack";
    public string Name => "MMR Logic File";

    public LogicPackExportResult Export(LogicPackExportRequest request)
    {
        var source = request.SourcePath ?? "casual";
        var stock = source is "casual" or "glitched";
        var text = stock ? MmrSource.Resource(source + ".logic.json") : File.ReadAllText(source);
        var name = stock ? source : Path.GetFileNameWithoutExtension(source);
        var id = stock ? "mmr-" + source : "mmr-custom-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
        var pack = new MmrPackBuilder().Build(MmrLogicFile.Read(text), id, "MMR - " + name, source == "casual");
        var compiled = new LogicCompiler().Compile(new CompilationRequest(pack, new(), new()));
        if (!compiled.Success) throw new FormatException(string.Join(Environment.NewLine, compiled.Diagnostics));
        var output = Path.GetFullPath(request.OutputPath ?? "MMR-" + name + ".logicpack.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, LogicPackSerializer.Serialize(pack));
        return new(pack, output, [$"Converted {pack.Name}: {compiled.World!.LocationLogicEntries.Count} checks."]);
    }
}
