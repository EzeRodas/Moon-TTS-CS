using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Constants;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Core.Services;

/* File Structure:
        - HotkeyManager(ISpeechPipeline speechPipeline, IConfigurationRepository repo, IPathProvider? pathProvider)
        - GetHotkeys() : IReadOnlyList<HotkeyEntry>
        - GetToggleHotkey() : string
        - AssignToggleHotkey(string hotkey) : Result
        - LoadToggleHotkey() : string
        - AssignHotkeyAsync(string hotkey, string text) : Task<Result>
        - PlayHotkeyAsync(Guid entryId, CancellationToken cancellationToken) : Task<Result>
        - PlayHotkeyByStringAsync(string hotkeyString) : Task<Result>
        - DeleteHotkey(Guid entryId) : Result
        - GetWavPath(Guid id) : Result<string>
*/

public class HotkeyManager
{
    private readonly ISpeechPipeline _speechPipeline;
    private readonly IConfigurationRepository _repo;
    private readonly IPathProvider _pathProvider;
    private readonly Lock _mutationLock = new();

    /* Event for the AvaloniaUI to refresh */
    public event Action? OnHotkeysChanged;
    public event Action<string>? OnToggleHotkeyChanged;

    /* Initializes hotkey manager with the unified speech pipeline, repository, and dynamic path provider */
    public HotkeyManager(
        ISpeechPipeline speechPipeline,
        IConfigurationRepository repo,
        IPathProvider? pathProvider = null)
    {
        _speechPipeline = speechPipeline;
        _repo = repo;
        _pathProvider = pathProvider ?? PlatformPathProvider.Default;

        /* pass through the repo for updating UI */
        _repo.HotkeysChanged += () => OnHotkeysChanged?.Invoke();
    }

    /* Returns a read-only list of all currently assigned hotkeys */
    public IReadOnlyList<HotkeyEntry> GetHotkeys() => _repo.Hotkeys;

    public string GetToggleHotkey() => _repo.AppConfig.ToggleAppHotkey;

    /* Validates and persists the global toggle hotkey on a cloned AppConfig */
    public Result AssignToggleHotkey(string hotkey)
    {
        if (string.IsNullOrWhiteSpace(hotkey) || !ShortcutCombo.TryParse(hotkey, out var parsed) || parsed == null)
            return Result.Failure("Invalid hotkey combination.");

        string canonical = parsed.ToString();
        Result saveResult;
        lock (_mutationLock)
        {
            var config = _repo.AppConfig.Clone();
            config.ToggleAppHotkey = canonical;
            saveResult = _repo.SaveAppConfig(config);
        }

        if (saveResult.IsFailure)
            return saveResult;

        OnToggleHotkeyChanged?.Invoke(canonical);
        return Result.Success();
    }

    public string LoadToggleHotkey()
    {
        string hotkey = GetToggleHotkey();
        OnToggleHotkeyChanged?.Invoke(hotkey);
        return hotkey;
    }

    /* Pre-renders audio for a phrase and assigns it to a hotkey combination */
    public async Task<Result> AssignHotkeyAsync(string hotkey, string text)
    {
        if (string.IsNullOrWhiteSpace(hotkey))
            return Result.Failure("Hotkey combination cannot be empty.");
        if (!ShortcutCombo.TryParse(hotkey, out var parsed) || parsed == null)
            return Result.Failure("Invalid hotkey combination.");
        if (string.IsNullOrWhiteSpace(text))
            return Result.Failure("Phrase text cannot be empty.");

        string canonicalHotkey = parsed.ToString();

        HotkeyEntry? existing = _repo.Hotkeys.FirstOrDefault(e => string.Equals(e.Hotkey, canonicalHotkey, StringComparison.OrdinalIgnoreCase));
        Guid entryId = existing?.Id ?? Guid.NewGuid();

        /* Checks that the limit of entries hasn't been reached */
        if (existing == null && _repo.Hotkeys.Count >= AppConstants.MaxHotkeyEntries)
            return Result.Failure($"Maximum limit of {AppConstants.MaxHotkeyEntries} entries reached.");

        /* Retrieves the path and ensures the profile folder exists before synthesis exports the WAV */
        var wavPathResult = GetWavPath(entryId);
        if (wavPathResult.IsFailure)
            return Result.Failure(wavPathResult.ErrorMessage ?? "Failed to resolve hotkey audio path.", wavPathResult.Exception);

        string wavPath = wavPathResult.Value;
        string? wavDir = Path.GetDirectoryName(wavPath);
        if (!string.IsNullOrEmpty(wavDir))
            Directory.CreateDirectory(wavDir);

        /* Synthesizes and exports directly through the speech pipeline with playback disabled.
           By design, this acquires the active pipeline session and interrupts any ongoing live speech */
        var synthResult = await _speechPipeline.SpeakAsync(text, new SpeechOptions
        {
            EnablePlayback = false,
            RecordHistory = false,
            ExportPath = wavPath
        });

        if (synthResult.IsFailure)
            return Result.Failure($"Failed to generate hotkey audio: {synthResult.ErrorMessage}");

        Result saveResult;
        lock (_mutationLock)
        {
            var entries = _repo.Hotkeys.ToList();
            var current = entries.FirstOrDefault(e => e.Id == entryId);
            if (current == null)
            {
                if (entries.Count >= AppConstants.MaxHotkeyEntries)
                    return Result.Failure($"Maximum limit of {AppConstants.MaxHotkeyEntries} entries reached.");

                entries.Add(new HotkeyEntry { Id = entryId, Text = text, Hotkey = canonicalHotkey });
            }
            else
            {
                current.Text = text;
                current.Hotkey = canonicalHotkey;
            }

            saveResult = _repo.SaveHotkeys(entries);
        }

        return saveResult;
    }

