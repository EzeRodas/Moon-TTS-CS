using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Core.Services;

/* File Structure:
        - DownloadManager(
            IModelRegistry modelRegistry,
            IModelDownloader modelDownloader,
            SettingsManager settingsManager)
        - GetAvailableModels() : IEnumerable<ModelMetadata>
        - GetEngines() : IReadOnlyList<EngineDescriptor>
        - RefreshEngines() : void
        - IsModelDownloaded(ModelId modelId) : bool
        - DownloadModelAsync(
            ModelId modelId,
            IProgress<double>? progress,
            CancellationToken cancellationToken) : Task<Result>
        - DeleteModel(ModelId modelId) : Result
        - TryResolveSafeFilePath(string baseDir, string relativeFileName, out string resolvedPath) : bool
*/

public class DownloadManager
{
    private readonly IModelRegistry _modelRegistry;
    private readonly IModelDownloader _modelDownloader;
    private readonly SettingsManager _settingsManager;

    /* Gets the values through dependency injection */
    public DownloadManager(
        IModelRegistry modelRegistry,
        IModelDownloader modelDownloader,
        SettingsManager settingsManager
    )
    {
        _modelRegistry = modelRegistry;
        _modelDownloader = modelDownloader;
        _settingsManager = settingsManager;
    }

    /* Returns all supported models */
    public IEnumerable<ModelMetadata> GetAvailableModels()
    {
        return _modelRegistry.GetAvailableModels();
    }

    /* Returns all installed engines and their descriptors */
    public IReadOnlyList<EngineDescriptor> GetEngines()
    {
        return _modelRegistry.GetEngines();
    }

    /* Re-scans the engines directory to pick up newly added or removed engine folders */
    public void RefreshEngines() => _modelRegistry.Refresh();

    /* Checks if all required model files exist safely within the engine directory */
    public bool IsModelDownloaded(ModelId modelId)
    {
        var metadata = _modelRegistry.GetModelMetadata(modelId);
        if (metadata == null || metadata.DownloadFiles.Count == 0)
            return false;

        string modelsDir = _settingsManager.GetModelDirectory(modelId);

        foreach (string expectedFileName in metadata.DownloadFiles.Keys)
        {
            if (!TryResolveSafeFilePath(modelsDir, expectedFileName, out string expectedPath) || !File.Exists(expectedPath))
            {
                return false;
            }
        }
        return true;
    }

    /* Manages the entire download process */
    public async Task<Result> DownloadModelAsync(
        ModelId modelId,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        /* Verifies the model is supported */
        var metadata = _modelRegistry.GetModelMetadata(modelId);
        if (metadata == null)
        {
            return Result.Failure(
                $"Model '{modelId}' is not provided by any installed engine."
            );
        }

        /* Gets the destination folder (one sub folder per engine) */
        string destinationFolder = _settingsManager.GetModelDirectory(modelId);
        Directory.CreateDirectory(destinationFolder);

        /* Commands the infrastructure to perform the download */
        return await _modelDownloader.DownloadModelAsync(
            metadata,
            destinationFolder,
            progress,
            cancellationToken
        );
    }

    public Result DeleteModel(ModelId modelId)
    {
        /* Checks the model is registered */
        var metadata = _modelRegistry.GetModelMetadata(modelId);
        if (metadata == null)
            return Result.Failure($"Model '{modelId}' is not provided by any installed engine.");

        string modelsDir = _settingsManager.GetModelDirectory(modelId);
        if (!Directory.Exists(modelsDir))
            return Result.Failure($"No files found for model '{modelId}'.");

        bool anyDeleted = false;

        /* Checks that the file to be deleted is not required by any other model
           (Ex. many models might share the same voice file, so unless all of them are deleted, it'll keep that
           shared file) */
        try
        {
            foreach (string fileName in metadata.DownloadFiles.Keys)
            {
                if (!TryResolveSafeFilePath(modelsDir, fileName, out string filePath) || !File.Exists(filePath))
                    continue;

                /* Filters to see if the other models share that key within their registry */
                bool isSharedWithDownloadedModel = _modelRegistry
                    .GetAvailableModels()
                    .Where(m => m.Id != modelId && m.Id.EngineId == modelId.EngineId)
                    .Where(m => IsModelDownloaded(m.Id))
                    .Any(m => m.DownloadFiles.ContainsKey(fileName));

                if (!isSharedWithDownloadedModel)
                {
                    File.Delete(filePath);
                    anyDeleted = true;
                }
            }
            if (!anyDeleted)
                return Result.Failure($"No files found for model '{modelId}'.");

            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to delete model files: {ex.Message}", ex);
        }
    }

    /* Resolves a relative model filename within baseDir and rejects traversal, backslashes, or rooted paths */
    private static bool TryResolveSafeFilePath(string baseDir, string relativeFileName, out string resolvedPath)
    {
        resolvedPath = string.Empty;

        if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(relativeFileName))
            return false;

        if (relativeFileName.Contains('\\') || Path.IsPathRooted(relativeFileName))
            return false;

        string fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(baseDir, relativeFileName));

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!candidate.StartsWith(fullBase, comparison))
            return false;

        resolvedPath = candidate;
        return true;
    }
}
