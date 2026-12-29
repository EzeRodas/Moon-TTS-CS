using MoonTTS.Avalonia.Services;
using MoonTTS.Avalonia.ViewModels;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Avalonia;

/* File Structure:
        - MainViewModelTests (Class)
            - FakeWindowService (Nested Class)
            - TrackingSpeechPipeline (Nested Class)
            - Dispose() : void
            - Constructor_DesignTime_SetsExpectedDefaults()
            - CanPlay_ReflectsTextToSpeakContent(string, bool)
            - WindowCommands_WhenInvoked_DelegateToWindowService()
            - NavigateHistoryUp_WithoutHistoryManager_LeavesTextUnchanged()
            - NavigateHistoryUp_WithEmptyHistory_LeavesTextUnchanged()
            - NavigateHistoryDown_BeforeAnyNavigateUp_LeavesTextUnchanged()
            - NavigateHistoryUpAndDown_WalksEntriesAndRestoresDraft()
            - NavigateHistoryUp_WhenTypingWhileBrowsing_UpdatesDraftAndResetsIndex()
            - NavigateHistoryUp_WhenHistoryChanges_ResetsNavigationIndex()
            - Commands_WithNullSpeechPipeline_ReturnCleanlyWithoutThrowing()
            - PlayCommand_OnSuccess_ClearsTextHidesOnSynthAndCallsSpeakAsync()
            - PlayCommand_WhileInFlight_MarksSynthesizingAndClearsText()
            - PlayCommand_WhenAlreadyLaunching_KeepsSynthesizingTrueOnSync()
            - PlayCommand_WhenPaused_ResetsIsPausedToFalse()
            - PlayCommand_OnNoModelSelected_RestoresTextRevealsWindowAndShowsLocalizedStatus()
            - PlayCommand_OnCancelledMessage_LeavesTextEmptyAndDoesNotReportError()
            - PlayCommand_OnGenericFailure_RestoresTextRevealsWindowAndShowsError()
            - PlayCommand_OnFailureAfterUserTypedNewText_DoesNotOverwriteNewText()
            - StopCommand_CallsPipelineStopAndResetsPlaybackFlags()
            - PauseResumeCommand_WhenNotPaused_CallsPauseAndSyncsState()
            - PauseResumeCommand_WhenPaused_CallsResumeAndSyncsState()
*/

/* Unit tests for MainViewModel HUD commands, history navigation, and speech pipeline orchestration */
public sealed class MainViewModelTests : IDisposable
{
    /* Timeout applied to every asynchronous wait in this test class */
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /* In-memory repository backing HistoryManager */
    private readonly InMemoryConfigurationRepository _repo = new();

    /* Isolated temporary directory provider */
    private readonly TestPathProvider _pathProvider = new();

    /* Real history manager backed by isolated test fakes */
    private readonly HistoryManager _historyManager;

    /* Call-counting fake window service */
    private readonly FakeWindowService _windowService = new();

    /* Call-tracking fake speech pipeline */
    private readonly TrackingSpeechPipeline _speechPipeline = new();

    /* System under test */
    private readonly MainViewModel _sut;

    /* Initializes MainViewModel with tracking fakes and an isolated HistoryManager */
    public MainViewModelTests()
    {
        _historyManager = new HistoryManager(_repo, _pathProvider);
        _sut = new MainViewModel(_speechPipeline, _windowService, _historyManager);
    }

    /* Disposes the temporary directory created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies the parameterless design-time constructor initializes safe defaults and null window commands */
    [Fact]
    public void Constructor_DesignTime_SetsExpectedDefaults()
    {
        // Arrange & Act
        var vm = new MainViewModel();

        // Assert
        Assert.False(vm.CanPlay);
        Assert.False(vm.PlayCommand.CanExecute(null));
        Assert.Null(vm.CloseAppCommand);
        Assert.Null(vm.ShowMainWindowCommand);
        Assert.Null(vm.ExitAppCommand);
        Assert.Null(vm.ToggleSettingsCommand);
        Assert.Equal(string.Empty, vm.TextToSpeak);
        Assert.False(vm.IsSynthesizing);
        Assert.False(vm.IsPaused);
        Assert.Null(vm.StatusMessage);
    }

