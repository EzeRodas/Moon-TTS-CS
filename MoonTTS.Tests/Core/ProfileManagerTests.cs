using MoonTTS.Core.Services;
using MoonTTS.Domain.Entities;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - ProfileManagerTests (Class)
            - _pathProvider
            - _repo
            - _sut
            - ProfileManagerTests()
            - Dispose()
            - GetProfilesDir()
            - CreateProfileFolderOnDisk(string folderName)
            - GetProfiles_WithSeededProfiles_ReturnsAllConfiguredProfiles()
            - GetActiveProfile_WithDifferentCaseName_MatchesCaseInsensitively()
            - GetActiveProfile_WhenActiveNameMissingFromStore_FallsBackToFirstProfileAndUpdatesRepo()
            - GetActiveProfile_WhenStoreIsEmpty_CreatesAndReturnsDefaultProfile()
            - CreateProfile_WithNullOrEmptyOrWhitespaceName_ReturnsFailure(string? name)
            - CreateProfile_WithDuplicateNameCaseInsensitive_ReturnsFailure()
            - CreateProfile_WithValidName_CreatesSanitizedFolderSavesStoreAndFiresProfilesListChanged()
            - CreateProfile_WhenSanitizedFolderAlreadyExistsOnDisk_DisambiguatesWithCounter()
            - CreateProfile_WhenFolderNameCollidesInMultipleProfiles_DisambiguatesWithNextCounter()
            - CreateProfile_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
            - SetActiveProfile_WithNullOrEmptyOrWhitespaceName_ReturnsFailure(string? name)
            - SetActiveProfile_WithUnknownName_ReturnsFailure()
            - SetActiveProfile_WhenAlreadyActiveCaseInsensitive_IsNoOpSuccess()
            - SetActiveProfile_WithExistingInactiveProfile_SwitchesActiveAndFiresEvent()
            - RenameProfile_WithNullOrEmptyOrWhitespaceNames_ReturnsFailure(string? oldName, string? newName)
            - RenameProfile_WithUnknownOldName_ReturnsFailure()
            - RenameProfile_WithDuplicateNewNameCaseInsensitive_ReturnsFailure()
            - RenameProfile_WhenExactSameName_IsNoOpSuccess()
            - RenameProfile_NonActiveProfile_RenamesFolderOnDiskAndUpdatesStoreWithoutFiringActiveChanged()
            - RenameProfile_WhenTargetFolderCollidesInMultipleProfiles_DisambiguatesWithNextCounter()
            - RenameProfile_WhenTargetFolderAlreadyExistsOnDisk_DisambiguatesWithCounter()
            - RenameProfile_CaseOnlyRename_RenamesFolderOnDiskAndUpdatesName()
            - RenameProfile_WhenOldFolderMissingOnDisk_CreatesNewFolder()
            - RenameProfile_WithMultipleProfiles_LeavesOtherProfilesUnchanged()
            - RenameProfile_ActiveProfile_UpdatesActiveProfileNameAndFiresActiveProfileChanged()
            - RenameProfile_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
            - DeleteProfile_WithNullOrEmptyOrWhitespaceName_ReturnsFailure(string? name)
            - DeleteProfile_WithUnknownName_ReturnsFailure()
            - DeleteProfile_NonActiveProfile_DeletesProfileAndFolderAndFiresProfileDeleted()
            - DeleteProfile_ActiveProfileWhenDefaultExists_FallsBackToDefaultAndFiresActiveProfileChanged()
            - DeleteProfile_ActiveProfileWhenNoDefaultExists_FallsBackToFirstRemainingAndFiresActiveProfileChanged()
            - DeleteProfile_LastRemainingProfile_RecreatesDefaultAsActiveAndFiresEvents()
            - DeleteProfile_WhenFolderContainsNestedFiles_DeletesFolderRecursively()
            - DeleteProfile_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
*/

/* Unit tests for ProfileManager lifecycle operations, folder disambiguation, and active-profile fallbacks */
public sealed class ProfileManagerTests : IDisposable
{
    /* Isolated temporary directory provider for the test instance */
    private readonly TestPathProvider _pathProvider;

    /* In-memory repository double for verifying profile store mutations and events */
    private readonly InMemoryConfigurationRepository _repo;

    /* Profile manager instance under test */
    private readonly ProfileManager _sut;

