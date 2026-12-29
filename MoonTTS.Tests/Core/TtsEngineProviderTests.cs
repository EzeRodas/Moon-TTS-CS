using System.Runtime.CompilerServices;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - TtsEngineProviderTests (Class)
            - TtsEngineProviderTests()
            - Dispose() : void
            - CreateProvider(bool withDownloadManager, bool withRegistry) : TtsEngineProvider
            - CreateModelMetadata(ModelId model) : ModelMetadata
            - WaitUntilAsync(Func<bool> condition) : Task
            - CurrentEngine_Initially_IsUnavailableAndCurrentModelIsUnselected()
            - GetEngineAsync_FirstCall_LoadsActiveModelFromAppConfigAndRaisesOnEngineChanged()
            - GetEngineAsync_SecondCall_ReturnsCachedEngineWithoutReloading()
            - GetEngineAsync_ConcurrentCallers_InvokesFactoryOnce()
            - GetEngineAsync_AfterTransientFactoryFailure_RetriesOnNextCall()
            - SetEngineAsync_WithAvailableEngine_ReplacesCurrentEngineAndRaisesOnEngineChanged()
            - SetEngineAsync_WhenReplacingEngine_DisposesPreviousEngineOffThread()
            - SwitchModelAsync_WhenReplacingEngine_DisposesPreviousEngineOffThread()
            - SetEngineAsync_WithUnavailableNonUnselectedCandidate_DisposesCandidateAndKeepsActiveEngine()
            - SetEngineAsync_WithUnavailableEngineForUnselectedModel_Succeeds()
            - SetEngineAsync_WhenFactoryFails_ReturnsFailureAndKeepsActiveEngine()
            - SetEngineAsync_WhenFactoryReturnsSuccessWithNullEngine_ReturnsFailureAndKeepsActiveEngine()
            - SetEngineAsync_FromInitialEmptyEngine_DoesNotThrowAndActivatesRealEngine()
            - SetEngineAsync_WhenPreviousEngineDisposeThrows_SucceedsAndKeepsNewEngine()
            - SwitchModelAsync_WithModelMissingFromRegistry_ReturnsFailureWithoutLoading()
            - SwitchModelAsync_WithModelNotDownloaded_ReturnsFailureWithoutLoading()
            - SwitchModelAsync_WithDownloadedModel_ActivatesEngineAndSavesActiveModel()
            - SwitchModelAsync_ToUnselected_SkipsValidationAndSavesUnselected()
            - SwitchModelAsync_WithoutRegistryOrDownloadManager_SkipsValidation()
            - SwitchModelAsync_WhenEngineLoadFails_DoesNotSaveActiveModel()
            - ReloadFromSettingsAsync_WithActiveModelInConfig_LoadsThatModel()
            - Dispose_WithActiveEngine_DisposesEngineAndIsIdempotent()
            - Dispose_WithoutLoadedEngine_DoesNotThrow()
            - ThrowingDisposeEngine (Private Class)
*/

