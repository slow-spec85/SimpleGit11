using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Execution;
using SimpleGit11.Tests.TestInfrastructure;

namespace SimpleGit11.Tests.Services;

[TestClass]
public sealed class SettingsServiceTests
{
    [TestMethod]
    public void ShowNavigationQuickActions_DefaultsToVisibleAndSurvivesReload()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);

        Assert.IsTrue(service.Current.ShowNavigationQuickActions);
        service.SetShowNavigationQuickActions(false);
        Assert.IsFalse(CreateService(store).Current.ShowNavigationQuickActions);
        service.SetShowNavigationQuickActions(true);
        Assert.IsTrue(CreateService(store).Current.ShowNavigationQuickActions);
    }

    [TestMethod]
    public void ShowFileFolders_DefaultsToFlatAndSurvivesReload()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);
        Assert.IsFalse(service.Current.ShowFileFolders);
        service.SetShowFileFolders(true);
        Assert.IsTrue(CreateService(store).Current.ShowFileFolders);
        service.SetShowFileFolders(false);
        Assert.IsFalse(CreateService(store).Current.ShowFileFolders);
        store.SetString(nameof(AppSettings.ShowFileFolders), "invalid");
        Assert.IsFalse(CreateService(store).Current.ShowFileFolders);
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow("invalid", false)]
    [DataRow("True", true)]
    [DataRow("False", false)]
    public void RefreshOnWindowActivation_LoadsStoredValueOrDefaultsToFalse(string? storedValue, bool expected)
    {
        MemoryLocalSettingsStore store = new();
        if (storedValue is not null)
        {
            store.SetString(nameof(AppSettings.RefreshOnWindowActivation), storedValue);
        }

        SettingsService service = CreateService(store);

        Assert.AreEqual(expected, service.Current.RefreshOnWindowActivation);
    }

    [TestMethod]
    public void RefreshOnWindowActivation_ChangesImmediatelyAndSurvivesReload()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);

        service.SetRefreshOnWindowActivation(true);

        Assert.IsTrue(service.Current.RefreshOnWindowActivation);
        Assert.IsTrue(CreateService(store).Current.RefreshOnWindowActivation);

        service.SetRefreshOnWindowActivation(false);

        Assert.IsFalse(service.Current.RefreshOnWindowActivation);
        Assert.IsFalse(CreateService(store).Current.RefreshOnWindowActivation);
    }

    [TestMethod]
    public void ChangesPollIntervalSeconds_DefaultsClampsAndSurvivesReload()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);
        Assert.AreEqual(10, service.Current.ChangesPollIntervalSeconds);

        service.SetChangesPollIntervalSeconds(15);
        Assert.AreEqual(15, service.Current.ChangesPollIntervalSeconds);
        Assert.AreEqual(15, CreateService(store).Current.ChangesPollIntervalSeconds);

        service.SetChangesPollIntervalSeconds(1);
        Assert.AreEqual(1, service.Current.ChangesPollIntervalSeconds);
        Assert.AreEqual(1, CreateService(store).Current.ChangesPollIntervalSeconds);

        service.SetChangesPollIntervalSeconds(0);
        Assert.AreEqual(1, CreateService(store).Current.ChangesPollIntervalSeconds);
        store.SetString(nameof(AppSettings.ChangesPollIntervalSeconds), "301");
        Assert.AreEqual(300, CreateService(store).Current.ChangesPollIntervalSeconds);
        store.SetString(nameof(AppSettings.ChangesPollIntervalSeconds), "invalid");
        Assert.AreEqual(10, CreateService(store).Current.ChangesPollIntervalSeconds);
    }

    [TestMethod]
    [DataRow(null, true)]
    [DataRow("False", false)]
    [DataRow("invalid", true)]
    public void BackgroundChangesCheck_LoadsStoredValueOrDefaultsToEnabled(string? storedValue, bool expected)
    {
        MemoryLocalSettingsStore store = new();
        if (storedValue is not null)
        {
            store.SetString(nameof(AppSettings.CheckForChangesInBackground), storedValue);
        }

        Assert.AreEqual(expected, CreateService(store).Current.CheckForChangesInBackground);
    }

    [TestMethod]
    public void BackgroundChangesCheck_SavesImmediatelyAndKeepsThePollingInterval()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);
        service.SetChangesPollIntervalSeconds(15);

        service.SetCheckForChangesInBackground(false);
        Assert.IsFalse(service.Current.CheckForChangesInBackground);
        service = CreateService(store);
        Assert.IsFalse(service.Current.CheckForChangesInBackground);
        Assert.AreEqual(15, service.Current.ChangesPollIntervalSeconds);

        service.SetCheckForChangesInBackground(true);
        service = CreateService(store);
        Assert.IsTrue(service.Current.CheckForChangesInBackground);
        Assert.AreEqual(15, service.Current.ChangesPollIntervalSeconds);
    }

    [TestMethod]
    public void RepositoryOpening_DefaultsPreserveManualFetch()
    {
        SettingsService service = CreateService(new MemoryLocalSettingsStore());
        Assert.IsFalse(service.Current.FetchOnRepositoryOpen);
        Assert.IsFalse(service.Current.PullOnRepositoryOpen);
        Assert.AreEqual(8, service.Current.RecentRepositoriesCount);
        Assert.IsFalse(service.Current.OpenLastRepositoryOnStartup);
    }

    [TestMethod]
    public void RepositoryOpening_PreferencesSurviveReload()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);
        service.SetFetchOnRepositoryOpen(true);
        service.SetPullOnRepositoryOpen(true);
        service.SetRecentRepositoriesCount(12);
        service.SetOpenLastRepositoryOnStartup(true);

        SettingsService reloaded = CreateService(store);
        Assert.IsTrue(reloaded.Current.FetchOnRepositoryOpen);
        Assert.IsTrue(reloaded.Current.PullOnRepositoryOpen);
        Assert.AreEqual(12, reloaded.Current.RecentRepositoriesCount);
        Assert.IsTrue(reloaded.Current.OpenLastRepositoryOnStartup);

        reloaded.SetFetchOnRepositoryOpen(false);
        SettingsService reset = CreateService(store);
        Assert.IsFalse(reset.Current.FetchOnRepositoryOpen);
        Assert.IsTrue(reset.Current.PullOnRepositoryOpen);
    }

    [TestMethod]
    public void ClosingPush_DefaultsToOffAndKeepsScopeWhenDisabled()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);
        Assert.IsFalse(service.Current.PushOnApplicationClose);
        Assert.IsFalse(service.Current.PushAllOnApplicationClose);

        service.SetPushOnApplicationClose(true);
        service.SetPushAllOnApplicationClose(true);
        SettingsService reloaded = CreateService(store);
        Assert.IsTrue(reloaded.Current.PushOnApplicationClose);
        Assert.IsTrue(reloaded.Current.PushAllOnApplicationClose);

        reloaded.SetPushOnApplicationClose(false);
        AppSettings disabled = CreateService(store).Current;
        Assert.IsFalse(disabled.PushOnApplicationClose);
        Assert.IsTrue(disabled.PushAllOnApplicationClose);
    }

    [TestMethod]
    public void RepositoryOpening_InvalidStoredValuesUseDefaults()
    {
        MemoryLocalSettingsStore store = new();
        store.SetString("FetchOnRepositoryOpen", "invalid");
        store.SetString("PullOnRepositoryOpen", "invalid");
        store.SetString("RecentRepositoriesCount", "invalid");
        store.SetString("OpenLastRepositoryOnStartup", "invalid");
        SettingsService service = CreateService(store);
        Assert.IsFalse(service.Current.FetchOnRepositoryOpen);
        Assert.IsFalse(service.Current.PullOnRepositoryOpen);
        Assert.AreEqual(8, service.Current.RecentRepositoriesCount);
        Assert.IsFalse(service.Current.OpenLastRepositoryOnStartup);
    }

    [TestMethod]
    public void DefaultRemote_PersistsPerRepositoryAndSharesPreferenceAcrossWorktrees()
    {
        MemoryLocalSettingsStore store = new();
        store.SetString("DefaultRemoteName", "legacy");
        RepositoryInfo first = new(@"D:\repos\first", "first", "main", @"D:\repos\first\.git");
        RepositoryInfo second = new(@"D:\repos\second", "second", "main");
        RepositoryInfo worktree = new(@"D:\repos\worktree", "worktree", "feature", "d:/REPOS/first/.git/");
        SettingsService service = CreateService(store);
        Assert.IsNull(service.GetDefaultRemoteName(first));
        service.SetDefaultRemoteName(first, "upstream");
        service.SetDefaultRemoteName(second, "backup");

        SettingsService reloaded = CreateService(store);
        Assert.AreEqual("upstream", reloaded.GetDefaultRemoteName(worktree));
        Assert.AreEqual("backup", reloaded.GetDefaultRemoteName(second));
        reloaded.SetDefaultRemoteName(worktree, null);

        Assert.IsNull(CreateService(store).GetDefaultRemoteName(first));
        Assert.AreEqual("backup", CreateService(store).GetDefaultRemoteName(second));
    }

    [TestMethod]
    public void DefaultRemote_IsolatesSshProfilesAndKeepsUnsavedConnectionsSessionOnly()
    {
        MemoryLocalSettingsStore store = new();
        RepositoryInfo repository = new("/repos/project", "project", "main");
        SettingsService first = CreateForProfile("first");
        SettingsService second = CreateForProfile("second");
        SettingsService temporary = CreateForProfile(null);
        first.SetDefaultRemoteName(repository, "upstream");
        temporary.SetDefaultRemoteName(repository, "scratch");

        Assert.AreEqual("upstream", CreateForProfile("first").GetDefaultRemoteName(repository));
        Assert.IsNull(second.GetDefaultRemoteName(repository));
        Assert.AreEqual("scratch", temporary.GetDefaultRemoteName(repository));
        Assert.IsNull(CreateForProfile(null).GetDefaultRemoteName(repository));

        SettingsService CreateForProfile(string? profile) =>
            new(store, new TestExecutionContextService(new InMemoryRepositoryFileSystem(), connectionProfileId: profile));
    }

    [TestMethod]
    public void RecentRepositoriesCount_IsClampedWhenSavedAndLoaded()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);

        service.SetRecentRepositoriesCount(100);
        Assert.AreEqual(50, CreateService(store).Current.RecentRepositoriesCount);

        service.SetRecentRepositoriesCount(0);
        Assert.AreEqual(1, CreateService(store).Current.RecentRepositoriesCount);
    }

    [TestMethod]
    public void Constructor_LoadsAndClampsEditorLineSpacing()
    {
        MemoryLocalSettingsStore store = new();
        store.SetString("EditorLineSpacing", "99");

        SettingsService service = CreateService(store);

        Assert.AreEqual(16, service.Current.EditorLineSpacing);
    }

    [TestMethod]
    public void Constructor_UsesDefaultForInvalidEditorLineSpacing()
    {
        MemoryLocalSettingsStore store = new();
        store.SetString("EditorLineSpacing", "invalid");

        SettingsService service = CreateService(store);

        Assert.AreEqual(AppSettings.DefaultEditorLineSpacing, service.Current.EditorLineSpacing);
    }

    [TestMethod]
    public void SetEditorLineSpacing_PersistsValueAndRaisesAppearanceChanged()
    {
        MemoryLocalSettingsStore store = new();
        SettingsService service = CreateService(store);
        int appearanceChangedCount = 0;
        service.EditorAppearanceChanged += (_, _) => appearanceChangedCount++;

        service.SetEditorLineSpacing(6);
        service.SetEditorLineSpacing(6);

        Assert.AreEqual(6, service.Current.EditorLineSpacing);
        Assert.AreEqual("6", store.GetString("EditorLineSpacing"));
        Assert.AreEqual(1, appearanceChangedCount);
    }

    private static SettingsService CreateService(ILocalSettingsStore store)
    {
        return new SettingsService(store, new TestExecutionContextService(
            new InMemoryRepositoryFileSystem(), RepositoryPathStyle.Windows, isLocal: true));
    }

    private sealed class MemoryLocalSettingsStore : ILocalSettingsStore
    {
        private readonly Dictionary<string, string> _values = [];

        public string? GetString(string key)
        {
            return _values.GetValueOrDefault(key);
        }

        public void SetString(string key, string value)
        {
            _values[key] = value;
        }
    }

}
