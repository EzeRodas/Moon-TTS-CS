using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;

namespace MoonTTS.Core.Services;

/* File Structure:
        - ProfileManager(IConfigurationRepository repo, IPathProvider? pathProvider)
        - GetProfiles() : IReadOnlyList<HotkeyProfile>
        - GetActiveProfile() : HotkeyProfile
        - CreateProfile(string name) : Result
        - RenameProfile(string oldName, string newName) : Result
        - SetActiveProfile(string name) : Result
        - DeleteProfile(string name) : Result
        - DeleteProfileFolder(string profilesDir, string folderName) : void
*/

public class ProfileManager
{
    public const string DefaultProfileName = "Default";

    private readonly IConfigurationRepository _repo;
    private readonly IPathProvider _pathProvider;
    private readonly Lock _mutationLock = new();

    public event Action<HotkeyProfile>? ActiveProfileChanged;
    public event Action? ProfilesListChanged;
    public event Action<HotkeyProfile>? ProfileDeleted;

    /* Initializes the profile manager with repository updates and dynamic path resolution */
    public ProfileManager(IConfigurationRepository repo, IPathProvider? pathProvider = null)
    {
        _repo = repo;
        _pathProvider = pathProvider ?? PlatformPathProvider.Default;

        /* Passes the repository thread so the UI can update */
        _repo.ProfilesChanged += () => ProfilesListChanged?.Invoke();
    }

    /* Returns the profile data */
    private ProfileDataStore Store => _repo.ProfileData;
    
    /* Returns a read-only list of all available hotkey profiles */
    public IReadOnlyList<HotkeyProfile> GetProfiles() => Store.Profiles.AsReadOnly();

    /* Retrieves the currently active hotkey profile, creating a default one if necessary */
    public HotkeyProfile GetActiveProfile()
    {
        lock (_mutationLock)
        {
            if (Store.Profiles.Count == 0)
            {
                var defaultProfile = new HotkeyProfile
                {
                    Name = DefaultProfileName,
                    FolderName = DefaultProfileName
                };
                var newStore = new ProfileDataStore
                {
                    ActiveProfileName = defaultProfile.Name,
                    Profiles = new List<HotkeyProfile> { defaultProfile }
                };
                _repo.SaveProfileData(newStore);
                return defaultProfile;
            }

            var profile = Store.Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, Store.ActiveProfileName, StringComparison.OrdinalIgnoreCase));

            if (profile == null)
            {
                profile = Store.Profiles[0];
                _repo.SetActiveProfile(profile.Name);
            }