/* Unit tests for TtsEngineProvider lazy loading, engine swapping, model switching and disposal */
public sealed class TtsEngineProviderTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly ModelId KokoroV1 = new("kokoro", "v1");
    private static readonly ModelId KokoroV2 = new("kokoro", "v2");

    private readonly TestPathProvider _paths = new();
    private readonly InMemoryConfigurationRepository _repo = new();
    private readonly SettingsManager _settings;
    private readonly FakeTtsEngineFactory _factory = new();
    private readonly FakeModelRegistry _registry = new();
    private readonly FakeModelDownloader _downloader = new();
    private readonly List<TtsEngineProvider> _providers = new();

    /* Builds the settings manager over the in-memory repository and the temp path provider */
    public TtsEngineProviderTests()
    {
        _settings = new SettingsManager(_repo, _paths);
    }

    /* Disposes every provider created by the test and deletes the temp folder */
    public void Dispose()
    {
        foreach (var provider in _providers)
            provider.Dispose();

        _paths.Dispose();
    }

    /* Creates a provider tracked for disposal, optionally wired to a download manager and a registry */
    private TtsEngineProvider CreateProvider(bool withDownloadManager = false, bool withRegistry = false)
    {
        DownloadManager? downloadManager = withDownloadManager
            ? new DownloadManager(_registry, _downloader, _settings)
            : null;
        IModelRegistry? registry = withRegistry ? _registry : null;

        var provider = new TtsEngineProvider(_factory, _settings, downloadManager, registry);
        _providers.Add(provider);
        return provider;
    }

    /* Creates metadata for a model made of one downloadable file */
    private static ModelMetadata CreateModelMetadata(ModelId model) =>
        new(model, model.ToString(), new Dictionary<string, string> { ["model.onnx"] = "https://example.invalid/model.onnx" });

    /* Polls a condition until it becomes true or the timeout elapses */
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Condition was not met within the timeout.");

            await Task.Delay(10);
        }
    }

    /* Verifies a fresh provider exposes the unavailable empty engine and no selected model */
    [Fact]
    public void CurrentEngine_Initially_IsUnavailableAndCurrentModelIsUnselected()
    {
        // Arrange
        var provider = CreateProvider();

        // Act
        var engine = provider.CurrentEngine;

        // Assert
        Assert.NotNull(engine);
        Assert.False(engine.IsAvailable);
        Assert.True(provider.CurrentModel.IsUnselected);
        Assert.Empty(_factory.CreateCalls);
    }

    /* Verifies the first GetEngineAsync loads AppConfig.ActiveModel and notifies listeners */
    [Fact]
    public async Task GetEngineAsync_FirstCall_LoadsActiveModelFromAppConfigAndRaisesOnEngineChanged()
    {
        // Arrange
        _repo.AppConfig.ActiveModel = KokoroV1;
        var engine = new FakeTtsEngine();
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(engine));
        var provider = CreateProvider();
        int changedCount = 0;
        provider.OnEngineChanged += () => Interlocked.Increment(ref changedCount);

        // Act
        var result = await provider.GetEngineAsync().WaitAsync(Timeout);

        // Assert
        Assert.Same(engine, result);
        Assert.Same(engine, provider.CurrentEngine);
        Assert.Equal(KokoroV1, provider.CurrentModel);
        Assert.Equal(KokoroV1, Assert.Single(_factory.CreateCalls));
        Assert.Equal(1, changedCount);
    }

    /* Verifies a loaded engine is cached and the factory is not consulted again */
    [Fact]
    public async Task GetEngineAsync_SecondCall_ReturnsCachedEngineWithoutReloading()
    {
        // Arrange
        _repo.AppConfig.ActiveModel = KokoroV1;
        var provider = CreateProvider();
        int changedCount = 0;
        provider.OnEngineChanged += () => Interlocked.Increment(ref changedCount);
        var first = await provider.GetEngineAsync().WaitAsync(Timeout);

        // Act
        var second = await provider.GetEngineAsync().WaitAsync(Timeout);

        // Assert
        Assert.Same(first, second);
        Assert.Single(_factory.CreateCalls);
        Assert.Equal(1, changedCount);
    }

    /* Verifies concurrent first callers share one factory invocation and one change notification */
    [Fact]
    public async Task GetEngineAsync_ConcurrentCallers_InvokesFactoryOnce()
    {
        // Arrange
        _repo.AppConfig.ActiveModel = KokoroV1;
        var engine = new FakeTtsEngine();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _factory.CreateHandler = async (_, _) =>
        {
            entered.TrySetResult();
            await gate.Task;
            return Result<ITtsEngine>.Success(engine);
        };
        var provider = CreateProvider();
        int changedCount = 0;
        provider.OnEngineChanged += () => Interlocked.Increment(ref changedCount);

        // Act
        var firstCaller = provider.GetEngineAsync();
        await entered.Task.WaitAsync(Timeout);
        var otherCallers = Enumerable.Range(0, 4).Select(_ => Task.Run(() => provider.GetEngineAsync())).ToList();
        gate.SetResult(true);
        var all = new List<Task<ITtsEngine>> { firstCaller };
        all.AddRange(otherCallers);
        var engines = await Task.WhenAll(all).WaitAsync(Timeout);

        // Assert
        Assert.Single(_factory.CreateCalls);
        Assert.All(engines, e => Assert.Same(engine, e));
        Assert.Equal(1, changedCount);
    }

    /* Verifies GetEngineAsync does not cache EmptyEngine on transient failure so the next call retries */
    [Fact]
    public async Task GetEngineAsync_AfterTransientFactoryFailure_RetriesOnNextCall()
    {
        // Arrange
        _repo.AppConfig.ActiveModel = KokoroV1;
        var available = new FakeTtsEngine();
        int calls = 0;
        _factory.CreateHandler = (_, _) => Interlocked.Increment(ref calls) == 1
            ? Task.FromResult(Result<ITtsEngine>.Failure("transient failure"))
            : Task.FromResult(Result<ITtsEngine>.Success(available));
        var provider = CreateProvider();
        var firstAttempt = await provider.GetEngineAsync().WaitAsync(Timeout);

        // Act
        var secondAttempt = await provider.GetEngineAsync().WaitAsync(Timeout);

        // Assert
        Assert.False(firstAttempt.IsAvailable);
        Assert.True(secondAttempt.IsAvailable);
        Assert.Same(available, secondAttempt);
    }

    /* Verifies SetEngineAsync swaps in the new engine, updates CurrentModel and raises the event */
    [Fact]
    public async Task SetEngineAsync_WithAvailableEngine_ReplacesCurrentEngineAndRaisesOnEngineChanged()
    {
        // Arrange
        var engine = new FakeTtsEngine();
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(engine));
        var provider = CreateProvider();
        int changedCount = 0;
        provider.OnEngineChanged += () => Interlocked.Increment(ref changedCount);

        // Act
        var result = await provider.SetEngineAsync(KokoroV1).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Same(engine, provider.CurrentEngine);
        Assert.Equal(KokoroV1, provider.CurrentModel);
        Assert.Equal(1, changedCount);
    }

    /* Verifies the superseded engine is disposed in the background while the new one stays alive */
    [Fact]
    public async Task SetEngineAsync_WhenReplacingEngine_DisposesPreviousEngineOffThread()
    {
        // Arrange
        var first = new FakeTtsEngine();
        var second = new FakeTtsEngine();
        var queue = new Queue<FakeTtsEngine>(new[] { first, second });
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(queue.Dequeue()));
        var provider = CreateProvider();
        await provider.SetEngineAsync(KokoroV1).WaitAsync(Timeout);

        // Act
        var result = await provider.SetEngineAsync(KokoroV2).WaitAsync(Timeout);
        await WaitUntilAsync(() => first.IsDisposed);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(0, second.DisposeCount);
        Assert.Same(second, provider.CurrentEngine);
        Assert.Equal(KokoroV2, provider.CurrentModel);
    }

    /* Verifies switching models disposes the previous engine off-thread and activates the new model */
    [Fact]
    public async Task SwitchModelAsync_WhenReplacingEngine_DisposesPreviousEngineOffThread()
    {
        // Arrange
        var first = new FakeTtsEngine();
        var second = new FakeTtsEngine();
        var queue = new Queue<FakeTtsEngine>(new[] { first, second });
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(queue.Dequeue()));
        var provider = CreateProvider();
        var initialResult = await provider.SwitchModelAsync(KokoroV1).WaitAsync(Timeout);
        Assert.True(initialResult.IsSuccess);

        // Act
        var result = await provider.SwitchModelAsync(KokoroV2).WaitAsync(Timeout);
        await WaitUntilAsync(() => first.DisposeCount >= 1);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(0, second.DisposeCount);
        Assert.Same(second, provider.CurrentEngine);
        Assert.Equal(KokoroV2, provider.CurrentModel);
        Assert.Equal(KokoroV2, _repo.AppConfig.ActiveModel);
    }

    /* Verifies an unavailable candidate for a real model is disposed and the active engine is untouched */
    [Fact]
    public async Task SetEngineAsync_WithUnavailableNonUnselectedCandidate_DisposesCandidateAndKeepsActiveEngine()
    {
        // Arrange
        var active = new FakeTtsEngine();
        var candidate = new FakeTtsEngine { IsAvailable = false };
        var queue = new Queue<FakeTtsEngine>(new[] { active, candidate });
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(queue.Dequeue()));
        var provider = CreateProvider();
        await provider.SetEngineAsync(KokoroV1).WaitAsync(Timeout);
        int changedCount = 0;
        provider.OnEngineChanged += () => Interlocked.Increment(ref changedCount);

        // Act
        var result = await provider.SetEngineAsync(KokoroV2).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal($"Model '{KokoroV2}' was selected but files are not available or loaded.", result.ErrorMessage);
        Assert.Equal(1, candidate.DisposeCount);
        Assert.Equal(0, active.DisposeCount);
        Assert.Same(active, provider.CurrentEngine);
        Assert.Equal(KokoroV1, provider.CurrentModel);
        Assert.Equal(0, changedCount);
    }

    /* Verifies an unavailable engine is accepted when the model is Unselected */
    [Fact]
    public async Task SetEngineAsync_WithUnavailableEngineForUnselectedModel_Succeeds()
    {
        // Arrange
        var engine = new FakeTtsEngine { IsAvailable = false };
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(engine));
        var provider = CreateProvider();

        // Act
        var result = await provider.SetEngineAsync(ModelId.Unselected).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Same(engine, provider.CurrentEngine);
        Assert.True(provider.CurrentModel.IsUnselected);
        Assert.Equal(0, engine.DisposeCount);
    }

    /* Verifies a factory failure is surfaced and leaves the active engine and event untouched */
    [Fact]
    public async Task SetEngineAsync_WhenFactoryFails_ReturnsFailureAndKeepsActiveEngine()
    {
        // Arrange
        var active = new FakeTtsEngine();
        int calls = 0;
        _factory.CreateHandler = (_, _) => Interlocked.Increment(ref calls) == 1
            ? Task.FromResult(Result<ITtsEngine>.Success(active))
            : Task.FromResult(Result<ITtsEngine>.Failure("worker crashed"));
        var provider = CreateProvider();
        await provider.SetEngineAsync(KokoroV1).WaitAsync(Timeout);
        int changedCount = 0;
        provider.OnEngineChanged += () => Interlocked.Increment(ref changedCount);

        // Act
        var result = await provider.SetEngineAsync(KokoroV2).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("worker crashed", result.ErrorMessage);
        Assert.Same(active, provider.CurrentEngine);
        Assert.Equal(KokoroV1, provider.CurrentModel);
        Assert.Equal(0, active.DisposeCount);
        Assert.Equal(0, changedCount);
    }

    /* Verifies a factory returning Success(null) fails cleanly and leaves the active engine intact */
    [Fact]
    public async Task SetEngineAsync_WhenFactoryReturnsSuccessWithNullEngine_ReturnsFailureAndKeepsActiveEngine()
    {
        // Arrange
        var active = new FakeTtsEngine();
        int calls = 0;
        _factory.CreateHandler = (_, _) => Interlocked.Increment(ref calls) == 1
            ? Task.FromResult(Result<ITtsEngine>.Success(active))
            : Task.FromResult(Result<ITtsEngine>.Success(null!));
        var provider = CreateProvider();
        await provider.SetEngineAsync(KokoroV1).WaitAsync(Timeout);
        int changedCount = 0;
        provider.OnEngineChanged += () => Interlocked.Increment(ref changedCount);

        // Act
        var result = await provider.SetEngineAsync(KokoroV2).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains($"Failed to load TTS engine '{KokoroV2}'", result.ErrorMessage);
        Assert.Same(active, provider.CurrentEngine);
        Assert.Equal(KokoroV1, provider.CurrentModel);
        Assert.Equal(0, active.DisposeCount);
        Assert.Equal(0, changedCount);
    }

    /* Verifies switching from the initial empty engine to a real engine succeeds without throwing */
    [Fact]
    public async Task SetEngineAsync_FromInitialEmptyEngine_DoesNotThrowAndActivatesRealEngine()
    {
        // Arrange
        var provider = CreateProvider();
        Assert.False(provider.CurrentEngine.IsAvailable);
        var realEngine = new FakeTtsEngine();
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(realEngine));

        // Act
        var result = await provider.SetEngineAsync(KokoroV1).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Same(realEngine, provider.CurrentEngine);
        Assert.Equal(KokoroV1, provider.CurrentModel);
        Assert.Equal(0, realEngine.DisposeCount);
    }

    /* Verifies an exception thrown while disposing the previous engine does not fail the switch */
    [Fact]
    public async Task SetEngineAsync_WhenPreviousEngineDisposeThrows_SucceedsAndKeepsNewEngine()
    {
        // Arrange
        var throwingEngine = new ThrowingDisposeEngine();
        var nextEngine = new FakeTtsEngine();
        var queue = new Queue<ITtsEngine>(new ITtsEngine[] { throwingEngine, nextEngine });
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(queue.Dequeue()));
        var provider = CreateProvider();
        await provider.SetEngineAsync(KokoroV1).WaitAsync(Timeout);

        // Act
        var result = await provider.SetEngineAsync(KokoroV2).WaitAsync(Timeout);
        await WaitUntilAsync(() => throwingEngine.DisposeCount >= 1);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, throwingEngine.DisposeCount);
        Assert.Same(nextEngine, provider.CurrentEngine);
        Assert.Equal(KokoroV2, provider.CurrentModel);
        Assert.Equal(0, nextEngine.DisposeCount);
    }

    /* Verifies a model unknown to the registry is rejected before any engine is created */
    [Fact]
    public async Task SwitchModelAsync_WithModelMissingFromRegistry_ReturnsFailureWithoutLoading()
    {
        // Arrange
        var provider = CreateProvider(withDownloadManager: false, withRegistry: true);

        // Act
        var result = await provider.SwitchModelAsync(KokoroV1).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("not provided by any installed engine", result.ErrorMessage);
        Assert.Empty(_factory.CreateCalls);
        Assert.True(_repo.AppConfig.ActiveModel.IsUnselected);
    }

    /* Verifies a registered but not downloaded model is rejected before any engine is created */
    [Fact]
    public async Task SwitchModelAsync_WithModelNotDownloaded_ReturnsFailureWithoutLoading()
    {
        // Arrange
        _registry.Models.Add(CreateModelMetadata(KokoroV1));
        var provider = CreateProvider(withDownloadManager: true, withRegistry: true);

        // Act
        var result = await provider.SwitchModelAsync(KokoroV1).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("not downloaded", result.ErrorMessage);
        Assert.Empty(_factory.CreateCalls);
        Assert.True(_repo.AppConfig.ActiveModel.IsUnselected);
    }

    /* Verifies a downloaded model is activated and persisted as AppConfig.ActiveModel */
    [Fact]
    public async Task SwitchModelAsync_WithDownloadedModel_ActivatesEngineAndSavesActiveModel()
    {
        // Arrange
        _registry.Models.Add(CreateModelMetadata(KokoroV1));
        string modelDirectory = _settings.GetModelDirectory(KokoroV1);
        Directory.CreateDirectory(modelDirectory);
        File.WriteAllBytes(Path.Combine(modelDirectory, "model.onnx"), new byte[] { 1 });
        var engine = new FakeTtsEngine();
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(engine));
        var provider = CreateProvider(withDownloadManager: true, withRegistry: true);
        int changedCount = 0;
        provider.OnEngineChanged += () => Interlocked.Increment(ref changedCount);

        // Act
        var result = await provider.SwitchModelAsync(KokoroV1).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(KokoroV1, _repo.AppConfig.ActiveModel);
        Assert.Equal(KokoroV1, provider.CurrentModel);
        Assert.Same(engine, provider.CurrentEngine);
        Assert.Equal(1, changedCount);
    }

    /* Verifies switching to Unselected bypasses registry/download checks and persists Unselected */
    [Fact]
    public async Task SwitchModelAsync_ToUnselected_SkipsValidationAndSavesUnselected()
    {
        // Arrange
        _repo.AppConfig.ActiveModel = KokoroV1;
        var provider = CreateProvider(withDownloadManager: true, withRegistry: true);

        // Act
        var result = await provider.SwitchModelAsync(ModelId.Unselected).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.True(_repo.AppConfig.ActiveModel.IsUnselected);
        Assert.True(provider.CurrentModel.IsUnselected);
        Assert.True(Assert.Single(_factory.CreateCalls).IsUnselected);
    }

    /* Verifies no validation happens when neither a registry nor a download manager was supplied */
    [Fact]
    public async Task SwitchModelAsync_WithoutRegistryOrDownloadManager_SkipsValidation()
    {
        // Arrange
        var provider = CreateProvider();

        // Act
        var result = await provider.SwitchModelAsync(KokoroV2).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(KokoroV2, _repo.AppConfig.ActiveModel);
        Assert.Equal(KokoroV2, provider.CurrentModel);
    }

    /* Verifies a failed engine load leaves AppConfig.ActiveModel unchanged */
    [Fact]
    public async Task SwitchModelAsync_WhenEngineLoadFails_DoesNotSaveActiveModel()
    {
        // Arrange
        _repo.AppConfig.ActiveModel = KokoroV1;
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Failure("load failed"));
        var provider = CreateProvider();

        // Act
        var result = await provider.SwitchModelAsync(KokoroV2).WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(KokoroV1, _repo.AppConfig.ActiveModel);
        Assert.True(provider.CurrentModel.IsUnselected);
    }

    /* Verifies ReloadFromSettingsAsync loads whichever model AppConfig currently specifies */
    [Fact]
    public async Task ReloadFromSettingsAsync_WithActiveModelInConfig_LoadsThatModel()
    {
        // Arrange
        var provider = CreateProvider();
        _repo.AppConfig.ActiveModel = KokoroV1;
        await provider.ReloadFromSettingsAsync().WaitAsync(Timeout);
        _repo.AppConfig.ActiveModel = KokoroV2;

        // Act
        var result = await provider.ReloadFromSettingsAsync().WaitAsync(Timeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { KokoroV1, KokoroV2 }, _factory.CreateCalls.ToArray());
        Assert.Equal(KokoroV2, provider.CurrentModel);
        Assert.True(provider.CurrentEngine.IsAvailable);
    }

    /* Verifies Dispose shuts the active engine down once and a second Dispose is harmless */
    [Fact]
    public async Task Dispose_WithActiveEngine_DisposesEngineAndIsIdempotent()
    {
        // Arrange
        var engine = new FakeTtsEngine();
        _factory.CreateHandler = (_, _) => Task.FromResult(Result<ITtsEngine>.Success(engine));
        var provider = CreateProvider();
        await provider.SetEngineAsync(KokoroV1).WaitAsync(Timeout);

        // Act
        provider.Dispose();
        provider.Dispose();

        // Assert
        Assert.Equal(1, engine.DisposeCount);
        Assert.False(provider.CurrentEngine.IsAvailable);
    }

    /* Verifies disposing a provider that never loaded an engine does not throw */
    [Fact]
    public void Dispose_WithoutLoadedEngine_DoesNotThrow()
    {
        // Arrange
        var provider = CreateProvider();

        // Act
        var exception = Record.Exception(() =>
        {
            provider.Dispose();
            provider.Dispose();
        });

        // Assert
        Assert.Null(exception);
    }

    /* Minimal ITtsEngine fake whose Dispose throws to exercise background disposal exception handling */
    private sealed class ThrowingDisposeEngine : ITtsEngine
    {
        private int _disposeCount;

        /* Audio format reported by the engine */
        public AudioFormat OutputFormat => new(24000, 1, 16);

        /* Always reports available so the provider activates it */
        public bool IsAvailable => true;

        /* Engine speech speed */
        public float Speed { get; set; } = 1.0f;

        /* Active voice identifier */
        public string ActiveVoice { get; set; } = "af_heart";

        /* Number of times Dispose was invoked */
        public int DisposeCount => Volatile.Read(ref _disposeCount);

        /* Returns an empty voice list */
        public IReadOnlyList<VoiceInfo> ListVoices() => Array.Empty<VoiceInfo>();

        /* Yields no audio chunks */
        public async IAsyncEnumerable<ReadOnlyMemory<byte>> SynthesizeStreamAsync(
            string text,
            float? speedOverride = default,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        /* Returns an empty synthesis payload */
        public Task<Result<byte[]>> SynthesizeAsync(
            string text,
            float? speedOverride = default,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<byte[]>.Success(Array.Empty<byte>()));

        /* Counts disposal and throws to simulate a failing worker shutdown */
        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
            throw new InvalidOperationException("Simulated engine dispose failure.");
        }
    }
}
