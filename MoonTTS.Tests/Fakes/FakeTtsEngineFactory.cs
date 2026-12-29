using System.Collections.Concurrent;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - FakeTtsEngineFactory (Class)
            - CreateHandler
            - CreateCalls
            - CreateAsync(ModelId modelId, CancellationToken cancellationToken) : Task<Result<ITtsEngine>>
*/

/* ITtsEngineFactory fake whose behavior is defined by CreateHandler; defaults to a new available FakeTtsEngine */
public sealed class FakeTtsEngineFactory : ITtsEngineFactory
{
    /* Handler producing the engine for each request */
    public Func<ModelId, CancellationToken, Task<Result<ITtsEngine>>> CreateHandler { get; set; } =
        (_, _) => Task.FromResult(Result<ITtsEngine>.Success(new FakeTtsEngine()));

    /* Every model id requested so far */
    public ConcurrentQueue<ModelId> CreateCalls { get; } = new();

    /* Records the request and delegates to the handler */
    public Task<Result<ITtsEngine>> CreateAsync(ModelId modelId, CancellationToken cancellationToken = default)
    {
        CreateCalls.Enqueue(modelId);
        return CreateHandler(modelId, cancellationToken);
    }
}
