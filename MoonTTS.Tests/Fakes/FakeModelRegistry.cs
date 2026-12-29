using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - FakeModelRegistry (Class)
            - Engines, Models, RefreshCount
            - GetAvailableModels / GetEngines / GetModelMetadata / FindModel / GetEngine / Refresh
*/

/* IModelRegistry fake backed by plain lists */
public sealed class FakeModelRegistry : IModelRegistry
{
    /* Installed engines */
    public List<EngineDescriptor> Engines { get; } = new();

    /* Offered models */
    public List<ModelMetadata> Models { get; } = new();

    /* Number of Refresh calls */
    public int RefreshCount { get; private set; }

    /* Returns every model */
    public IEnumerable<ModelMetadata> GetAvailableModels() => Models;

    /* Returns every engine */
    public IReadOnlyList<EngineDescriptor> GetEngines() => Engines;

    /* Looks up a model by exact id */
    public ModelMetadata? GetModelMetadata(ModelId modelId) =>
        modelId.IsUnselected ? null : Models.FirstOrDefault(m => m.Id == modelId);

    /* Looks up a model by "<engine>/<model>" ignoring case */
    public ModelMetadata? FindModel(string query) =>
        Models.FirstOrDefault(m => string.Equals(m.Id.ToString(), query, StringComparison.OrdinalIgnoreCase));

    /* Looks up an engine by id */
    public EngineDescriptor? GetEngine(string engineId) =>
        Engines.FirstOrDefault(e => e.Id == engineId);

    /* Counts the refresh */
    public void Refresh() => RefreshCount++;
}
