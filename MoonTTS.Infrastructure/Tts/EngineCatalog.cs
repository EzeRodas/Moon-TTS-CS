using System.Text.Json;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Engine.Protocol;

namespace MoonTTS.Infrastructure.Tts;

/* File Structure:
        - EngineCatalog(IPathProvider? pathProvider)
        - EngineCatalog(string enginesDirectory)
        - GetAvailableModels() : IEnumerable<ModelMetadata>
        - GetEngines() : IReadOnlyList<EngineDescriptor>
        - GetModelMetadata(ModelId modelId) : ModelMetadata?
        - FindModel(string query) : ModelMetadata?
        - GetEngine(string engineId) : EngineDescriptor?
        - Refresh() : void
        - GetCachedEngines() : IReadOnlyList<EngineDescriptor>
        - ResolveEnginesDirectory() : string?
        - ScanEngines(string enginesDirectory) : IReadOnlyList<EngineDescriptor>
        - TryLoadEngine(string engineDirectory) : EngineDescriptor?
        - TryResolveExecutable(string engineDirectory, string executable) : string?
*/

/* Discovers installed engines by scanning "<data>/Moon-TTS/engines/<Name>/engine.json".
   Engines are never referenced by the host code; adding one only requires dropping its folder in place */
public class EngineCatalog : IModelRegistry
{
    private readonly IPathProvider _pathProvider;
    private readonly string? _enginesDirectoryOverride;
    private readonly Lock _cacheLock = new();
    private IReadOnlyList<EngineDescriptor>? _cachedEngines;

    /* Resolves the engines directory dynamically via the provided or default path provider */
    public EngineCatalog(IPathProvider? pathProvider = null)
    {
        _pathProvider = pathProvider ?? PlatformPathProvider.Default;
    }

    /* Scans the explicitly specified folder instead of querying the path provider */
    public EngineCatalog(string enginesDirectory)
    {
        _enginesDirectoryOverride = enginesDirectory;
        _pathProvider = PlatformPathProvider.Default;
    }

    /* Returns every model of every installed engine */
    public IEnumerable<ModelMetadata> GetAvailableModels() => GetCachedEngines().SelectMany(e => e.Models);

    /* Returns every installed engine and its descriptors */
    public IReadOnlyList<EngineDescriptor> GetEngines() => GetCachedEngines();

    /* Looks up a model by its exact id */
    public ModelMetadata? GetModelMetadata(ModelId modelId) =>
        modelId.IsUnselected ? null : GetAvailableModels().FirstOrDefault(m => m.Id == modelId);

