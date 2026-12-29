using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - FakeModelDownloader (Class)
            - OnDownloadAsync, CallCount, LastModel, LastDestinationFolder, LastProgress, LastCancellationToken
            - DownloadModelAsync(...) : Task<Result>
*/

/* IModelDownloader fake recording its arguments */
public sealed class FakeModelDownloader : IModelDownloader
{
    /* Overrides the default success result when set */
    public Func<ModelMetadata, string, IProgress<double>?, CancellationToken, Task<Result>>? OnDownloadAsync { get; set; }

    /* Number of calls */
    public int CallCount { get; private set; }

    /* Model of the last call */
    public ModelMetadata? LastModel { get; private set; }

    /* Destination folder of the last call */
    public string? LastDestinationFolder { get; private set; }

    /* Progress sink of the last call */
    public IProgress<double>? LastProgress { get; private set; }

    /* Token of the last call */
    public CancellationToken LastCancellationToken { get; private set; }

    /* Records the call and delegates to the handler */
    public Task<Result> DownloadModelAsync(
        ModelMetadata model,
        string destinationFolder,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        CallCount++;
        LastModel = model;
        LastDestinationFolder = destinationFolder;
        LastProgress = progress;
        LastCancellationToken = cancellationToken;

        return OnDownloadAsync != null
            ? OnDownloadAsync(model, destinationFolder, progress, cancellationToken)
            : Task.FromResult(Result.Success());
    }
}
