using System.IO.Compression;

namespace MMR_Tracker_Game_OOTMM.Exporting;

internal sealed class OOTMMSourceWorkspace : IDisposable
{
    private readonly string? temporaryDirectory;

    private OOTMMSourceWorkspace(string root, string? temporaryDirectory)
    {
        Root = root;
        this.temporaryDirectory = temporaryDirectory;
    }

    public string Root { get; }
    public string DataRoot => Path.Combine(Root, "data");

    public static OOTMMSourceWorkspace Open(string? requestedSource = null)
    {
        var repositoryRoot = FindRepositoryRoot();
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(requestedSource))
        {
            candidates.Add(Path.GetFullPath(requestedSource));
        }
        candidates.Add(Path.Combine(repositoryRoot, "GameSources", "OoTMM"));
        candidates.Add(Path.Combine(repositoryRoot, "OoTMM-master"));
        candidates.Add(Path.Combine(repositoryRoot, "OoTMM-master.zip"));

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(candidate))
            {
                return new OOTMMSourceWorkspace(FindSourceRoot(candidate), null);
            }
            if (!File.Exists(candidate) || !candidate.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var temporaryDirectory = Path.Combine(
                Path.GetTempPath(),
                "MMRTracker-OOTMM",
                $"{Path.GetFileNameWithoutExtension(candidate)}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(temporaryDirectory);
            ZipFile.ExtractToDirectory(candidate, temporaryDirectory);
            return new OOTMMSourceWorkspace(FindSourceRoot(temporaryDirectory), temporaryDirectory);
        }

        throw new DirectoryNotFoundException(
            "Could not find the OOTMM source. Select its directory/ZIP or clone it to GameSources/OoTMM.");
    }

    public static string FindRepositoryRoot()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "MMR Tracker V3.sln")))
                {
                    return directory.FullName;
                }
                directory = directory.Parent;
            }
        }
        throw new DirectoryNotFoundException("Could not locate the MMR Tracker repository root.");
    }

    private static string FindSourceRoot(string searchRoot)
    {
        if (IsSourceRoot(searchRoot))
        {
            return searchRoot;
        }

        var match = Directory.EnumerateDirectories(searchRoot, "*", SearchOption.AllDirectories)
            .FirstOrDefault(IsSourceRoot);
        return match ?? throw new DirectoryNotFoundException(
            $"'{searchRoot}' does not contain an OOTMM source tree with data/world and packages/core.");
    }

    private static bool IsSourceRoot(string path) =>
        Directory.Exists(Path.Combine(path, "data", "world")) &&
        Directory.Exists(Path.Combine(path, "packages", "core"));

    public void Dispose()
    {
        if (temporaryDirectory is null || !Directory.Exists(temporaryDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(temporaryDirectory, true);
        }
        catch (IOException)
        {
            // A failed cleanup must not discard a successfully generated tracker pack.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