    /* Initializes an isolated test path provider, repository fake, and ProfileManager */
    public ProfileManagerTests()
    {
        _pathProvider = new TestPathProvider();
        _repo = new InMemoryConfigurationRepository();
        _sut = new ProfileManager(_repo, _pathProvider);
    }

    /* Cleans up the temporary root directory created by TestPathProvider */
    public void Dispose() => _pathProvider.Dispose();

    /* Resolves the active temporary profiles directory path */
    private string GetProfilesDir()
    {
        var result = _pathProvider.GetProfilesDirectory();
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        return result.Value;
    }

    /* Creates a profile folder inside the temporary profiles directory */
    private string CreateProfileFolderOnDisk(string folderName)
    {
        string path = Path.Combine(GetProfilesDir(), folderName);
        Directory.CreateDirectory(path);
        return path;
    }

    /* Verifies GetProfiles returns all profiles currently stored in the repository */
    [Fact]
    public void GetProfiles_WithSeededProfiles_ReturnsAllConfiguredProfiles()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Gaming", FolderName = "Gaming" }
            }
        };

        // Act
        var profiles = _sut.GetProfiles();

        // Assert
        Assert.Equal(2, profiles.Count);
        Assert.Equal("Default", profiles[0].Name);
        Assert.Equal("Gaming", profiles[1].Name);
    }

    /* Verifies GetActiveProfile matches ActiveProfileName case-insensitively */
    [Fact]
    public void GetActiveProfile_WithDifferentCaseName_MatchesCaseInsensitively()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "gaming",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Gaming", FolderName = "Gaming" }
            }
        };

        // Act
        var active = _sut.GetActiveProfile();

        // Assert
        Assert.Equal("Gaming", active.Name);
        Assert.Equal("Gaming", active.FolderName);
    }

    /* Verifies GetActiveProfile falls back to the first stored profile when ActiveProfileName does not match any entry */
    [Fact]
    public void GetActiveProfile_WhenActiveNameMissingFromStore_FallsBackToFirstProfileAndUpdatesRepo()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "NonExistent",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Gaming", FolderName = "Gaming" }
            }
        };

        // Act
        var active = _sut.GetActiveProfile();

        // Assert
        Assert.Equal("Default", active.Name);
        Assert.Equal("Default", _repo.ProfileData.ActiveProfileName);
    }

    /* Verifies GetActiveProfile creates, persists, and returns a Default profile when the store is empty */
    [Fact]
    public void GetActiveProfile_WhenStoreIsEmpty_CreatesAndReturnsDefaultProfile()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = ProfileManager.DefaultProfileName,
            Profiles = new List<HotkeyProfile>()
        };

        // Act
        var active = _sut.GetActiveProfile();

        // Assert
        Assert.Equal(ProfileManager.DefaultProfileName, active.Name);
        Assert.Equal(ProfileManager.DefaultProfileName, active.FolderName);
        Assert.Contains(_repo.ProfileData.Profiles, p => p.Name == ProfileManager.DefaultProfileName);
    }

    /* Verifies CreateProfile rejects null, empty, and whitespace profile names */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateProfile_WithNullOrEmptyOrWhitespaceName_ReturnsFailure(string? name)
    {
        // Arrange / Act
        var result = _sut.CreateProfile(name!);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("empty", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _repo.SaveProfileDataCount);
    }

    /* Verifies CreateProfile rejects duplicate profile names case-insensitively and after trimming */
    [Fact]
    public void CreateProfile_WithDuplicateNameCaseInsensitive_ReturnsFailure()
    {
        // Arrange
        _repo.ProfileData.Profiles.Add(new HotkeyProfile { Name = "Gaming", FolderName = "Gaming" });

        // Act
        var result = _sut.CreateProfile("  gaming  ");

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("already exists", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _repo.SaveProfileDataCount);
    }

    /* Verifies CreateProfile creates a sanitized folder on disk, saves the profile, and fires ProfilesListChanged */
    [Fact]
    public void CreateProfile_WithValidName_CreatesSanitizedFolderSavesStoreAndFiresProfilesListChanged()
    {
        // Arrange
        int listChangedCount = 0;
        _sut.ProfilesListChanged += () => listChangedCount++;

        // Act
        var result = _sut.CreateProfile("  Work/Profile  ");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, listChangedCount);
        Assert.Equal(1, _repo.SaveProfileDataCount);
        Assert.Equal(2, _repo.ProfileData.Profiles.Count);

        var created = _repo.ProfileData.Profiles[1];
        Assert.Equal("Work/Profile", created.Name);
        Assert.Equal("Work_Profile", created.FolderName);
        Assert.True(Directory.Exists(Path.Combine(GetProfilesDir(), "Work_Profile")));
    }

    /* Verifies CreateProfile appends (1) when the sanitized folder name already exists on disk */
    [Fact]
    public void CreateProfile_WhenSanitizedFolderAlreadyExistsOnDisk_DisambiguatesWithCounter()
    {
        // Arrange
        CreateProfileFolderOnDisk("Gaming");

        // Act
        var result = _sut.CreateProfile("Gaming");

        // Assert
        Assert.True(result.IsSuccess);
        var created = _repo.ProfileData.Profiles.First(p => p.Name == "Gaming");
        Assert.Equal("Gaming(1)", created.FolderName);
        Assert.True(Directory.Exists(Path.Combine(GetProfilesDir(), "Gaming(1)")));
    }

    /* Verifies CreateProfile disambiguates against multiple existing profile folder entries and increments sequentially */
    [Fact]
    public void CreateProfile_WhenFolderNameCollidesInMultipleProfiles_DisambiguatesWithNextCounter()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "WorkOne", FolderName = "Work" },
                new() { Name = "WorkTwo", FolderName = "Work(1)" },
                new() { Name = "WorkThree", FolderName = "Work(2)" }
            }
        };

        // Act
        var result = _sut.CreateProfile("Work");

        // Assert
        Assert.True(result.IsSuccess);
        var created = _repo.ProfileData.Profiles.First(p => p.Name == "Work");
        Assert.Equal("Work(3)", created.FolderName);
        Assert.True(Directory.Exists(Path.Combine(GetProfilesDir(), "Work(3)")));
    }

    /* Verifies CreateProfile fails and leaves the repository untouched when the path provider fails */
    [Fact]
    public void CreateProfile_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
    {
        // Arrange
        _pathProvider.FailureMessage = "Profiles root unavailable";

        // Act
        var result = _sut.CreateProfile("Gaming");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Profiles root unavailable", result.ErrorMessage);
        Assert.Equal(0, _repo.SaveProfileDataCount);
        Assert.Single(_repo.ProfileData.Profiles);
    }

    /* Verifies SetActiveProfile rejects null, empty, and whitespace profile names */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void SetActiveProfile_WithNullOrEmptyOrWhitespaceName_ReturnsFailure(string? name)
    {
        // Arrange / Act
        var result = _sut.SetActiveProfile(name!);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("empty", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies SetActiveProfile rejects an unknown profile name */
    [Fact]
    public void SetActiveProfile_WithUnknownName_ReturnsFailure()
    {
        // Arrange / Act
        var result = _sut.SetActiveProfile("Unknown");

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("not found", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies SetActiveProfile returns success without firing ActiveProfileChanged when already active */
    [Fact]
    public void SetActiveProfile_WhenAlreadyActiveCaseInsensitive_IsNoOpSuccess()
    {
        // Arrange
        int activeChangedCount = 0;
        _sut.ActiveProfileChanged += _ => activeChangedCount++;

        // Act
        var result = _sut.SetActiveProfile("default");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(0, activeChangedCount);
    }

    /* Verifies SetActiveProfile switches the active profile and raises ActiveProfileChanged */
    [Fact]
    public void SetActiveProfile_WithExistingInactiveProfile_SwitchesActiveAndFiresEvent()
    {
        // Arrange
        _repo.ProfileData.Profiles.Add(new HotkeyProfile { Name = "Gaming", FolderName = "Gaming" });
        HotkeyProfile? switchedTo = null;
        int activeChangedCount = 0;
        _sut.ActiveProfileChanged += p =>
        {
            switchedTo = p;
            activeChangedCount++;
        };

        // Act
        var result = _sut.SetActiveProfile("  gaming  ");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal("Gaming", _repo.ProfileData.ActiveProfileName);
        Assert.Equal(1, activeChangedCount);
        Assert.NotNull(switchedTo);
        Assert.Equal("Gaming", switchedTo.Name);
    }

    /* Verifies RenameProfile rejects null, empty, and whitespace arguments for either parameter */
    [Theory]
    [InlineData(null, "NewName")]
    [InlineData("", "NewName")]
    [InlineData("   ", "NewName")]
    [InlineData("Default", null)]
    [InlineData("Default", "")]
    [InlineData("Default", "   ")]
    public void RenameProfile_WithNullOrEmptyOrWhitespaceNames_ReturnsFailure(string? oldName, string? newName)
    {
        // Arrange / Act
        var result = _sut.RenameProfile(oldName!, newName!);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("empty", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _repo.SaveProfileDataCount);
    }

    /* Verifies RenameProfile returns failure when the target profile does not exist */
    [Fact]
    public void RenameProfile_WithUnknownOldName_ReturnsFailure()
    {
        // Arrange / Act
        var result = _sut.RenameProfile("Missing", "Renamed");

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("not found", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _repo.SaveProfileDataCount);
    }

    /* Verifies RenameProfile rejects renaming to an existing profile name case-insensitively */
    [Fact]
    public void RenameProfile_WithDuplicateNewNameCaseInsensitive_ReturnsFailure()
    {
        // Arrange
        _repo.ProfileData.Profiles.Add(new HotkeyProfile { Name = "Gaming", FolderName = "Gaming" });

        // Act
        var result = _sut.RenameProfile("Gaming", "default");

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("already exists", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _repo.SaveProfileDataCount);
    }

    /* Verifies RenameProfile is a no-op success when old and new trimmed names match with identical casing */
    [Fact]
    public void RenameProfile_WhenExactSameName_IsNoOpSuccess()
    {
        // Arrange
        int activeChangedCount = 0;
        int listChangedCount = 0;
        _sut.ActiveProfileChanged += _ => activeChangedCount++;
        _sut.ProfilesListChanged += () => listChangedCount++;

        // Act
        var result = _sut.RenameProfile("Default", "Default");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(0, _repo.SaveProfileDataCount);
        Assert.Equal(0, activeChangedCount);
        Assert.Equal(0, listChangedCount);
    }

    /* Verifies renaming a non-active profile moves its folder on disk and preserves the active profile */
    [Fact]
    public void RenameProfile_NonActiveProfile_RenamesFolderOnDiskAndUpdatesStoreWithoutFiringActiveChanged()
    {
        // Arrange
        _repo.ProfileData.Profiles.Add(new HotkeyProfile { Name = "Gaming", FolderName = "Gaming" });
        string oldFolder = CreateProfileFolderOnDisk("Gaming");
        string markerFile = Path.Combine(oldFolder, "hotkeys.json");
        File.WriteAllText(markerFile, "[]");

        int activeChangedCount = 0;
        int listChangedCount = 0;
        _sut.ActiveProfileChanged += _ => activeChangedCount++;
        _sut.ProfilesListChanged += () => listChangedCount++;

        // Act
        var result = _sut.RenameProfile("Gaming", "Streaming");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(Directory.Exists(oldFolder));
        string newFolder = Path.Combine(GetProfilesDir(), "Streaming");
        Assert.True(Directory.Exists(newFolder));
        Assert.True(File.Exists(Path.Combine(newFolder, "hotkeys.json")));

        var updated = _repo.ProfileData.Profiles.First(p => p.Name == "Streaming");
        Assert.Equal("Streaming", updated.FolderName);
        Assert.Equal("Default", _repo.ProfileData.ActiveProfileName);
        Assert.Equal(0, activeChangedCount);
        Assert.Equal(1, listChangedCount);
    }

    /* Verifies RenameProfile disambiguates against multiple existing profile folders and increments counter sequentially */
    [Fact]
    public void RenameProfile_WhenTargetFolderCollidesInMultipleProfiles_DisambiguatesWithNextCounter()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Alpha", FolderName = "Alpha" },
                new() { Name = "Beta", FolderName = "Work" },
                new() { Name = "Gamma", FolderName = "Work(1)" },
                new() { Name = "Delta", FolderName = "Work(2)" }
            }
        };

        // Act
        var result = _sut.RenameProfile("Alpha", "Work");

        // Assert
        Assert.True(result.IsSuccess);
        var renamed = _repo.ProfileData.Profiles.First(p => p.Name == "Work");
        Assert.Equal("Work(3)", renamed.FolderName);
        Assert.True(Directory.Exists(Path.Combine(GetProfilesDir(), "Work(3)")));
    }

    /* Verifies RenameProfile disambiguates when an unrelated folder with the sanitized target name already exists on disk */
    [Fact]
    public void RenameProfile_WhenTargetFolderAlreadyExistsOnDisk_DisambiguatesWithCounter()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Alpha", FolderName = "Alpha" }
            }
        };
        string oldFolder = CreateProfileFolderOnDisk("Alpha");
        string orphanFolder = CreateProfileFolderOnDisk("Work");
        File.WriteAllText(Path.Combine(orphanFolder, "orphan.txt"), "keep");

        // Act
        var result = _sut.RenameProfile("Alpha", "Work");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(Directory.Exists(oldFolder));
        Assert.True(File.Exists(Path.Combine(orphanFolder, "orphan.txt")));
        var renamed = _repo.ProfileData.Profiles.First(p => p.Name == "Work");
        Assert.Equal("Work(1)", renamed.FolderName);
        Assert.True(Directory.Exists(Path.Combine(GetProfilesDir(), "Work(1)")));
    }

    /* Verifies case-only rename ("gaming" -> "Gaming") updates the folder casing on disk and stored profile name */
    [Fact]
    public void RenameProfile_CaseOnlyRename_RenamesFolderOnDiskAndUpdatesName()
    {
        // Arrange
        _repo.ProfileData.Profiles.Add(new HotkeyProfile { Name = "gaming", FolderName = "gaming" });
        string oldFolder = CreateProfileFolderOnDisk("gaming");
        File.WriteAllText(Path.Combine(oldFolder, "marker.txt"), "data");

        // Act
        var result = _sut.RenameProfile("gaming", "Gaming");

        // Assert
        Assert.True(result.IsSuccess);
        string expectedFolder = Path.Combine(GetProfilesDir(), "Gaming");
        Assert.True(Directory.Exists(expectedFolder));
        Assert.True(File.Exists(Path.Combine(expectedFolder, "marker.txt")));

        var updated = _repo.ProfileData.Profiles.FirstOrDefault(p => string.Equals(p.Name, "Gaming", StringComparison.Ordinal));
        Assert.NotNull(updated);
        Assert.Equal("Gaming", updated.FolderName);
    }

    /* Verifies RenameProfile creates the new folder on disk when the old folder does not exist */
    [Fact]
    public void RenameProfile_WhenOldFolderMissingOnDisk_CreatesNewFolder()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Ghost", FolderName = "Ghost" }
            }
        };
        string newFolder = Path.Combine(GetProfilesDir(), "Created");
        Assert.False(Directory.Exists(Path.Combine(GetProfilesDir(), "Ghost")));

        // Act
        var result = _sut.RenameProfile("Ghost", "Created");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.True(Directory.Exists(newFolder));
        var updated = _repo.ProfileData.Profiles.First(p => p.Name == "Created");
        Assert.Equal("Created", updated.FolderName);
    }

    /* Verifies RenameProfile updates only the targeted profile and leaves all other profiles unchanged */
    [Fact]
    public void RenameProfile_WithMultipleProfiles_LeavesOtherProfilesUnchanged()
    {
        // Arrange
        var secondEntry = new HotkeyEntry { Id = Guid.NewGuid(), Hotkey = "Ctrl+Alt+S", Text = "Second" };
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "First",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "First", FolderName = "First" },
                new() { Name = "Second", FolderName = "SecondFolder", Entries = new List<HotkeyEntry> { secondEntry } }
            }
        };
        CreateProfileFolderOnDisk("First");

        // Act
        var result = _sut.RenameProfile("First", "RenamedFirst");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, _repo.ProfileData.Profiles.Count);

        var renamed = _repo.ProfileData.Profiles[0];
        Assert.Equal("RenamedFirst", renamed.Name);
        Assert.Equal("RenamedFirst", renamed.FolderName);

        var untouched = _repo.ProfileData.Profiles[1];
        Assert.Equal("Second", untouched.Name);
        Assert.Equal("SecondFolder", untouched.FolderName);
        Assert.Single(untouched.Entries, e => e.Id == secondEntry.Id);
    }

    /* Verifies renaming the active profile updates ActiveProfileName and raises ActiveProfileChanged */
    [Fact]
    public void RenameProfile_ActiveProfile_UpdatesActiveProfileNameAndFiresActiveProfileChanged()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Gaming",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Gaming", FolderName = "Gaming" }
            }
        };
        CreateProfileFolderOnDisk("Gaming");

        HotkeyProfile? activeEventArg = null;
        int activeChangedCount = 0;
        _sut.ActiveProfileChanged += p =>
        {
            activeEventArg = p;
            activeChangedCount++;
        };

        // Act
        var result = _sut.RenameProfile("Gaming", "Work");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal("Work", _repo.ProfileData.ActiveProfileName);
        Assert.Equal(1, activeChangedCount);
        Assert.NotNull(activeEventArg);
        Assert.Equal("Work", activeEventArg.Name);
        Assert.True(Directory.Exists(Path.Combine(GetProfilesDir(), "Work")));
    }

    /* Verifies RenameProfile fails and leaves repository untouched when path provider fails */
    [Fact]
    public void RenameProfile_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
    {
        // Arrange
        _pathProvider.FailureMessage = "Profiles root unavailable";

        // Act
        var result = _sut.RenameProfile("Default", "Main");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Profiles root unavailable", result.ErrorMessage);
        Assert.Equal(0, _repo.SaveProfileDataCount);
        Assert.Equal("Default", _repo.ProfileData.Profiles[0].Name);
    }

    /* Verifies DeleteProfile rejects null, empty, and whitespace names */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void DeleteProfile_WithNullOrEmptyOrWhitespaceName_ReturnsFailure(string? name)
    {
        // Arrange / Act
        var result = _sut.DeleteProfile(name!);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("empty", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _repo.SaveProfileDataCount);
    }

    /* Verifies DeleteProfile returns failure when the target profile does not exist */
    [Fact]
    public void DeleteProfile_WithUnknownName_ReturnsFailure()
    {
        // Arrange / Act
        var result = _sut.DeleteProfile("Missing");

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("not found", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _repo.SaveProfileDataCount);
    }

    /* Verifies deleting a non-active profile deletes its folder, removes it from the store, and fires ProfileDeleted */
    [Fact]
    public void DeleteProfile_NonActiveProfile_DeletesProfileAndFolderAndFiresProfileDeleted()
    {
        // Arrange
        _repo.ProfileData.Profiles.Add(new HotkeyProfile { Name = "Gaming", FolderName = "Gaming" });
        string gamingFolder = CreateProfileFolderOnDisk("Gaming");

        HotkeyProfile? deletedArg = null;
        int deletedCount = 0;
        int activeChangedCount = 0;
        _sut.ProfileDeleted += p =>
        {
            deletedArg = p;
            deletedCount++;
        };
        _sut.ActiveProfileChanged += _ => activeChangedCount++;

        // Act
        var result = _sut.DeleteProfile("gaming");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, deletedCount);
        Assert.Equal(0, activeChangedCount);
        Assert.NotNull(deletedArg);
        Assert.Equal("Gaming", deletedArg.Name);
        Assert.False(Directory.Exists(gamingFolder));
        var remaining = Assert.Single(_repo.ProfileData.Profiles);
        Assert.Equal("Default", remaining.Name);
        Assert.Equal("Default", _repo.ProfileData.ActiveProfileName);
    }

    /* Verifies deleting the active profile falls back to Default when present and fires ActiveProfileChanged */
    [Fact]
    public void DeleteProfile_ActiveProfileWhenDefaultExists_FallsBackToDefaultAndFiresActiveProfileChanged()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Gaming",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Other", FolderName = "Other" },
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Gaming", FolderName = "Gaming" }
            }
        };
        string gamingFolder = CreateProfileFolderOnDisk("Gaming");

        HotkeyProfile? activeChangedArg = null;
        HotkeyProfile? deletedArg = null;
        int setActiveNotificationCount = 0;
        _sut.ActiveProfileChanged += p => activeChangedArg = p;
        _sut.ProfileDeleted += p => deletedArg = p;
        _repo.HotkeysChanged += () => setActiveNotificationCount++;

        // Act
        var result = _sut.DeleteProfile("Gaming");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(Directory.Exists(gamingFolder));
        Assert.Equal("Default", _repo.ProfileData.ActiveProfileName);
        Assert.Equal(1, setActiveNotificationCount);
        Assert.NotNull(activeChangedArg);
        Assert.Equal("Default", activeChangedArg.Name);
        Assert.NotNull(deletedArg);
        Assert.Equal("Gaming", deletedArg.Name);
        Assert.Equal(2, _repo.ProfileData.Profiles.Count);
    }

    /* Verifies deleting the active profile falls back to the first remaining profile when Default does not exist */
    [Fact]
    public void DeleteProfile_ActiveProfileWhenNoDefaultExists_FallsBackToFirstRemainingAndFiresActiveProfileChanged()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Beta",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Alpha", FolderName = "Alpha" },
                new() { Name = "Beta", FolderName = "Beta" }
            }
        };
        string betaFolder = CreateProfileFolderOnDisk("Beta");

        HotkeyProfile? activeChangedArg = null;
        int setActiveNotificationCount = 0;
        _sut.ActiveProfileChanged += p => activeChangedArg = p;
        _repo.HotkeysChanged += () => setActiveNotificationCount++;

        // Act
        var result = _sut.DeleteProfile("Beta");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(Directory.Exists(betaFolder));
        Assert.Equal("Alpha", _repo.ProfileData.ActiveProfileName);
        Assert.Equal(1, setActiveNotificationCount);
        Assert.NotNull(activeChangedArg);
        Assert.Equal("Alpha", activeChangedArg.Name);
        var remaining = Assert.Single(_repo.ProfileData.Profiles);
        Assert.Equal("Alpha", remaining.Name);
    }

    /* Verifies deleting the last remaining profile recreates Default as the active profile */
    [Fact]
    public void DeleteProfile_LastRemainingProfile_RecreatesDefaultAsActiveAndFiresEvents()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Solo",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Solo", FolderName = "Solo" }
            }
        };
        string soloFolder = CreateProfileFolderOnDisk("Solo");

        HotkeyProfile? deletedArg = null;
        HotkeyProfile? activeChangedArg = null;
        int setActiveNotificationCount = 0;
        _sut.ProfileDeleted += p => deletedArg = p;
        _sut.ActiveProfileChanged += p => activeChangedArg = p;
        _repo.HotkeysChanged += () => setActiveNotificationCount++;

        // Act
        var result = _sut.DeleteProfile("Solo");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(Directory.Exists(soloFolder));
        Assert.NotNull(deletedArg);
        Assert.Equal("Solo", deletedArg.Name);

        var recreated = Assert.Single(_repo.ProfileData.Profiles);
        Assert.Equal(ProfileManager.DefaultProfileName, recreated.Name);
        Assert.Equal(ProfileManager.DefaultProfileName, recreated.FolderName);
        Assert.Equal(ProfileManager.DefaultProfileName, _repo.ProfileData.ActiveProfileName);
        Assert.Equal(1, setActiveNotificationCount);
        Assert.NotNull(activeChangedArg);
        Assert.Equal(ProfileManager.DefaultProfileName, activeChangedArg.Name);
    }

    /* Verifies DeleteProfile removes a profile folder recursively when it contains nested directories and files */
    [Fact]
    public void DeleteProfile_WhenFolderContainsNestedFiles_DeletesFolderRecursively()
    {
        // Arrange
        _repo.ProfileData.Profiles.Add(new HotkeyProfile { Name = "Gaming", FolderName = "Gaming" });
        string gamingFolder = CreateProfileFolderOnDisk("Gaming");
        string nestedDir = Path.Combine(gamingFolder, "audio");
        Directory.CreateDirectory(nestedDir);
        File.WriteAllText(Path.Combine(nestedDir, "clip.wav"), "data");

        // Act
        var result = _sut.DeleteProfile("Gaming");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(Directory.Exists(gamingFolder));
        Assert.Single(_repo.ProfileData.Profiles, p => p.Name == "Default");
    }

    /* Verifies DeleteProfile fails and leaves repository untouched when path provider fails */
    [Fact]
    public void DeleteProfile_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
    {
        // Arrange
        _pathProvider.FailureMessage = "Profiles root unavailable";

        // Act
        var result = _sut.DeleteProfile("Default");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Profiles root unavailable", result.ErrorMessage);
        Assert.Equal(0, _repo.SaveProfileDataCount);
        Assert.Single(_repo.ProfileData.Profiles);
    }
}
