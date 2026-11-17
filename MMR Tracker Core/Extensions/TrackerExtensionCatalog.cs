using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.NetCode;
using System.Reflection;
using System.Runtime.Loader;

namespace MMR_Tracker_Core.Extensions;

/// <summary>
/// Discovers optional tracker capabilities without introducing compile-time dependencies
/// on any extension assembly.
/// </summary>
public sealed class TrackerExtensionCatalog
{
    private readonly IReadOnlyList<ITrackerExtension> extensions;

    private TrackerExtensionCatalog(
        IReadOnlyList<ITrackerExtension> extensions,
        IReadOnlyList<string> diagnostics)
    {
        this.extensions = extensions;
        Diagnostics = diagnostics;
    }

    public IReadOnlyList<string> Diagnostics { get; }

    public static TrackerExtensionCatalog Discover(params string[] searchDirectories)
    {
        var diagnostics = new List<string>();
        var assemblies = AppDomain.CurrentDomain.GetAssemblies()
            .Where(x => !x.IsDynamic)
            .GroupBy(x => x.FullName ?? x.GetName().Name ?? Guid.NewGuid().ToString(), StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);

        var directories = (searchDirectories.Length == 0
                ? DefaultSearchDirectories()
                : searchDirectories)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(Path.GetFullPath)
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var directory in directories)
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var name = AssemblyName.GetAssemblyName(path);
                    var key = name.FullName ?? name.Name ?? path;
                    if (!assemblies.ContainsKey(key))
                        assemblies[key] = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
                }
                catch (Exception exception)
                {
                    diagnostics.Add($"Could not inspect extension assembly '{path}': {exception.Message}");
                }
            }
        }

        var discovered = new List<ITrackerExtension>();
        foreach (var assembly in assemblies.Values)
        {
            foreach (var type in LoadableTypes(assembly, diagnostics))
            {
                if (type.IsAbstract || type.IsInterface || !typeof(ITrackerExtension).IsAssignableFrom(type) ||
                    type.GetConstructor(Type.EmptyTypes) is null) continue;
                try
                {
                    if (Activator.CreateInstance(type) is ITrackerExtension extension)
                        discovered.Add(extension);
                }
                catch (Exception exception)
                {
                    diagnostics.Add($"Could not create extension '{type.FullName}': {exception.GetBaseException().Message}");
                }
            }
        }

        return new TrackerExtensionCatalog(discovered.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray(), diagnostics);
    }

    public IReadOnlyList<T> All<T>() where T : class, ITrackerExtension =>
        extensions.OfType<T>().ToArray();

    public IReadOnlyList<T> ForPack<T>(LogicPackDefinition pack) where T : class, ILogicPackExtension =>
        All<T>().Where(x => x.Supports(pack)).ToArray();

    public IReadOnlyList<ITrackerConnectionModule> ConnectionModulesForPack(LogicPackDefinition pack)
    {
        var enabled = ForPack<ITrackerConnectionSetup>(pack)
            .SelectMany(x => x.BuiltInConnections).ToHashSet(StringComparer.Ordinal);
        return ForPack<ITrackerConnectionModule>(pack)
            .Where(module => module is not (CoopConnectionModule or MultiworldConnectionModule or ArchipelagoConnectionModule)
                || enabled.Contains(module.Id))
            .ToArray();
    }

    public TrackerConnection CreateConnection(
        ITrackerConnectionModule module, ITrackerConnectionHost host, Action<Action> dispatch)
    {
        var connection = module.Create(host, dispatch);
        foreach (var setup in ForPack<ITrackerConnectionSetup>(host.Pack))
            setup.ConfigureConnection(connection);
        return connection;
    }

    private static string[] DefaultSearchDirectories()
    {
        var root = AppContext.BaseDirectory;
        return [root, Path.Combine(root, "Extensions"), Path.Combine(root, "Plugins")];
    }

    private static IEnumerable<Type> LoadableTypes(Assembly assembly, ICollection<string> diagnostics)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            foreach (var loaderException in exception.LoaderExceptions.Where(x => x is not null))
                diagnostics.Add($"Could not load part of '{assembly.FullName}': {loaderException!.Message}");
            return exception.Types.Where(x => x is not null)!;
        }
        catch (Exception exception)
        {
            diagnostics.Add($"Could not inspect '{assembly.FullName}': {exception.Message}");
            return [];
        }
    }
}