    /* Verifies CanPlay and PlayCommand.CanExecute reflect whether TextToSpeak contains non-whitespace characters */
    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("\t\r\n", false)]
    [InlineData("hello", true)]
    [InlineData("  hello world  ", true)]
    public void CanPlay_ReflectsTextToSpeakContent(string text, bool expectedCanPlay)
    {
        // Arrange & Act
        _sut.TextToSpeak = text;

        // Assert
        Assert.Equal(expectedCanPlay, _sut.CanPlay);
        Assert.Equal(expectedCanPlay, _sut.PlayCommand.CanExecute(null));
    }

    /* Verifies each window command delegates exclusively to its corresponding IWindowService method */
    [Fact]
    public void WindowCommands_WhenInvoked_DelegateToWindowService()
    {
        // Arrange
        Assert.NotNull(_sut.CloseAppCommand);
        Assert.NotNull(_sut.ShowMainWindowCommand);
        Assert.NotNull(_sut.ExitAppCommand);
        Assert.NotNull(_sut.ToggleSettingsCommand);

        // Act
        _sut.CloseAppCommand.Execute(null);
        _sut.ShowMainWindowCommand.Execute(null);
        _sut.ExitAppCommand.Execute(null);
        _sut.ToggleSettingsCommand.Execute(null);

        // Assert
        Assert.Equal(1, _windowService.HideMainWindowCount);
        Assert.Equal(1, _windowService.ShowMainWindowCount);
        Assert.Equal(1, _windowService.ExitApplicationCount);
        Assert.Equal(1, _windowService.ToggleSettingsWindowCount);
        Assert.Equal(0, _windowService.RevealMainWindowCount);
        Assert.Equal(0, _windowService.HideOnSynthCount);
        Assert.Equal(0, _windowService.HideSettingsWindowCount);
        Assert.Equal(0, _windowService.ApplyAlwaysOnTopCount);
    }

    /* Verifies history navigation is a safe no-op when no HistoryManager was injected */
    [Fact]
    public void NavigateHistoryUp_WithoutHistoryManager_LeavesTextUnchanged()
    {
        // Arrange
        var vm = new MainViewModel(_speechPipeline, _windowService, historyManager: null);
        vm.TextToSpeak = "typed draft";

        // Act
        vm.NavigateHistoryUp();
        vm.NavigateHistoryDown();

        // Assert
        Assert.Equal("typed draft", vm.TextToSpeak);
    }

    /* Verifies navigating up and down with empty history does not throw and keeps the typed draft */
    [Fact]
    public void NavigateHistoryUp_WithEmptyHistory_LeavesTextUnchanged()
    {
        // Arrange
        _sut.TextToSpeak = "draft";

        // Act
        _sut.NavigateHistoryUp();
        _sut.NavigateHistoryDown();

        // Assert
        Assert.Equal("draft", _sut.TextToSpeak);
    }

    /* Verifies initial NavigateHistoryDown before any NavigateHistoryUp leaves TextToSpeak unchanged */
    [Fact]
    public void NavigateHistoryDown_BeforeAnyNavigateUp_LeavesTextUnchanged()
    {
        // Arrange
        _repo.HistoryEntries = new List<HistoryEntry>
        {
            CreateHistoryEntry("newest"),
            CreateHistoryEntry("older")
        };

        // Act
        _sut.NavigateHistoryDown();

        // Assert
        Assert.Equal(string.Empty, _sut.TextToSpeak);
    }

    /* Verifies arrow-key navigation saves the draft, clamps at bounds, walks newest-to-oldest, and restores the draft */
    [Fact]
    public void NavigateHistoryUpAndDown_WalksEntriesAndRestoresDraft()
    {
        // Arrange
        _repo.HistoryEntries = new List<HistoryEntry>
        {
            CreateHistoryEntry("newest"),
            CreateHistoryEntry("middle"),
            CreateHistoryEntry("oldest")
        };
        _sut.TextToSpeak = "my draft";

        // Act & Assert
        _sut.NavigateHistoryDown();
        Assert.Equal("my draft", _sut.TextToSpeak);

        _sut.NavigateHistoryUp();
        Assert.Equal("newest", _sut.TextToSpeak);

        _sut.NavigateHistoryUp();
        Assert.Equal("middle", _sut.TextToSpeak);

        _sut.NavigateHistoryUp();
        Assert.Equal("oldest", _sut.TextToSpeak);

        /* Extra Up at oldest bound must clamp cleanly */
        _sut.NavigateHistoryUp();
        Assert.Equal("oldest", _sut.TextToSpeak);

        _sut.NavigateHistoryDown();
        Assert.Equal("middle", _sut.TextToSpeak);

        _sut.NavigateHistoryDown();
        Assert.Equal("newest", _sut.TextToSpeak);

        _sut.NavigateHistoryDown();
        Assert.Equal("my draft", _sut.TextToSpeak);

        /* Extra Down past draft must clamp cleanly */
        _sut.NavigateHistoryDown();
        Assert.Equal("my draft", _sut.TextToSpeak);
    }

    /* Verifies editing TextToSpeak while browsing updates the draft and resets the history index to -1 */
    [Fact]
    public void NavigateHistoryUp_WhenTypingWhileBrowsing_UpdatesDraftAndResetsIndex()
    {
        // Arrange
        _repo.HistoryEntries = new List<HistoryEntry>
        {
            CreateHistoryEntry("newest"),
            CreateHistoryEntry("older")
        };
        _sut.TextToSpeak = "initial";
        _sut.NavigateHistoryUp();
        Assert.Equal("newest", _sut.TextToSpeak);

        // Act
        _sut.TextToSpeak = "edited while browsing";
        _sut.NavigateHistoryUp();
        string afterUp = _sut.TextToSpeak;
        _sut.NavigateHistoryDown();
        string afterDown = _sut.TextToSpeak;

        // Assert
        Assert.Equal("newest", afterUp);
        Assert.Equal("edited while browsing", afterDown);
    }

    /* Verifies repository history changes reset the browsing index back to the draft slot */
    [Fact]
    public void NavigateHistoryUp_WhenHistoryChanges_ResetsNavigationIndex()
    {
        // Arrange
        _repo.HistoryEntries = new List<HistoryEntry>
        {
            CreateHistoryEntry("first"),
            CreateHistoryEntry("second")
        };
        _sut.TextToSpeak = "draft";
        _sut.NavigateHistoryUp();
        _sut.NavigateHistoryUp();
        Assert.Equal("second", _sut.TextToSpeak);

        // Act
        _repo.SaveHistory(new List<HistoryEntry>
        {
            CreateHistoryEntry("brand new"),
            CreateHistoryEntry("first"),
            CreateHistoryEntry("second")
        });
        _sut.NavigateHistoryUp();

        // Assert
        Assert.Equal("brand new", _sut.TextToSpeak);
    }

    /* Creates a history entry populating all required fields */
    private static HistoryEntry CreateHistoryEntry(string text)
    {
        Guid id = Guid.NewGuid();
        return new HistoryEntry
        {
            Id = id,
            Text = text,
            CreatedAt = DateTime.UtcNow,
            WavFileName = $"tts_output_{id}.wav"
        };
    }

    /* Verifies PlayCommand, StopCommand, and PauseResumeCommand return cleanly when no speech pipeline is injected */
    [Fact]
    public async Task Commands_WithNullSpeechPipeline_ReturnCleanlyWithoutThrowing()
    {
        // Arrange
        var vm = new MainViewModel(speechPipeline: null, windowService: _windowService, historyManager: null);
        vm.TextToSpeak = "hello";

        // Act
        await vm.PlayCommand.ExecuteAsync(null).WaitAsync(TestTimeout);
        vm.StopCommand.Execute(null);
        vm.PauseResumeCommand.Execute(null);

        // Assert
        Assert.Equal("hello", vm.TextToSpeak);
        Assert.False(vm.IsSynthesizing);
        Assert.False(vm.IsPaused);
        Assert.Equal(0, _windowService.HideOnSynthCount);
    }

    /* Verifies PlayCommand clears the input, invokes HideOnSynth and SpeakAsync, and clears IsSynthesizing on success */
    [Fact]
    public async Task PlayCommand_OnSuccess_ClearsTextHidesOnSynthAndCallsSpeakAsync()
    {
        // Arrange
        _sut.TextToSpeak = "Read this aloud";
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
            Task.FromResult(Result<SpeechResult>.Success(new SpeechResult { TotalPcmBytes = 8 }));

        // Act
        await _sut.PlayCommand.ExecuteAsync(null).WaitAsync(TestTimeout);

        // Assert
        Assert.Equal(string.Empty, _sut.TextToSpeak);
        Assert.Equal("Read this aloud", _speechPipeline.LastSpeakText);
        Assert.Equal(1, _windowService.HideOnSynthCount);
        Assert.Equal(0, _windowService.RevealMainWindowCount);
        Assert.Null(_sut.StatusMessage);
        Assert.False(_sut.IsSynthesizing);
    }

    /* Verifies TextToSpeak is cleared and IsSynthesizing stays true while SpeakAsync is still running */
    [Fact]
    public async Task PlayCommand_WhileInFlight_MarksSynthesizingAndClearsText()
    {
        // Arrange
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<Result<SpeechResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
        {
            started.TrySetResult();
            return gate.Task;
        };
        _sut.TextToSpeak = "Long sentence";

        // Act
        Task playTask = _sut.PlayCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TestTimeout);

        string textInFlight = _sut.TextToSpeak;
        bool synthesizingInFlight = _sut.IsSynthesizing;

        gate.SetResult(Result<SpeechResult>.Success(new SpeechResult()));
        await playTask.WaitAsync(TestTimeout);

        // Assert
        Assert.Equal(string.Empty, textInFlight);
        Assert.True(synthesizingInFlight);
        Assert.False(_sut.IsSynthesizing);
    }

    /* Verifies SyncPlaybackState keeps IsSynthesizing true while SpeakAsync is still launching even if pipeline IsSpeaking is false */
    [Fact]
    public async Task PlayCommand_WhenAlreadyLaunching_KeepsSynthesizingTrueOnSync()
    {
        // Arrange
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<Result<SpeechResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _speechPipeline.IsSpeaking = false;
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
        {
            started.TrySetResult();
            return gate.Task;
        };
        _sut.TextToSpeak = "First sentence";

        // Act
        Task firstPlayTask = _sut.PlayCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TestTimeout);

        /* Trigger SyncPlaybackState while _isLaunchingSpeech is true and pipeline IsSpeaking is false */
        _sut.PauseResumeCommand.Execute(null);
        bool synthesizingDuringSync = _sut.IsSynthesizing;

        gate.SetResult(Result<SpeechResult>.Success(new SpeechResult()));
        await firstPlayTask.WaitAsync(TestTimeout);

        // Assert
        Assert.True(synthesizingDuringSync);
        Assert.False(_sut.IsSynthesizing);
    }

    /* Verifies PlayCommand clears IsPaused while launching new speech even before pipeline sync completes */
    [Fact]
    public async Task PlayCommand_WhenPaused_ResetsIsPausedToFalse()
    {
        // Arrange
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<Result<SpeechResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _speechPipeline.IsPaused = false;
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
        {
            started.TrySetResult();
            return gate.Task;
        };
        _sut.IsPaused = true;
        _sut.TextToSpeak = "Resume speaking";

        // Act
        Task playTask = _sut.PlayCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TestTimeout);

        bool pausedInFlight = _sut.IsPaused;

        gate.SetResult(Result<SpeechResult>.Success(new SpeechResult()));
        await playTask.WaitAsync(TestTimeout);

        // Assert
        Assert.False(pausedInFlight);
        Assert.False(_sut.IsPaused);
    }

    /* Verifies NoModelSelectedMessage restores TextToSpeak, reveals the window, and shows the localized message */
    [Fact]
    public async Task PlayCommand_OnNoModelSelected_RestoresTextRevealsWindowAndShowsLocalizedStatus()
    {
        // Arrange
        _sut.TextToSpeak = "Hello world";
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
            Task.FromResult(Result<SpeechResult>.Failure(SpeechPipeline.NoModelSelectedMessage));

        // Act
        await _sut.PlayCommand.ExecuteAsync(null).WaitAsync(TestTimeout);

        // Assert
        Assert.Equal("Hello world", _sut.TextToSpeak);
        Assert.Equal(1, _windowService.HideOnSynthCount);
        Assert.Equal(1, _windowService.RevealMainWindowCount);
        Assert.Equal(_sut.L.Strings.NoModelSelected, _sut.StatusMessage);
        Assert.False(_sut.IsSynthesizing);
    }

    /* Verifies CancelledMessage leaves TextToSpeak empty, skips RevealMainWindow, and leaves StatusMessage null */
    [Fact]
    public async Task PlayCommand_OnCancelledMessage_LeavesTextEmptyAndDoesNotReportError()
    {
        // Arrange
        _sut.TextToSpeak = "Cancelled speech";
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
            Task.FromResult(Result<SpeechResult>.Failure(SpeechPipeline.CancelledMessage));

        // Act
        await _sut.PlayCommand.ExecuteAsync(null).WaitAsync(TestTimeout);

        // Assert
        Assert.Equal(string.Empty, _sut.TextToSpeak);
        Assert.Equal(1, _windowService.HideOnSynthCount);
        Assert.Equal(0, _windowService.RevealMainWindowCount);
        Assert.Null(_sut.StatusMessage);
        Assert.False(_sut.IsSynthesizing);
    }

    /* Verifies a generic synthesis failure restores the text, reveals the window, and shows the error message */
    [Fact]
    public async Task PlayCommand_OnGenericFailure_RestoresTextRevealsWindowAndShowsError()
    {
        // Arrange
        _sut.TextToSpeak = "Boom";
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
            Task.FromResult(Result<SpeechResult>.Failure("Engine crashed"));

        // Act
        await _sut.PlayCommand.ExecuteAsync(null).WaitAsync(TestTimeout);

        // Assert
        Assert.Equal("Boom", _sut.TextToSpeak);
        Assert.Equal(1, _windowService.RevealMainWindowCount);
        Assert.Equal("Engine crashed", _sut.StatusMessage);
        Assert.False(_sut.IsSynthesizing);
    }

    /* Verifies synthesis failure never overwrites newer text typed by the user while synthesis was in flight */
    [Fact]
    public async Task PlayCommand_OnFailureAfterUserTypedNewText_DoesNotOverwriteNewText()
    {
        // Arrange
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<Result<SpeechResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
        {
            started.TrySetResult();
            return gate.Task;
        };
        _sut.TextToSpeak = "original";

        // Act
        Task playTask = _sut.PlayCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TestTimeout);

        _sut.TextToSpeak = "new text typed by user";
        gate.SetResult(Result<SpeechResult>.Failure("Synthesis failed"));
        await playTask.WaitAsync(TestTimeout);

        // Assert
        Assert.Equal("new text typed by user", _sut.TextToSpeak);
        Assert.Equal(1, _windowService.RevealMainWindowCount);
        Assert.Equal("Synthesis failed", _sut.StatusMessage);
    }

    /* Verifies StopCommand calls ISpeechPipeline.Stop and resets IsSynthesizing and IsPaused */
    [Fact]
    public void StopCommand_CallsPipelineStopAndResetsPlaybackFlags()
    {
        // Arrange
        _speechPipeline.IsSpeaking = true;
        _speechPipeline.IsPaused = true;
        _sut.IsSynthesizing = true;
        _sut.IsPaused = true;

        // Act
        _sut.StopCommand.Execute(null);

        // Assert
        Assert.Equal(1, _speechPipeline.StopCount);
        Assert.False(_sut.IsSynthesizing);
        Assert.False(_sut.IsPaused);
    }

    /* Verifies PauseResumeCommand calls Pause when not paused and updates IsPaused from the pipeline */
    [Fact]
    public void PauseResumeCommand_WhenNotPaused_CallsPauseAndSyncsState()
    {
        // Arrange
        _speechPipeline.IsSpeaking = true;
        _speechPipeline.IsPaused = false;
        _sut.IsPaused = false;

        // Act
        _sut.PauseResumeCommand.Execute(null);

        // Assert
        Assert.Equal(1, _speechPipeline.PauseCount);
        Assert.Equal(0, _speechPipeline.ResumeCount);
        Assert.True(_sut.IsPaused);
        Assert.True(_sut.IsSynthesizing);
    }

    /* Verifies PauseResumeCommand calls Resume when paused and updates IsPaused from the pipeline */
    [Fact]
    public void PauseResumeCommand_WhenPaused_CallsResumeAndSyncsState()
    {
        // Arrange
        _speechPipeline.IsSpeaking = true;
        _speechPipeline.IsPaused = true;
        _sut.IsPaused = true;

        // Act
        _sut.PauseResumeCommand.Execute(null);

        // Assert
        Assert.Equal(0, _speechPipeline.PauseCount);
        Assert.Equal(1, _speechPipeline.ResumeCount);
        Assert.False(_sut.IsPaused);
        Assert.True(_sut.IsSynthesizing);
    }

    /* Fake IWindowService that counts invocations of every member */
    private sealed class FakeWindowService : IWindowService
    {
        /* Number of ShowMainWindow calls */
        public int ShowMainWindowCount { get; private set; }

        /* Number of RevealMainWindow calls */
        public int RevealMainWindowCount { get; private set; }

        /* Number of HideMainWindow calls */
        public int HideMainWindowCount { get; private set; }

        /* Number of HideOnSynth calls */
        public int HideOnSynthCount { get; private set; }

        /* Number of ExitApplication calls */
        public int ExitApplicationCount { get; private set; }

        /* Number of ToggleSettingsWindow calls */
        public int ToggleSettingsWindowCount { get; private set; }

        /* Number of HideSettingsWindow calls */
        public int HideSettingsWindowCount { get; private set; }

        /* Number of ApplyAlwaysOnTop calls */
        public int ApplyAlwaysOnTopCount { get; private set; }

        /* Increments ShowMainWindowCount */
        public void ShowMainWindow() => ShowMainWindowCount++;

        /* Increments RevealMainWindowCount */
        public void RevealMainWindow() => RevealMainWindowCount++;

        /* Increments HideMainWindowCount */
        public void HideMainWindow() => HideMainWindowCount++;

        /* Increments HideOnSynthCount */
        public void HideOnSynth() => HideOnSynthCount++;

        /* Increments ExitApplicationCount */
        public void ExitApplication() => ExitApplicationCount++;

        /* Increments ToggleSettingsWindowCount */
        public void ToggleSettingsWindow() => ToggleSettingsWindowCount++;

        /* Increments HideSettingsWindowCount */
        public void HideSettingsWindow() => HideSettingsWindowCount++;

        /* Increments ApplyAlwaysOnTopCount */
        public void ApplyAlwaysOnTop(bool alwaysOnTop) => ApplyAlwaysOnTopCount++;
    }

    /* ISpeechPipeline fake that tracks Pause, Resume, and Stop calls and updates playback flags without posting to UIThread */
    private sealed class TrackingSpeechPipeline : ISpeechPipeline
    {
        /* Optional handler overriding SpeakAsync */
        public Func<string, SpeechOptions, CancellationToken, Task<Result<SpeechResult>>>? OnSpeakAsync { get; set; }

        /* Text passed to the most recent SpeakAsync call */
        public string? LastSpeakText { get; private set; }

        /* Number of SpeakAsync calls */
        public int SpeakAsyncCallCount { get; private set; }

        /* Number of Pause calls */
        public int PauseCount { get; private set; }

        /* Number of Resume calls */
        public int ResumeCount { get; private set; }

        /* Number of Stop calls */
        public int StopCount { get; private set; }

        /* Simulated speaking flag */
        public bool IsSpeaking { get; set; }

        /* Simulated paused flag */
        public bool IsPaused { get; set; }

        /* Required event; intentionally never raised because MainViewModel posts to Dispatcher.UIThread */
        public event Action? PlaybackStateChanged
        {
            add { }
            remove { }
        }

        /* Delegates to the options overload */
        public Task<Result<SpeechResult>> SpeakAsync(string text, CancellationToken cancellationToken = default) =>
            SpeakAsync(text, new SpeechOptions(), cancellationToken);

        /* Records the text and runs OnSpeakAsync when configured */
        public Task<Result<SpeechResult>> SpeakAsync(string text, SpeechOptions options, CancellationToken cancellationToken = default)
        {
            SpeakAsyncCallCount++;
            LastSpeakText = text;
            return OnSpeakAsync != null
                ? OnSpeakAsync(text, options, cancellationToken)
                : Task.FromResult(Result<SpeechResult>.Success(new SpeechResult()));
        }

        /* Returns success without disk I/O */
        public Task<Result> PlayWavFileAsync(string wavPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success());

        /* Returns zero duration success without disk I/O */
        public Task<Result<(TimeSpan Duration, int PcmBytes)>> PlayWavFileWithInfoAsync(string wavPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<(TimeSpan Duration, int PcmBytes)>.Success((TimeSpan.Zero, 0)));

        /* Records Pause and sets IsPaused */
        public void Pause()
        {
            PauseCount++;
            IsPaused = true;
        }

        /* Records Resume and clears IsPaused */
        public void Resume()
        {
            ResumeCount++;
            IsPaused = false;
        }

        /* Records Stop and clears speaking and paused flags */
        public void Stop()
        {
            StopCount++;
            IsSpeaking = false;
            IsPaused = false;
        }
    }
}
