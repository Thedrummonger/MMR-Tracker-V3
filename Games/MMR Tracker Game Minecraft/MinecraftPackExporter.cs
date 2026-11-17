using System.Diagnostics;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.Logic;

namespace MMR_Tracker_Game_Minecraft;

public sealed class MinecraftPackExporter : ILogicPackExporter
{
    public string Id => "minecraft.logic-pack";
    public string Name => "Minecraft (NeoForge Archipelago)";

    public LogicPackExportResult Export(LogicPackExportRequest request)
    {
        var root = FindRepositoryRoot();
        var project = Path.Combine(root, "Games", "MMR Tracker Game Minecraft");
        var source = Path.GetFullPath(request.SourcePath ?? Path.Combine(root, "GameSources/NeoForgeAP/minecraft.apworld"));
        var output = Path.GetFullPath(request.OutputPath ?? Path.Combine(project, "Logic Packs/Minecraft.logicpack.json"));
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "py" : "python3")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (OperatingSystem.IsWindows()) start.ArgumentList.Add("-3");
        foreach (var argument in new[] { Path.Combine(project, "Tools/export_logic_pack.py"), source, "--output", output })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var messages = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Minecraft export failed:{Environment.NewLine}{errors.GetAwaiter().GetResult()}{messages.GetAwaiter().GetResult()}");

        var pack = LogicPackSerializer.Deserialize(File.ReadAllText(output));
        var compiled = new LogicCompiler().Compile(new(pack, new(), new()));
        if (!compiled.Success) throw new InvalidDataException(string.Join(Environment.NewLine, compiled.Diagnostics));
        return new(pack, output, messages.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "MMR Tracker V3.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate the MMR Tracker repository root.");
    }
}
