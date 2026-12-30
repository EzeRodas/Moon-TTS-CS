namespace MoonTTS.Domain.Entities;

/* Strongly-typed UI localization strings with English fallback defaults */
public sealed class UiStrings
{
    /* Tray Menu & App */
    public string TrayOpen { get; set; } = "Open Moon-TTS";
    public string TraySettings { get; set; } = "Settings";
    public string TrayExit { get; set; } = "Exit";

    /* MainWindow HUD */
    public string AboutTooltip { get; set; } = "About";
    public string AboutAria { get; set; } = "About Moon-TTS on GitHub";
    public string DragWindowAria { get; set; } = "Drag Window";
    public string OpenSettingsAria { get; set; } = "Open Settings";
    public string InputBoxAria { get; set; } = "Text to synthesize";
    public string InsertTextPlaceholder { get; set; } = "Insert text to synthesize";
    public string PauseResumeAria { get; set; } = "Pause or Resume Playback";
    public string StopPlaybackAria { get; set; } = "Stop Playback";
    public string SpeakTextAria { get; set; } = "Speak Text";
    public string HideWindowAria { get; set; } = "Hide Window";
    public string NoModelSelected { get; set; } = "Please select a model before synthesizing.";
    public string SpeechSynthesisFailed { get; set; } = "Speech synthesis failed.";

    /* Quick Settings */
    public string QuickSettingsTitle { get; set; } = "Quick settings";
    public string SwitchSettingsModeAria { get; set; } = "Switch Settings Mode";
    public string AdvancedSettingsTooltip { get; set; } = "Advanced Settings";
    public string CloseSettingsAria { get; set; } = "Close Settings";
    public string CloseEscapeTooltip { get; set; } = "Close (Escape)";
    public string ModelLabel { get; set; } = "Model";
    public string EngineManagementInfoAria { get; set; } = "Engine Management Information";
    public string DownloadEngineInfoTooltip { get; set; } = "To download a TTS Engine please head to the \"Engine Management\" tab on the Advanced Settings menu.";
    public string DownloadEngineHoverTooltip { get; set; } = "To download a TTS Engine please head to the \"Engine Management\" tab on the Advanced Settings menu. Click to open it.";
    public string VoiceLabel { get; set; } = "Voice";
    public string LoadingVoices { get; set; } = "Loading...";
    public string AudioOutputLabel { get; set; } = "Audio Output";
    public string MonitoringLabel { get; set; } = "Monitoring";
    public string UnselectedModel { get; set; } = "Unselected";
    public string DefaultSystemDevice { get; set; } = "Default System Device";

    /* Advanced Sidebar */
    public string BackToQuickSettings { get; set; } = "< Quick Settings";
    public string ExitMoonTts { get; set; } = "Exit Moon-TTS";
    public string AdvancedHeader { get; set; } = "ADVANCED";
    public string GeneralTab { get; set; } = "General";
    public string AudioTab { get; set; } = "Audio";
    public string DictionaryTab { get; set; } = "Dictionary";
    public string TtsEngineTab { get; set; } = "TTS Engine";
    public string EngineManagementTab { get; set; } = "Engine Management";
    public string HotkeysTab { get; set; } = "Hotkeys";
    public string HistoryTab { get; set; } = "History";

    /* General Tab */
    public string GeneralSettingsTitle { get; set; } = "General Settings";
    public string GeneralSettingsDesc { get; set; } = "Configure startup display and window behavior.";
    public string DarkModeLabel { get; set; } = "Dark Mode";
    public string ToggleThemeTooltip { get; set; } = "Switch between Light and Dark mode";
    public string LanguageLabel { get; set; } = "Language";
    public string AlwaysOnTopCheck { get; set; } = "Keep HUD always on top of other windows, including fullscreen and borderless apps";
    public string HideOnSynthCheck { get; set; } = "Hide HUD automatically when speech begins";
    public string QueueSpeechCheck { get; set; } = "Queue speech messages instead of interrupting active playback";
    public string RememberPositionCheck { get; set; } = "Remember HUD window coordinates on screen";
    public string StartMinimizedCheck { get; set; } = "Start minimized to system tray";
    public string CreateVirtualMicCheck { get; set; } = "Create Linux Virtual Microphone null-sink on startup";
    public string OpenLogsButton { get; set; } = "Open Logs Folder";

    /* Audio Tab */
    public string AudioSettingsTitle { get; set; } = "Audio Settings";
    public string AudioPlaybackLabel { get; set; } = "Audio Playback";
    public string AudioMonitoringVirtualMicLabel { get; set; } = "Audio Monitoring (Virtual Mic)";