    /* Plays the pre-rendered audio associated with a hotkey by its unique entry ID */
    public async Task<Result> PlayHotkeyAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        var entry = _repo.Hotkeys.FirstOrDefault(e => e.Id == entryId);
        if (entry == null)
            return Result.Failure($"Hotkey entry {entryId} was not found.");
        
        var wavPathResult = GetWavPath(entryId);
        if (wavPathResult.IsFailure)
            return Result.Failure(wavPathResult.ErrorMessage ?? "Failed to resolve hotkey audio path.", wavPathResult.Exception);

        string wavPath = wavPathResult.Value;
        if (!File.Exists(wavPath)) 
            return Result.Failure($"Audio file for hotkey '{entry.Hotkey}' does not exist on disk or was not found");

        return await _speechPipeline.PlayWavFileAsync(wavPath, cancellationToken);
    }

    /* Plays the pre-rendered audio associated with a hotkey matching the given key string */
    public async Task<Result> PlayHotkeyByStringAsync(string hotkeyString)
    {
        /* Checks for every entry of the list if it already exists, ignoring Uppercases */
        var entry = _repo.Hotkeys.FirstOrDefault(e => 
            string.Equals(e.Hotkey, hotkeyString, StringComparison.OrdinalIgnoreCase));
        if (entry == null) 
            return Result.Failure($"No hotkey assigned to '{hotkeyString}'");

        /* Plays if exists */
        return await PlayHotkeyAsync(entry.Id);
    }

    /* Deletes a specific hotkey */
    public Result DeleteHotkey(Guid entryId)
    {
        string wavPath;
        Result saveResult;
        lock (_mutationLock)
        {
            /* Checks if the hotkey to delete exists */
            var entry = _repo.Hotkeys.FirstOrDefault(e => e.Id == entryId);
            if (entry == null)
                return Result.Failure($"Hotkey entry '{entryId}' was not found.");

            var wavPathResult = GetWavPath(entryId);
            if (wavPathResult.IsFailure)
                return Result.Failure(wavPathResult.ErrorMessage ?? "Failed to resolve hotkey audio path.", wavPathResult.Exception);

            wavPath = wavPathResult.Value;

            /* Removes entry and saves the new set */
            var entries = _repo.Hotkeys.ToList();
            entries.RemoveAll(e => e.Id == entryId);
            saveResult = _repo.SaveHotkeys(entries);
        }

        if (saveResult.IsFailure)
            return saveResult;

        if (File.Exists(wavPath))
        {
            try { File.Delete(wavPath); } catch { /* Ignore file lock */ }
        }

        return Result.Success();
    }

    /* Resolves the absolute file path for a hotkey WAV audio file */
    private Result<string> GetWavPath(Guid id)
    {
        var profilesDirResult = _pathProvider.GetProfilesDirectory();
        if (profilesDirResult.IsFailure)
            return Result<string>.Failure(profilesDirResult.ErrorMessage ?? "Failed to resolve profiles directory.", profilesDirResult.Exception);

        var activeProfileName = _repo.ProfileData.ActiveProfileName;
        var activeProfile = _repo.ProfileData.Profiles.FirstOrDefault(p =>
                                string.Equals(p.Name, activeProfileName, StringComparison.OrdinalIgnoreCase))
                            ?? _repo.ProfileData.Profiles.FirstOrDefault();

        string folderName = activeProfile?.FolderName ?? ProfileManager.DefaultProfileName;
        return Result<string>.Success(Path.Combine(profilesDirResult.Value, folderName, $"{id}.wav"));
    }
}