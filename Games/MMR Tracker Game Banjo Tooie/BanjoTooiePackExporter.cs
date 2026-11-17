using System.Diagnostics;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.Logic;

namespace MMR_Tracker_Game_Banjo_Tooie;

public sealed class BanjoTooiePackExporter : ILogicPackExporter
{
    public string Id => "banjo-tooie.logic-pack";
    public string Name => "Banjo-Tooie (Archipelago)";

    public LogicPackExportResult Export(LogicPackExportRequest request)
    {
        var root = FindRepositoryRoot();
        var project = Path.Combine(root, "Games", "MMR Tracker Game Banjo Tooie");
        var archipelago = Path.Combine(root, "GameSources/Archipelago");
        var source = Path.GetFullPath(request.SourcePath ?? Path.Combine(root, "GameSources/banjo_tooie.apworld"));
        var output = Path.GetFullPath(request.OutputPath ?? Path.Combine(project, "Logic Packs/BanjoTooie.logicpack.json"));
        var python = Path.Combine(archipelago, OperatingSystem.IsWindows() ? ".venv/Scripts/python.exe" : ".venv/bin/python");
        var start = new ProcessStartInfo(python)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { Path.Combine(project, "Tools/export_logic_pack.py"), archipelago, source, "--output", output })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var messages = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Banjo-Tooie export failed:{Environment.NewLine}{errors.GetAwaiter().GetResult()}{messages.GetAwaiter().GetResult()}");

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