    /* Resolves "<engine>/<model>" or an unambiguous model name, ignoring case */
    public ModelMetadata? FindModel(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;

        string trimmed = query.Trim();
        var models = GetAvailableModels().ToList();

        var exact = models.FirstOrDefault(m =>
            string.Equals(m.Id.ToString(), trimmed, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
            return exact;

        var byName = models
            .Where(m => string.Equals(m.Id.ModelName, trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return byName.Count == 1 ? byName[0] : null;
    }

    /* Looks up an installed engine by id */
    public EngineDescriptor? GetEngine(string engineId) =>
        GetCachedEngines().FirstOrDefault(e => string.Equals(e.Id, engineId, StringComparison.Ordinal));

    /* Re-scans the engines directory on disk to pick up newly added or removed engine folders */
    public void Refresh()
    {
        string? enginesDirectory = ResolveEnginesDirectory();
        var scanned = enginesDirectory == null
            ? Array.Empty<EngineDescriptor>()
            : ScanEngines(enginesDirectory);
        lock (_cacheLock)
        {
            _cachedEngines = scanned;
        }
    }

    /* Lazily scans and caches installed engine descriptors */
    private IReadOnlyList<EngineDescriptor> GetCachedEngines()
    {
        lock (_cacheLock)
        {
            if (_cachedEngines == null)
            {
                string? enginesDirectory = ResolveEnginesDirectory();
                _cachedEngines = enginesDirectory == null
                    ? Array.Empty<EngineDescriptor>()
                    : ScanEngines(enginesDirectory);
            }
            return _cachedEngines;
        }
    }

    /* Resolves the engines directory from the explicit override or dynamic path provider */
    private string? ResolveEnginesDirectory()
    {
        if (_enginesDirectoryOverride != null)
            return _enginesDirectoryOverride;

        var dirResult = _pathProvider.GetEnginesDirectory();
        if (dirResult.IsFailure)
        {
            AppLogger.Error("EngineCatalog", dirResult.ErrorMessage ?? "Failed to resolve engines directory.", dirResult.Exception);
            return null;
        }

        return dirResult.Value;
    }

    /* Loads every valid engine folder. Invalid manifests are reported and skipped so one broken engine
       never hides the others */
    private static IReadOnlyList<EngineDescriptor> ScanEngines(string enginesDirectory)
    {
        var engines = new List<EngineDescriptor>();
        if (!Directory.Exists(enginesDirectory))
            return engines;

        foreach (string engineDirectory in Directory.EnumerateDirectories(enginesDirectory).Order(StringComparer.Ordinal))
        {
            var engine = TryLoadEngine(engineDirectory);
            if (engine == null)
                continue;

            if (engines.Any(e => e.Id == engine.Id))
            {
                AppLogger.Warning("EngineCatalog", $"Skipping '{engineDirectory}': engine id '{engine.Id}' is already installed.");
                continue;
            }
            engines.Add(engine);
        }
        return engines;
    }

    /* Parses and validates one engine.json. Returns null when the folder is not a usable engine */
    private static EngineDescriptor? TryLoadEngine(string engineDirectory)
    {
        string manifestPath = Path.Combine(engineDirectory, EngineManifest.FileName);
        if (!File.Exists(manifestPath))
            return null;

        try
        {
            using var stream = File.OpenRead(manifestPath);
            var manifest = JsonSerializer.Deserialize(stream, EngineProtocolJsonContext.Default.EngineManifest);

            if (manifest == null
                || string.IsNullOrWhiteSpace(manifest.Id)
                || manifest.Id.Contains(ModelId.Separator)
                || string.IsNullOrWhiteSpace(manifest.Executable))
            {
                AppLogger.Warning("EngineCatalog", $"'{manifestPath}' needs a valid 'id' and 'executable'.");
                return null;
            }

            string? executablePath = TryResolveExecutable(engineDirectory, manifest.Executable);
            if (executablePath == null)
            {
                AppLogger.Warning("EngineCatalog", $"Skipping '{manifestPath}': executable '{manifest.Executable}' escapes the engine folder.");
                return null;
            }

            if (manifest.Models == null)
            {
                AppLogger.Warning("EngineCatalog", $"Skipping '{manifestPath}': 'models' must not be null.");
                return null;
            }

            if (manifest.Models.Any(m => m != null && !string.IsNullOrWhiteSpace(m.Id) && m.DownloadFiles == null))
            {
                AppLogger.Warning("EngineCatalog", $"Skipping '{manifestPath}': model 'downloadFiles' must not be null.");
                return null;
            }

            var models = manifest.Models
                .Where(m => m != null && !string.IsNullOrWhiteSpace(m.Id))
                .Select(m => new ModelMetadata(
                    new ModelId(manifest.Id, m.Id),
                    string.IsNullOrWhiteSpace(m.DisplayName) ? m.Id : m.DisplayName,
                    new Dictionary<string, string>(m.DownloadFiles),
                    m.Size,
                    m.RamUsage,
                    m.CpuUsage,
                    m.Languages,
                    FileChecksums: m.FileChecksums != null
                        ? new Dictionary<string, string>(m.FileChecksums, StringComparer.OrdinalIgnoreCase)
                        : null))
                .ToList();

            return new EngineDescriptor(
                manifest.Id,
                string.IsNullOrWhiteSpace(manifest.DisplayName) ? manifest.Id : manifest.DisplayName,
                engineDirectory,
                executablePath,
                models);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.Error("EngineCatalog", $"Failed to read '{manifestPath}'", ex);
            return null;
        }
    }

    /* Resolves the worker path relative to the engine folder while preventing path traversal and escaping symlinks */
    private static string? TryResolveExecutable(string engineDirectory, string executable)
    {
        string normalizedRoot = Path.GetFullPath(engineDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(engineDirectory, executable));

        StringComparison cmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!path.StartsWith(normalizedRoot, cmp))
            return null;

        if (OperatingSystem.IsWindows() && !File.Exists(path) && File.Exists(path + ".exe"))
            path += ".exe";

        try
        {
            FileSystemInfo? linkTarget = File.ResolveLinkTarget(path, returnFinalTarget: true);
            if (linkTarget != null)
            {
                string resolvedTarget = Path.GetFullPath(linkTarget.FullName);
                if (!resolvedTarget.StartsWith(normalizedRoot, cmp))
                    return null;
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            /* Non-existent executable path has no symlink target to escape via */
        }

        return path;
    }
}
