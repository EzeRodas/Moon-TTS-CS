using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - FakeTtsEngineProvider (Class)
            - EngineToReturn, CurrentEngine, CurrentModel, GetEngineCallCount
            - GetEngineAsync / SetEngineAsync / SwitchModelAsync / ReloadFromSettingsAsync
*/

/* ITtsEngineProvider fake that always hands out EngineToReturn */
public sealed class FakeTtsEngineProvider : ITtsEngineProvider
{
    private int _getEngineCallCount;

    /* Engine returned to every caller */
    public ITtsEngine EngineToReturn { get; set; }

    /* Number of GetEngineAsync calls */
    public int GetEngineCallCount => Volatile.Read(ref _getEngineCallCount);

    /* Creates the provider around an engine (defaults to a new available FakeTtsEngine) */
    public FakeTtsEngineProvider(ITtsEngine? engine = null)
    {
        EngineToReturn = engine ?? new FakeTtsEngine();
    }

    public ITtsEngine CurrentEngine => EngineToReturn;
    public ModelId CurrentModel { get; set; } = ModelId.Unselected;
    public event Action? OnEngineChanged;

    /* Counts the call and returns the configured engine */
    public Task<ITtsEngine> GetEngineAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _getEngineCallCount);
        return Task.FromResult(EngineToReturn);
    }

    /* Records the model and notifies listeners */
    public Task<Result> SetEngineAsync(ModelId modelId, CancellationToken cancellationToken = default)
    {
        CurrentModel = modelId;
        OnEngineChanged?.Invoke();
        return Task.FromResult(Result.Success());
    }

    /* Same as SetEngineAsync */
    public Task<Result> SwitchModelAsync(ModelId modelId, CancellationToken cancellationToken = default) =>
        SetEngineAsync(modelId, cancellationToken);

    /* No-op success */
    public Task<Result> ReloadFromSettingsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Success());
}
