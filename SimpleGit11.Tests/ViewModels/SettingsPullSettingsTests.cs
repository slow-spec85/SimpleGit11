using System.Reflection;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;
using SimpleGit11.Services.Git.Execution;
using SimpleGit11.Services.Execution;
using SimpleGit11.Tests.TestInfrastructure;
using SimpleGit11.ViewModels;

namespace SimpleGit11.Tests.ViewModels;

[TestClass]
public sealed class SettingsPullSettingsTests
{
    [TestMethod]
    public void RepositorySettingsTitle_UpdatesWhenRepositoryChanges()
    {
        Fixture fixture = new();
        List<string> titles = [];
        fixture.ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.RepositorySettingsTitle))
            {
                titles.Add(fixture.ViewModel.RepositorySettingsTitle);
            }
        };

        Assert.AreEqual("NoRepositoryOpen", fixture.ViewModel.RepositorySettingsTitle);

        fixture.OpenRepository();
        fixture.MainWindow.SetCurrentRepository(new RepositoryInfo(Environment.CurrentDirectory, "other", "main"), []);
        fixture.MainWindow.CloseCurrentRepository();

        CollectionAssert.AreEqual(new[] { "Repository: test", "Repository: other", "NoRepositoryOpen" }, titles);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ShowNavigationQuickActions_LoadsSavesAndNotifiesTheMainWindow(bool initialValue)
    {
        AppSettings settings = new() { ShowNavigationQuickActions = initialValue };
        List<bool> writes = [];
        ISettingsService service = ServiceStub.Create<ISettingsService>((method, args) =>
        {
            if (method == "get_Current") { return settings; }
            if (method == "SetShowNavigationQuickActions")
            {
                settings.ShowNavigationQuickActions = (bool)args![0]!;
                writes.Add(settings.ShowNavigationQuickActions);
                return null;
            }
            throw new NotSupportedException(method);
        });
        Fixture fixture = new(service);
        List<bool> updates = [];
        fixture.MainWindow.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.ShowNavigationQuickActions))
            {
                updates.Add(fixture.MainWindow.ShowNavigationQuickActions);
            }
        };

        Assert.AreEqual(initialValue, fixture.ViewModel.ShowNavigationQuickActions);
        Assert.AreEqual(initialValue, fixture.MainWindow.ShowNavigationQuickActions);
        Assert.IsEmpty(writes);

        fixture.ViewModel.ShowNavigationQuickActions = !initialValue;
        fixture.ViewModel.ShowNavigationQuickActions = initialValue;

        CollectionAssert.AreEqual(new[] { !initialValue, initialValue }, writes);
        CollectionAssert.AreEqual(writes, updates);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ShowFileFolders_LoadsSavesAndUpdatesAllExistingTrees(bool initialValue)
    {
        AppSettings settings = new() { ShowFileFolders = initialValue };
        StrongReferenceMessenger messenger = new();
        List<bool> writes = [];
        ISettingsService service = ServiceStub.Create<ISettingsService>((method, args) =>
        {
            if (method == "get_Current") { return settings; }
            if (method == "SetShowFileFolders")
            {
                settings.ShowFileFolders = (bool)args![0]!;
                writes.Add(settings.ShowFileFolders);
                return null;
            }
            throw new NotSupportedException(method);
        });
        Fixture fixture = new(service, messenger);
        ChangedFileTreeViewModel history = new(settings.ShowFileFolders, messenger);
        ChangedFileTreeViewModel changes = new(settings.ShowFileFolders, messenger);
        Assert.AreEqual(initialValue, fixture.ViewModel.ShowFileFolders);
        Assert.AreEqual(initialValue, history.ShowFolders);
        Assert.IsEmpty(writes);
        fixture.ViewModel.ShowFileFolders = !initialValue;
        Assert.AreEqual(!initialValue, history.ShowFolders);
        Assert.AreEqual(!initialValue, changes.ShowFolders);
        Assert.AreEqual(!initialValue, new ChangedFileTreeViewModel(settings.ShowFileFolders, messenger).ShowFolders);
        fixture.ViewModel.ShowFileFolders = initialValue;
        Assert.AreEqual(initialValue, history.ShowFolders);
        Assert.AreEqual(initialValue, changes.ShowFolders);
        CollectionAssert.AreEqual(new[] { !initialValue, initialValue }, writes);
    }

    [TestMethod]
    public async Task Refresh_PreservesUnsavedTextAndPullOptionsButLoadsExternalChangesIntoUneditedFields()
    {
        Fixture fixture = new();
        fixture.OpenRepository();
        fixture.Runner.SetValues("--global", "false", "true");
        await fixture.ViewModel.RefreshSettingsAsync();
        fixture.ViewModel.GlobalRepositoryUserName = "Unsaved global name";
        fixture.ViewModel.RepositoryEmail = "unsaved@example.test";
        fixture.ViewModel.SelectedGlobalPullRebase = fixture.ViewModel.GlobalPullRebaseOptions[2];
        fixture.Runner.SetValues("--global", "interactive", "only");

        await fixture.ViewModel.RefreshSettingsAsync();

        Assert.AreEqual("Unsaved global name", fixture.ViewModel.GlobalRepositoryUserName);
        Assert.AreEqual("unsaved@example.test", fixture.ViewModel.RepositoryEmail);
        Assert.AreEqual("true", fixture.ViewModel.SelectedGlobalPullRebase.Value);
        Assert.AreEqual("only", fixture.ViewModel.SelectedGlobalPullFastForward.Value);
        Assert.IsEmpty(fixture.Runner.PullWrites);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RefreshOnWindowActivation_LoadsWithoutWritingAndSavesToggleImmediately(bool initialValue)
    {
        AppSettings settings = new() { RefreshOnWindowActivation = initialValue };
        List<bool> writes = [];
        ISettingsService service = ServiceStub.Create<ISettingsService>((method, args) =>
        {
            switch (method)
            {
                case "get_Current":
                    return settings;
                case "SetRefreshOnWindowActivation":
                    settings.RefreshOnWindowActivation = (bool)args![0]!;
                    writes.Add(settings.RefreshOnWindowActivation);
                    return null;
                default:
                    throw new NotSupportedException(method);
            }
        });
        Fixture fixture = new(service);

        Assert.AreEqual(initialValue, fixture.ViewModel.RefreshOnWindowActivation);
        Assert.IsEmpty(writes);

        fixture.ViewModel.RefreshOnWindowActivation = !initialValue;
        fixture.ViewModel.RefreshOnWindowActivation = initialValue;

        Assert.AreEqual(initialValue, settings.RefreshOnWindowActivation);
        CollectionAssert.AreEqual(new[] { !initialValue, initialValue }, writes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BackgroundChangesCheck_LoadsWithoutWritingAndSavesToggleImmediately(bool initialValue)
    {
        AppSettings settings = new() { CheckForChangesInBackground = initialValue };
        List<bool> writes = [];
        ISettingsService service = ServiceStub.Create<ISettingsService>((method, args) =>
        {
            if (method == "get_Current") { return settings; }
            if (method == "SetCheckForChangesInBackground")
            {
                writes.Add((bool)args![0]!);
                return null;
            }
            throw new NotSupportedException(method);
        });
        Fixture fixture = new(service);

        Assert.AreEqual(initialValue, fixture.ViewModel.CheckForChangesInBackground);
        Assert.IsEmpty(writes);

        fixture.ViewModel.CheckForChangesInBackground = !initialValue;

        CollectionAssert.AreEqual(new[] { !initialValue }, writes);
    }

    [TestMethod]
    public void RepositoryOpeningAndClosingSettings_LoadAndSaveImmediately()
    {
        AppSettings settings = new()
        {
            FetchOnRepositoryOpen = true,
            PullOnRepositoryOpen = true,
            PushOnApplicationClose = true,
            PushAllOnApplicationClose = true
        };
        int writes = 0;
        ISettingsService service = ServiceStub.Create<ISettingsService>((method, args) =>
        {
            switch (method)
            {
                case "get_Current": return settings;
                case "SetFetchOnRepositoryOpen": settings.FetchOnRepositoryOpen = (bool)args![0]!; break;
                case "SetPullOnRepositoryOpen": settings.PullOnRepositoryOpen = (bool)args![0]!; break;
                case "SetPushOnApplicationClose": settings.PushOnApplicationClose = (bool)args![0]!; break;
                case "SetPushAllOnApplicationClose": settings.PushAllOnApplicationClose = (bool)args![0]!; break;
                default: throw new NotSupportedException(method);
            }
            writes++;
            return null;
        });
        Fixture fixture = new(service);
        Assert.IsTrue(fixture.ViewModel.FetchOnRepositoryOpen);
        Assert.IsTrue(fixture.ViewModel.PullOnRepositoryOpen);
        Assert.IsTrue(fixture.ViewModel.PushOnApplicationClose);
        Assert.IsTrue(fixture.ViewModel.PushAllOnApplicationClose);
        Assert.AreEqual(0, writes);

        fixture.ViewModel.FetchOnRepositoryOpen = false;
        fixture.ViewModel.PullOnRepositoryOpen = false;
        fixture.ViewModel.PushOnApplicationClose = false;
        fixture.ViewModel.PushAllOnApplicationClose = false;
        Assert.IsFalse(settings.FetchOnRepositoryOpen);
        Assert.IsFalse(settings.PullOnRepositoryOpen);
        Assert.IsFalse(settings.PushOnApplicationClose);
        Assert.IsFalse(settings.PushAllOnApplicationClose);
        Assert.AreEqual(4, writes);
    }

    [TestMethod]
    public async Task DefaultRemoteOptions_FollowCurrentRepositoryAndSaveOnlyExplicitSelections()
    {
        RepositoryInfo first = new("C:/first", "first", "main");
        RepositoryInfo second = new("C:/second", "second", "main");
        Dictionary<RepositoryInfo, string?> preferences = new() { [first] = "upstream" };
        int writes = 0;
        ISettingsService service = ServiceStub.Create<ISettingsService>((method, args) =>
        {
            switch (method)
            {
                case "get_Current": return new AppSettings();
                case "GetDefaultRemoteName": return preferences.GetValueOrDefault((RepositoryInfo)args![0]!);
                case "SetDefaultRemoteName":
                    preferences[(RepositoryInfo)args![0]!] = (string?)args[1];
                    writes++;
                    return null;
                default: throw new NotSupportedException(method);
            }
        });
        Fixture fixture = new(service);
        SettingsViewModel viewModel = fixture.ViewModel;
        Assert.AreEqual("DefaultRemoteNoneOption", viewModel.DefaultRemoteOptions.Single().DisplayName);
        Assert.IsNull(viewModel.SelectedDefaultRemote!.Value);

        fixture.Remotes = [new("origin", ".", "."), new("upstream", ".", ".")];
        fixture.MainWindow.SetCurrentRepository(first, []);
        await viewModel.RefreshSettingsAsync();
        CollectionAssert.AreEqual(new string?[] { null, "origin", "upstream" },
            viewModel.DefaultRemoteOptions.Select(option => option.Value).ToArray());
        Assert.AreEqual("upstream", viewModel.SelectedDefaultRemote!.Value);
        SettingsViewModel.ConfigOption previousOption = viewModel.DefaultRemoteOptions[1];

        fixture.MainWindow.SetCurrentRepository(second, []);
        Assert.IsNull(viewModel.DefaultRemoteOptions.Single().Value);
        await viewModel.RefreshSettingsAsync();
        Assert.AreSame(viewModel.DefaultRemoteOptions[0], viewModel.SelectedDefaultRemote);
        viewModel.SelectedDefaultRemote = previousOption;
        Assert.AreEqual(0, writes);
        viewModel.SelectedDefaultRemote = viewModel.DefaultRemoteOptions[1];
        Assert.AreEqual("origin", preferences[second]);
        Assert.AreEqual("upstream", preferences[first]);
        viewModel.SelectedDefaultRemote = viewModel.DefaultRemoteOptions[0];
        Assert.IsNull(preferences[second]);

        fixture.MainWindow.SetCurrentRepository(first, []);
        fixture.Remotes = [];
        await viewModel.RefreshSettingsAsync();
        Assert.AreSame(viewModel.DefaultRemoteOptions.Single(), viewModel.SelectedDefaultRemote);
        Assert.AreEqual("upstream", preferences[first]);
        Assert.AreEqual(2, writes);

        fixture.MainWindow.CloseCurrentRepository();
        Assert.IsNull(viewModel.DefaultRemoteOptions.Single().Value);
    }

    [TestMethod]
    [DataRow(null, null)]
    [DataRow("m", "yes")]
    [DataRow("", "unexpected")]
    public async Task Save_UnchangedValuesInBothScopesArePreserved(string? rebase, string? fastForward)
    {
        Fixture fixture = new();
        fixture.Runner.SetValues("--global", rebase, fastForward);
        fixture.Runner.SetValues("--local", rebase, fastForward);
        fixture.OpenRepository();

        await fixture.ViewModel.RefreshSettingsAsync();

        Assert.IsTrue(fixture.ViewModel.IsGlobalPullSettingsLoaded);
        Assert.IsTrue(fixture.ViewModel.IsRepositoryPullSettingsLoaded);
        Assert.AreEqual(rebase, fixture.ViewModel.SelectedGlobalPullRebase.Value);
        Assert.AreEqual(fastForward, fixture.ViewModel.SelectedGlobalPullFastForward.Value);
        Assert.AreEqual(rebase, fixture.ViewModel.SelectedRepositoryPullRebase.Value);
        Assert.AreEqual(fastForward, fixture.ViewModel.SelectedRepositoryPullFastForward.Value);
        await fixture.ViewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.IsEmpty(fixture.Runner.PullWrites);
        Assert.AreEqual("RepositorySettingsSaved", fixture.ViewModel.RepositorySettingsStatus);
    }

    [TestMethod]
    public async Task Refresh_ScopesKeepIndependentOptionsAndSelections()
    {
        Fixture fixture = new();
        fixture.Runner.SetValues("--global", "m", "yes");
        fixture.Runner.SetValues("--local", "interactive", "only");
        fixture.OpenRepository();

        await fixture.ViewModel.RefreshSettingsAsync();

        Assert.AreEqual("m", fixture.ViewModel.SelectedGlobalPullRebase.DisplayName);
        Assert.AreEqual("yes", fixture.ViewModel.SelectedGlobalPullFastForward.DisplayName);
        Assert.AreEqual("interactive", fixture.ViewModel.SelectedRepositoryPullRebase.Value);
        Assert.AreEqual("only", fixture.ViewModel.SelectedRepositoryPullFastForward.Value);
        Assert.IsFalse(fixture.ViewModel.RepositoryPullRebaseOptions.Any(option => option.Value == "m"));
        Assert.IsFalse(fixture.ViewModel.RepositoryPullFastForwardOptions.Any(option => option.Value == "yes"));

        fixture.Runner.SetValues("--global", "", null);
        await fixture.ViewModel.RefreshSettingsAsync();
        Assert.AreEqual("PullEmptyValue", fixture.ViewModel.SelectedGlobalPullRebase.DisplayName);
        Assert.IsFalse(fixture.ViewModel.GlobalPullRebaseOptions.Any(option => option.Value == "m"));
        Assert.AreEqual("only", fixture.ViewModel.SelectedRepositoryPullFastForward.Value);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Save_OnlyChangesSelectedScopeAndSupportsUnset(bool local)
    {
        Fixture fixture = new();
        fixture.OpenRepository();
        await fixture.ViewModel.RefreshSettingsAsync();
        SettingsViewModel viewModel = fixture.ViewModel;
        if (local)
        {
            viewModel.SelectedRepositoryPullRebase = viewModel.RepositoryPullRebaseOptions.Single(option => option.Value == "false");
            viewModel.SelectedRepositoryPullFastForward = viewModel.RepositoryPullFastForwardOptions.Single(option => option.Value == "true");
        }
        else
        {
            viewModel.SelectedGlobalPullRebase = viewModel.GlobalPullRebaseOptions.Single(option => option.Value == "false");
            viewModel.SelectedGlobalPullFastForward = viewModel.GlobalPullFastForwardOptions.Single(option => option.Value == "true");
        }

        await viewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);

        string scope = local ? "--local" : "--global";
        CollectionAssert.AreEqual(new[]
        {
            $"config {scope} --replace-all pull.rebase false",
            $"config {scope} --replace-all pull.ff true"
        }, fixture.Runner.PullWrites);
        await viewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.HasCount(2, fixture.Runner.PullWrites);

        if (local)
        {
            viewModel.SelectedRepositoryPullRebase = viewModel.RepositoryPullRebaseOptions[0];
        }
        else
        {
            viewModel.SelectedGlobalPullRebase = viewModel.GlobalPullRebaseOptions[0];
        }

        await viewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.AreEqual($"config {scope} --unset-all pull.rebase", fixture.Runner.PullWrites[^1]);
        Assert.HasCount(3, fixture.Runner.PullWrites);
    }

    [TestMethod]
    [DataRow("global")]
    [DataRow("local")]
    public async Task SaveFromGitTab_WritesOnlyItsOwnScope(string scope)
    {
        Fixture fixture = new();
        fixture.OpenRepository();
        await fixture.ViewModel.RefreshSettingsAsync();
        SettingsViewModel viewModel = fixture.ViewModel;
        viewModel.SelectedGlobalPullRebase = viewModel.GlobalPullRebaseOptions.Single(option => option.Value == "false");
        viewModel.SelectedRepositoryPullRebase = viewModel.RepositoryPullRebaseOptions.Single(option => option.Value == "true");

        await viewModel.SaveRepositorySettingsCommand.ExecuteAsync(scope);

        string expectedValue = scope == "global" ? "false" : "true";
        CollectionAssert.AreEqual(new[] { $"config --{scope} --replace-all pull.rebase {expectedValue}" }, fixture.Runner.PullWrites);
    }

    [TestMethod]
    public async Task Refresh_ClosingRepositoryDiscardsItsUnsavedPullSettings()
    {
        Fixture fixture = new();
        fixture.OpenRepository();
        await fixture.ViewModel.RefreshSettingsAsync();
        fixture.ViewModel.SelectedRepositoryPullRebase = fixture.ViewModel.RepositoryPullRebaseOptions[1];

        fixture.MainWindow.CloseCurrentRepository();
        await fixture.ViewModel.RefreshSettingsAsync();
        await fixture.ViewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);

        Assert.IsFalse(fixture.ViewModel.IsRepositoryPullSettingsLoaded);
        Assert.IsNull(fixture.ViewModel.SelectedRepositoryPullRebase.Value);
        Assert.IsEmpty(fixture.Runner.PullWrites);
        Assert.IsTrue(fixture.ViewModel.IsGlobalPullSettingsLoaded);
    }

    [TestMethod]
    [DataRow("--global")]
    [DataRow("--local")]
    public async Task Refresh_FailedReadClearsSavedSnapshotAndPreventsPullWrites(string scope)
    {
        Fixture fixture = new();
        fixture.OpenRepository();
        await fixture.ViewModel.RefreshSettingsAsync();
        fixture.Runner.FailReadScope = scope;

        await fixture.ViewModel.RefreshSettingsAsync();
        fixture.ViewModel.SelectedGlobalPullRebase = fixture.ViewModel.GlobalPullRebaseOptions[0];
        fixture.ViewModel.SelectedRepositoryPullRebase = fixture.ViewModel.RepositoryPullRebaseOptions[1];
        if (scope == "--global")
        {
            fixture.ViewModel.SelectedGlobalPullRebase = fixture.ViewModel.GlobalPullRebaseOptions[1];
            Assert.IsFalse(fixture.ViewModel.IsGlobalPullSettingsLoaded);
        }

        Assert.IsFalse(fixture.ViewModel.IsRepositoryPullSettingsLoaded);
        await fixture.ViewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.IsEmpty(fixture.Runner.PullWrites);
    }

    [TestMethod]
    public async Task Save_PartialFailureRetriesOnlyTheFailedValue()
    {
        Fixture fixture = new();
        await fixture.ViewModel.RefreshSettingsAsync();
        fixture.ViewModel.SelectedGlobalPullRebase = fixture.ViewModel.GlobalPullRebaseOptions[1];
        fixture.ViewModel.SelectedGlobalPullFastForward = fixture.ViewModel.GlobalPullFastForwardOptions[1];
        fixture.Runner.FailWriteKey = "pull.ff";

        await fixture.ViewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.AreEqual("", fixture.ViewModel.RepositorySettingsStatus);
        Assert.AreEqual("GitConfigSaveFailed", fixture.MainWindow.NotificationMessage);

        fixture.Runner.FailWriteKey = null;
        await fixture.ViewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[]
        {
            "config --global --replace-all pull.rebase false",
            "config --global --replace-all pull.ff true",
            "config --global --replace-all pull.ff true"
        }, fixture.Runner.PullWrites);
        Assert.AreEqual("RepositorySettingsSaved", fixture.ViewModel.RepositorySettingsStatus);
    }

    [TestMethod]
    [DataRow("--global")]
    [DataRow("--local")]
    public async Task FileMode_LoadsPreservesEditsSavesAndRemovesOnlyAtSelectedScope(string scope)
    {
        Fixture fixture = new();
        fixture.OpenRepository();
        fixture.Runner.SetValue(scope, "core.filemode", "false");
        await fixture.ViewModel.RefreshSettingsAsync();
        SettingsViewModel viewModel = fixture.ViewModel;
        SettingsViewModel.ConfigOption selected = scope == "--global" ? viewModel.SelectedGlobalFileMode : viewModel.SelectedRepositoryFileMode;
        Assert.AreEqual("false", selected.Value);
        await viewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.IsEmpty(fixture.Runner.FileModeWrites);

        if (scope == "--global") { viewModel.SelectedGlobalFileMode = viewModel.FileModeOptions[1]; }
        else { viewModel.SelectedRepositoryFileMode = viewModel.FileModeOptions[1]; }
        await viewModel.RefreshSettingsAsync();
        selected = scope == "--global" ? viewModel.SelectedGlobalFileMode : viewModel.SelectedRepositoryFileMode;
        Assert.AreEqual("true", selected.Value);
        await viewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        await viewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { $"config {scope} --replace-all core.filemode true" }, fixture.Runner.FileModeWrites);

        if (scope == "--global") { viewModel.SelectedGlobalFileMode = viewModel.FileModeOptions[0]; }
        else { viewModel.SelectedRepositoryFileMode = viewModel.FileModeOptions[0]; }
        await viewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.AreEqual($"config {scope} --unset-all core.filemode", fixture.Runner.FileModeWrites[^1]);
        fixture.Runner.SetValue(scope, "core.filemode", "false");
        await viewModel.RefreshSettingsAsync();
        selected = scope == "--global" ? viewModel.SelectedGlobalFileMode : viewModel.SelectedRepositoryFileMode;
        Assert.AreEqual("false", selected.Value);
    }

    [TestMethod]
    public async Task FileMode_FailedReadDisablesSavingAndRecoversOnRefresh()
    {
        Fixture fixture = new();
        fixture.OpenRepository();
        await fixture.ViewModel.RefreshSettingsAsync();
        fixture.Runner.FailReadScope = "--local";
        await fixture.ViewModel.RefreshSettingsAsync();
        Assert.IsFalse(fixture.ViewModel.IsGlobalFileModeLoaded);
        Assert.IsFalse(fixture.ViewModel.IsRepositoryFileModeLoaded);
        fixture.ViewModel.SelectedRepositoryFileMode = fixture.ViewModel.FileModeOptions[1];
        await fixture.ViewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.IsEmpty(fixture.Runner.FileModeWrites);
        fixture.Runner.FailReadScope = null;
        fixture.Runner.SetValue("--local", "core.filemode", "false");
        await fixture.ViewModel.RefreshSettingsAsync();
        Assert.IsTrue(fixture.ViewModel.IsRepositoryFileModeLoaded);
        Assert.AreEqual("false", fixture.ViewModel.SelectedRepositoryFileMode.Value);
    }

    [TestMethod]
    public async Task FileMode_RepositorySwitchDiscardsEditsAndClosingDisablesLocalSetting()
    {
        Fixture fixture = new();
        fixture.OpenRepository();
        await fixture.ViewModel.RefreshSettingsAsync();
        fixture.ViewModel.SelectedRepositoryFileMode = fixture.ViewModel.FileModeOptions[1];
        fixture.MainWindow.SetCurrentRepository(new RepositoryInfo(Environment.CurrentDirectory, "other", "main"), []);
        await fixture.ViewModel.RefreshSettingsAsync();
        Assert.IsNull(fixture.ViewModel.SelectedRepositoryFileMode.Value);
        fixture.MainWindow.CloseCurrentRepository();
        await fixture.ViewModel.RefreshSettingsAsync();
        Assert.IsFalse(fixture.ViewModel.IsRepositoryFileModeLoaded);
        Assert.IsTrue(fixture.ViewModel.IsGlobalFileModeLoaded);
        await fixture.ViewModel.SaveRepositorySettingsCommand.ExecuteAsync(null);
        Assert.IsEmpty(fixture.Runner.FileModeWrites);
    }

    private sealed class Fixture
    {
        public ConfigRunner Runner { get; } = new();
        public MainWindowViewModel MainWindow { get; }
        public SettingsViewModel ViewModel { get; }
        public IReadOnlyList<GitRemote> Remotes { get; set; } = [];

        public Fixture(ISettingsService? settingsService = null, IMessenger? messenger = null)
        {
            ILocalizationService localization = new TestLocalization();
            GitConfigService configuration = new(Runner);
            IGitService git = ServiceStub.Create<IGitService>((method, _) => method switch
            {
                "get_Configuration" => configuration,
                "GetRemotesAsync" => Task.FromResult(Remotes),
                _ => throw new NotSupportedException(method)
            });
            settingsService ??= ServiceStub.Create<ISettingsService>((method, _) => method == "get_Current"
                ? new AppSettings() : throw new NotSupportedException(method));
            messenger ??= new StrongReferenceMessenger();
            MainWindow = new MainWindowViewModel(
                ServiceStub.Create<IRecentRepositoriesService>((method, _) => method == "Load"
                    ? Array.Empty<RepositoryInfo>() : throw new NotSupportedException(method)),
                localization,
                git,
                ServiceStub.Create<IClipboardService>(),
                new TestProductInfoService(),
                messenger,
                settingsService);
            ViewModel = new SettingsViewModel(
                MainWindow,
                ServiceStub.Create<IThemeService>((method, _) => method == "get_CurrentTheme"
                    ? AppThemeMode.System : throw new NotSupportedException(method)),
                localization,
                settingsService,
                git,
                ServiceStub.Create<IDialogService>(),
                new TestExecutionContextService(new InMemoryRepositoryFileSystem()),
                messenger,
                ServiceStub.Create<IAsyncCommandExecutor>((method, arguments) => method == "ExecuteAsync"
                    ? ((Func<Task>)arguments![0]!)() : throw new NotSupportedException(method)),
                ServiceStub.Create<IOpenSshService>((method, _) => method == "GetIdentitiesAsync"
                    ? Task.FromResult<IReadOnlyList<SshIdentity>>([])
                    : throw new NotSupportedException(method)),
                ServiceStub.Create<IClipboardService>(),
                ServiceStub.Create<ICredentialManagerLauncher>());
        }

        public void OpenRepository() => MainWindow.SetCurrentRepository(
            new RepositoryInfo(Environment.CurrentDirectory, "test", "main"), []);
    }

    // Strict interface stubs keep unrelated application services out of these ViewModel tests.
    public class ServiceStub : DispatchProxy
    {
        private Func<string, object?[]?, object?> _invoke = (method, _) => throw new NotSupportedException(method);

        public static T Create<T>(Func<string, object?[]?, object?>? invoke = null) where T : class
        {
            T instance = Create<T, ServiceStub>();
            if (invoke is not null)
            {
                ((ServiceStub)(object)instance)._invoke = invoke;
            }

            return instance;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => _invoke(targetMethod!.Name, args);
    }

    private sealed class ConfigRunner : IGitCommandRunner
    {
        private readonly Dictionary<(string Scope, string Key), string> _values = [];
        public List<string> PullWrites { get; } = [];
        public List<string> FileModeWrites { get; } = [];
        public string? FailReadScope { get; set; }
        public string? FailWriteKey { get; set; }

        public void SetValues(string scope, string? rebase, string? fastForward)
        {
            SetValue(scope, "pull.rebase", rebase);
            SetValue(scope, "pull.ff", fastForward);
        }

        public void SetValue(string scope, string key, string? value)
        {
            if (value is null)
                _values.Remove((scope, key));
            else
                _values[(scope, key)] = value;
        }

        public Task<GitCommandResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments,
            GitCommandOptions? options = null, CancellationToken cancellationToken = default)
        {
            string? key = arguments.FirstOrDefault(argument => argument is "pull.rebase" or "pull.ff" or "core.filemode");
            if (key is null)
                return Task.FromResult(new GitCommandResult(0, "", ""));

            string scope = arguments[1];
            if (arguments.Contains("--get"))
            {
                if (scope == FailReadScope)
                    return Task.FromResult(new GitCommandResult(128, "", "read failed"));
                return Task.FromResult(_values.TryGetValue((scope, key), out string? value)
                    ? new GitCommandResult(0, value + '\0', "")
                    : new GitCommandResult(1, "", ""));
            }

            (key == "core.filemode" ? FileModeWrites : PullWrites).Add(string.Join(' ', arguments));
            if (key == FailWriteKey)
                return Task.FromResult(new GitCommandResult(4, "", "write failed"));
            SetValue(scope, key, arguments.Contains("--unset-all") ? null : arguments[^1]);
            return Task.FromResult(new GitCommandResult(0, "", ""));
        }
    }

    private sealed class TestLocalization : ILocalizationService
    {
        public AppLanguage CurrentLanguage => AppLanguage.English;
        public void ApplyLanguage() { }
        public void SetLanguage(AppLanguage language) { }
        public string GetString(string resourceKey) => resourceKey == "RepositorySettingsTitleFormat"
            ? "Repository: {0}"
            : resourceKey;
    }
}