            return profile;
        }
    }

    /* Creates a new hotkey profile with a unique folder name */
    public Result CreateProfile(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure("Profile name cannot be empty.");

        var profilesDirResult = _pathProvider.GetProfilesDirectory();
        if (profilesDirResult.IsFailure)
            return Result.Failure(profilesDirResult.ErrorMessage ?? "Failed to resolve profiles directory.", profilesDirResult.Exception);

        string profilesDir = profilesDirResult.Value;
        string trimmedName = name.Trim();

        lock (_mutationLock)
        {
            if (Store.Profiles.Any(p => string.Equals(p.Name, trimmedName, StringComparison.OrdinalIgnoreCase)))
                return Result.Failure($"A profile named '{trimmedName}' already exists.");

            string baseFolder = PathSanitizer.SanitizeFolderName(trimmedName);
            string uniqueFolder = baseFolder;
            int counter = 1;

            /* Prevents collisions when creating default folder names if the user sets an invalid name */
            while (Store.Profiles.Any(p =>
                       string.Equals(p.FolderName, uniqueFolder, StringComparison.OrdinalIgnoreCase)) ||
                   Directory.Exists(Path.Combine(profilesDir, uniqueFolder)))
            {
                uniqueFolder = $"{baseFolder}({counter++})";
            }

            var newProfile = new HotkeyProfile
            {
                Name = trimmedName,
                FolderName = uniqueFolder
            };

            var newStore = new ProfileDataStore
            {
                ActiveProfileName = Store.ActiveProfileName,
                Profiles = Store.Profiles.ToList()
            };
            newStore.Profiles.Add(newProfile);

            try
            {
                Directory.CreateDirectory(Path.Combine(profilesDir, uniqueFolder));
            }
            catch (Exception ex)
            {
                return Result.Failure($"Failed to create profile folder: {ex.Message}", ex);
            }

            return _repo.SaveProfileData(newStore);
        }
    }

    /* Sets the active hotkey profile by name */
    public Result SetActiveProfile(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure("Profile name cannot be empty.");

        HotkeyProfile target;
        Result saveResult;
        lock (_mutationLock)
        {
            /* Searches for the profile whose name matches */
            var found = Store.Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

            if (found == null)
                return Result.Failure($"Profile '{name}' was not found.");

            if (string.Equals(Store.ActiveProfileName, found.Name, StringComparison.OrdinalIgnoreCase))
                return Result.Success();

            target = found;
            saveResult = _repo.SetActiveProfile(target.Name);
        }

        if (saveResult.IsFailure)
            return saveResult;

        ActiveProfileChanged?.Invoke(target);
        return Result.Success();
    }

    /* Renames an existing hotkey profile and updates its folder on disk */
    public Result RenameProfile(string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(oldName))
            return Result.Failure("Current profile name cannot be empty.");
        if (string.IsNullOrWhiteSpace(newName))
            return Result.Failure("New profile name cannot be empty.");

        var profilesDirResult = _pathProvider.GetProfilesDirectory();
        if (profilesDirResult.IsFailure)
            return Result.Failure(profilesDirResult.ErrorMessage ?? "Failed to resolve profiles directory.", profilesDirResult.Exception);

        string profilesDir = profilesDirResult.Value;
        string trimmedOld = oldName.Trim();
        string trimmedNew = newName.Trim();

        HotkeyProfile? updatedActive = null;
        Result saveResult;
        lock (_mutationLock)
        {
            var target = Store.Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, trimmedOld, StringComparison.OrdinalIgnoreCase));

            if (target == null)
                return Result.Failure($"Profile '{trimmedOld}' was not found.");

            if (string.Equals(target.Name, trimmedNew, StringComparison.Ordinal))
                return Result.Success();

            if (Store.Profiles.Any(p =>
                    !ReferenceEquals(p, target) &&
                    string.Equals(p.Name, trimmedNew, StringComparison.OrdinalIgnoreCase)))
            {
                return Result.Failure($"A profile named '{trimmedNew}' already exists.");
            }

            string baseFolder = PathSanitizer.SanitizeFolderName(trimmedNew);
            string uniqueFolder = baseFolder;
            int counter = 1;

            while (Store.Profiles.Any(p =>
                       !ReferenceEquals(p, target) &&
                       string.Equals(p.FolderName, uniqueFolder, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.Equals(target.FolderName, uniqueFolder, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(Path.Combine(profilesDir, uniqueFolder))))
            {
                uniqueFolder = $"{baseFolder}({counter++})";
            }

            string oldFolderPath = Path.Combine(profilesDir, target.FolderName);
            string newFolderPath = Path.Combine(profilesDir, uniqueFolder);

            if (!string.Equals(oldFolderPath, newFolderPath, StringComparison.Ordinal))
            {
                try
                {
                    if (Directory.Exists(oldFolderPath))
                    {
                        if (string.Equals(oldFolderPath, newFolderPath, StringComparison.OrdinalIgnoreCase))
                        {
                            /* Case-only renames on Windows/macOS require a two-step move via a temp directory */
                            string tempFolderPath = Path.Combine(profilesDir, $".rename_{Guid.NewGuid():N}");
                            Directory.Move(oldFolderPath, tempFolderPath);
                            Directory.Move(tempFolderPath, newFolderPath);
                        }
                        else
                        {
                            Directory.Move(oldFolderPath, newFolderPath);
                        }
                    }
                    else
                    {
                        Directory.CreateDirectory(newFolderPath);
                    }
                }
                catch (Exception ex)
                {
                    return Result.Failure($"Failed to rename profile folder: {ex.Message}", ex);
                }
            }

            bool wasActive = string.Equals(Store.ActiveProfileName, target.Name, StringComparison.OrdinalIgnoreCase);

            var newStore = new ProfileDataStore
            {
                ActiveProfileName = wasActive ? trimmedNew : Store.ActiveProfileName,
                Profiles = Store.Profiles.Select(p => ReferenceEquals(p, target)
                    ? new HotkeyProfile
                    {
                        Name = trimmedNew,
                        FolderName = uniqueFolder,
                        Entries = p.Entries
                    }
                    : p).ToList()
            };

            saveResult = _repo.SaveProfileData(newStore);
            if (saveResult.IsSuccess && wasActive)
            {
                updatedActive = newStore.Profiles.First(p =>
                    string.Equals(p.Name, trimmedNew, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (saveResult.IsFailure)
            return saveResult;

        if (updatedActive != null)
            ActiveProfileChanged?.Invoke(updatedActive);

        return Result.Success();
    }

    /* Deletes a profile by name and falls back to default profile if the deleted profile was active */
    public Result DeleteProfile(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure("Profile name cannot be empty.");

        var profilesDirResult = _pathProvider.GetProfilesDirectory();
        if (profilesDirResult.IsFailure)
            return Result.Failure(profilesDirResult.ErrorMessage ?? "Failed to resolve profiles directory.", profilesDirResult.Exception);

        string profilesDir = profilesDirResult.Value;

        HotkeyProfile target;
        HotkeyProfile? nextActive = null;
        lock (_mutationLock)
        {
            var found = Store.Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

            if (found == null)
                return Result.Failure($"Profile '{name}' was not found.");

            target = found;
            var newStore = new ProfileDataStore
            {
                ActiveProfileName = Store.ActiveProfileName,
                Profiles = Store.Profiles.ToList()
            };

            /* If there's only one profile left, creates a new "Default" profile and sets it as active */
            if (Store.Profiles.Count <= 1)
            {
                var defaultProfile = new HotkeyProfile { Name = DefaultProfileName, FolderName = DefaultProfileName };
                newStore.Profiles.Remove(target);
                newStore.Profiles.Add(defaultProfile);
                newStore.ActiveProfileName = DefaultProfileName;

                var saveResult = _repo.SaveProfileData(newStore);
                if (saveResult.IsFailure)
                    return saveResult;

                var setActiveResult = _repo.SetActiveProfile(DefaultProfileName);
                if (setActiveResult.IsFailure)
                    return setActiveResult;

                nextActive = defaultProfile;
            }
            else
            {
                bool wasActive = string.Equals(Store.ActiveProfileName, target.Name, StringComparison.OrdinalIgnoreCase);
                newStore.Profiles.RemoveAll(p => string.Equals(p.Name, target.Name, StringComparison.OrdinalIgnoreCase));

                if (wasActive)
                {
                    var fallback = newStore.Profiles.FirstOrDefault(p =>
                        string.Equals(p.Name, DefaultProfileName, StringComparison.OrdinalIgnoreCase)) ?? newStore.Profiles[0];

                    newStore.ActiveProfileName = fallback.Name;
                    var saveResult = _repo.SaveProfileData(newStore);
                    if (saveResult.IsFailure)
                        return saveResult;

                    var setActiveResult = _repo.SetActiveProfile(fallback.Name);
                    if (setActiveResult.IsFailure)
                        return setActiveResult;

                    nextActive = fallback;
                }
                else
                {
                    var saveResult = _repo.SaveProfileData(newStore);
                    if (saveResult.IsFailure)
                        return saveResult;
                }
            }
        }

        DeleteProfileFolder(profilesDir, target.FolderName);
        ProfileDeleted?.Invoke(target);
        if (nextActive != null)
            ActiveProfileChanged?.Invoke(nextActive);

        return Result.Success();
    }
    
    /* Deletes a profile's folder and all contained audio and configuration files from disk */
    private static void DeleteProfileFolder(string profilesDir, string folderName)
    {
        string folderPath = Path.Combine(profilesDir, folderName);
        if (Directory.Exists(folderPath))
        {
            try { Directory.Delete(folderPath, recursive: true); } catch { /* Ignore if locked */ }
        }
    }
}