    /* Dictionary Tab */
    public string PhoneticDictionaryTitle { get; set; } = "Phonetic Dictionary";
    public string AddWordReplacementLabel { get; set; } = "Add Word Replacement";
    public string OriginalWordPlaceholder { get; set; } = "Original word";
    public string SpellingReplacementPlaceholder { get; set; } = "Spelling replacement";
    public string AddButton { get; set; } = "Add";
    public string CaseSensitiveCheck { get; set; } = "Case sensitive";
    public string DeleteDictionaryEntryAria { get; set; } = "Delete Dictionary Entry";
    public string DeleteButton { get; set; } = "Delete";

    /* TTS Engine Tab */
    public string TtsEngineConfigTitle { get; set; } = "TTS Engine Configuration";
    public string ActiveModelLabel { get; set; } = "Active Model";
    public string VoicePresetLabel { get; set; } = "Voice Preset";
    public string SynthesisSpeedLabel { get; set; } = "Synthesis Speed";
    public string CustomModelsDirectoryLabel { get; set; } = "Custom Models Directory";
    public string CustomModelsDirectoryPlaceholder { get; set; } = "Default (~/.local/share/Moon-TTS/models/)";

    /* Engine Management Tab */
    public string EngineManagementTitle { get; set; } = "Engine Management";
    public string EngineManagementDesc { get; set; } = "Manage, download, and delete local neural model files.";
    public string InstalledBadge { get; set; } = "✓ Installed";
    public string DownloadButton { get; set; } = "Download";
    public string CancelDownloadButton { get; set; } = "Cancel";
    public string RescanEnginesButton { get; set; } = "Rescan Engines";
    public string ModelDownloadFailed { get; set; } = "Model download failed.";
    public string ModelDeleteFailed { get; set; } = "Failed to delete model files.";
    public string SizeTagFormat { get; set; } = "Size: {0} MB";
    public string RamUsageTagFormat { get; set; } = "Ram usage: {0} MB";
    public string CpuUsageTagFormat { get; set; } = "CPU usage: {0}";
    public string SingleLanguageTagFormat { get; set; } = "Language: {0}";
    public string MultipleLanguagesTagFormat { get; set; } = "Languages: {0}";

    /* Hotkeys Tab */
    public string GlobalHotkeysTitle { get; set; } = "Global Hotkeys";
    public string GlobalToggleShortcutLabel { get; set; } = "Global Toggle Shortcut";
    public string ActiveProfileLabel { get; set; } = "Active Profile";
    public string RenameButton { get; set; } = "Rename";
    public string ProfileNamePlaceholder { get; set; } = "Profile name...";
    public string SaveButton { get; set; } = "Save";
    public string CancelButton { get; set; } = "Cancel";
    public string ChangeButton { get; set; } = "Change";
    public string PressKeysEscToCancel { get; set; } = "Press keys... (Esc to cancel)";
    public string PressKeys { get; set; } = "Press keys...";
    public string RecordShortcut { get; set; } = "Record shortcut...";
    public string NoneText { get; set; } = "None";
    public string AddPhraseShortcutLabel { get; set; } = "Add Phrase Shortcut";
    public string PhraseToSynthesizePlaceholder { get; set; } = "Phrase to synthesize";
    public string PlayHotkeyPhraseAria { get; set; } = "Play Hotkey Phrase";
    public string DeleteHotkeyAria { get; set; } = "Delete Hotkey";
    public string PlayButton { get; set; } = "Play";

    /* History Tab */
    public string SynthesisHistoryTitle { get; set; } = "Synthesis History";
    public string ClearAllButton { get; set; } = "Clear All";
    public string PlayHistoryEntryAria { get; set; } = "Play History Entry";
    public string DeleteHistoryEntryAria { get; set; } = "Delete History Entry";

    /* Status & Error Messages */
    public string ModelNotInstalled { get; set; } = "Model not installed. For download please head to the advanced settings menu";
    public string ModelSwitchFailed { get; set; } = "Model switch failed.";
    public string ProfileSwitchFailed { get; set; } = "Failed to switch profile.";
    public string ProfileRenameFailed { get; set; } = "Failed to rename profile.";
    public string ProfileCreateFailed { get; set; } = "Failed to create profile.";
    public string ProfileDeleteFailed { get; set; } = "Failed to delete profile.";
    public string PhraseAssignFailed { get; set; } = "Failed to assign phrase shortcut.";
    public string PhrasePlayFailed { get; set; } = "Failed to play hotkey phrase.";
}
