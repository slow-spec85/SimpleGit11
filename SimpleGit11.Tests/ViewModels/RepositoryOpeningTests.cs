using CommunityToolkit.Mvvm.Messaging;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Execution;
using SimpleGit11.Services.Git;
using SimpleGit11.Tests.TestInfrastructure;
using SimpleGit11.ViewModels;
using Stub = SimpleGit11.Tests.ViewModels.SettingsPullSettingsTests.ServiceStub;

namespace SimpleGit11.Tests.ViewModels;

[TestClass]
public sealed class RepositoryOpeningTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CreateBranchAndTagCommands_AreAvailableFromEitherReferenceList(bool showTags)
    {
        StrongReferenceMessenger messenger = new();
        MainWindowViewModel window = CreateWindow(new AppSettings(), messenger);
        RepositoryInfo repository = new("C:/repo", "repo", "main");
        GitCommit commit = new("hash", "hash", "author", "", null, "title", "");
        List<string> openedDialogs = [];
        IGitService git = Stub.Create<IGitService>((method, args) => method switch
        {
            "ExecuteAsync" => ((Func<Task>)args![0]!)(),
            "GetHistoryAsync" => Task.FromResult<IReadOnlyList<GitCommit>>([commit]),
            _ => throw new NotSupportedException(method)
        });
        IDialogService dialogs = Stub.Create<IDialogService>((method, args) =>
        {
            openedDialogs.Add(method);
            if (method == "ShowCreateBranchDialogAsync")
            {
                Assert.AreSame(repository, args![0]);
                return Task.FromResult<BranchCreationRequest?>(null);
            }

            Assert.AreSame(commit, ((IReadOnlyList<GitCommit>)args![0]!).Single());
            return Task.FromResult<TagCreationRequest?>(null);
        });
        BranchesViewModel branches = new(window, null!, git,
            Stub.Create<ILocalizationService>((_, args) => args![0]),
            Stub.Create<IClipboardService>(), dialogs, messenger,
            Stub.Create<IAsyncCommandExecutor>((_, args) => ((Func<Task>)args![0]!)()),
            Stub.Create<IExecutionContextService>());
        window.NavigationRequested += (_, _) => Assert.Fail("Creation must stay on the current page.");

        Assert.IsFalse(branches.CreateBranchCommand.CanExecute(null));
        Assert.IsFalse(branches.CreateTagCommand.CanExecute(null));
        window.SetCurrentRepository(repository, []);
        ReferenceListKind kind = showTags ? ReferenceListKind.Tags : ReferenceListKind.Branches;
        branches.ReferenceKind = kind;

        Assert.IsTrue(branches.CreateBranchCommand.CanExecute(null));
        Assert.IsTrue(branches.CreateTagCommand.CanExecute(null));
        await branches.CreateBranchCommand.ExecuteAsync(null);
        await branches.CreateTagCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "ShowCreateBranchDialogAsync", "ShowCreateTagDialogAsync" }, openedDialogs);
        Assert.AreEqual(kind, branches.ReferenceKind);
    }

    [TestMethod]
    public async Task RemoteSelection_UsesPreferenceAndPreservesExplicitSelectionUntilReopening()
    {
        RepositoryInfo repository = new("C:/repo", "repo", "main");
        RepositoryInfo second = new("C:/second", "second", "main");
        MainWindowViewModel window = CreateWindow(new AppSettings(),
            getDefaultRemote: item => item.Path == repository.Path ? "upstream" : "origin");
        window.SetCurrentRepository(repository, []);
        await window.RefreshRemotesAsync();
        Assert.AreEqual("upstream", window.SelectedRemoteName);

        window.SelectRemote("origin");
        await window.RefreshRemotesAsync();
        Assert.AreEqual("origin", window.SelectedRemoteName);

        window.SetCurrentRepository(second, []);
        await window.RefreshRemotesAsync();
        Assert.AreEqual("origin", window.SelectedRemoteName);

        window.SetCurrentRepository(repository, []);
        await window.RefreshRemotesAsync();
        Assert.AreEqual("upstream", window.SelectedRemoteName);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("missing")]
    public void RemoteSelection_MissingPreferenceFallsBackToOriginThenFirstThenNone(string? preference)
    {
        MainWindowViewModel window = CreateWindow(new AppSettings(), getDefaultRemote: _ => preference);
        window.SetCurrentRepository(new RepositoryInfo("C:/repo", "repo", "main"), []);
        GitRemote backup = new("backup", ".", ".");
        GitRemote origin = new("origin", ".", ".");
        Assert.AreSame(origin, window.ResolveSelectedRemote([backup, origin], null));
        Assert.AreSame(backup, window.ResolveSelectedRemote([backup], null));
        Assert.IsNull(window.ResolveSelectedRemote([], null));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Opening_RequestsBackgroundSynchronizationWithoutNavigatingWhenEnabled(bool enabled, bool pull)
    {
        MainWindowViewModel window = CreateWindow(new AppSettings
        {
            FetchOnRepositoryOpen = enabled,
            PullOnRepositoryOpen = pull
        });
        RepositoryInfo repository = new("C:/repo", "repo", "main");
        int requests = 0;
        window.NavigationRequested += (_, _) => Assert.Fail("Opening must not request navigation.");
        window.OpeningSynchronizationRequested += (_, args) =>
        {
            Assert.AreSame(repository, args.Repository);
            Assert.AreEqual(pull, args.Pull);
            requests++;
        };
        window.SetCurrentRepository(repository, []);
        Assert.AreEqual(0, requests);
        window.CompleteRepositoryOpen(repository);
        Assert.AreEqual(enabled ? 1 : 0, requests);
    }

    [TestMethod]
    public void Opening_ChangingOrClosingRepositoryIgnoresStaleCompletion()
    {
        MainWindowViewModel window = CreateWindow(new AppSettings { FetchOnRepositoryOpen = true });
        RepositoryInfo first = new("C:/first", "first", "main");
        RepositoryInfo second = new("C:/second", "second", "main");
        window.OpeningSynchronizationRequested += (_, _) => Assert.Fail("The request is stale.");
        window.SetCurrentRepository(first, []);
        window.SetCurrentRepository(second, []);
        window.CompleteRepositoryOpen(first);
        window.CloseCurrentRepository();
        window.CompleteRepositoryOpen(second);
    }

    [TestMethod]
    public void OpeningAnotherRepository_ClearsCachedBranchViewModelState()
    {
        StrongReferenceMessenger messenger = new();
        MainWindowViewModel window = CreateWindow(new AppSettings(), messenger);
        BranchesViewModel branches = new(
            window,
            null!,
            Stub.Create<IGitService>(),
            Stub.Create<ILocalizationService>((_, args) => args![0]),
            Stub.Create<IClipboardService>(),
            Stub.Create<IDialogService>(),
            messenger,
            Stub.Create<IAsyncCommandExecutor>(),
            Stub.Create<IExecutionContextService>());
        window.SetCurrentRepository(new RepositoryInfo("C:/first", "first", "main"), []);
        branches.Branches.Add(new GitBranch("first-branch", true, false, "", "", null));
        branches.RemoteBranches.Add(new GitBranch("origin/first-branch", false, true, "", "", null));

        window.SetCurrentRepository(new RepositoryInfo("C:/second", "second", "main"), []);

        Assert.IsEmpty(branches.Branches);
        Assert.IsEmpty(branches.RemoteBranches);
        Assert.IsEmpty(branches.FilteredBranches);
        Assert.IsNull(branches.SelectedBranch);
    }

    [TestMethod]
    public async Task OpeningAnotherRepository_IgnoresLateBranchRefreshFromPreviousRepository()
    {
        TaskCompletionSource<IReadOnlyList<GitBranch>> previousRepositoryBranches = new();
        StrongReferenceMessenger messenger = new();
        MainWindowViewModel window = CreateWindow(new AppSettings(), messenger);
        IGitConfigService configuration = Stub.Create<IGitConfigService>((method, _) =>
            method == "GetBranchDescriptionsAsync"
                ? Task.FromResult<IReadOnlyDictionary<string, string>>(
                    new Dictionary<string, string>())
                : throw new NotSupportedException(method));
        IGitService gitService = Stub.Create<IGitService>((method, args) => method switch
        {
            "ExecuteAsync" => ((Func<Task>)args![0]!)(),
            "GetRemotesAsync" => Task.FromResult<IReadOnlyList<GitRemote>>([]),
            "GetOperationStateAsync" => Task.FromResult(GitOperationState.None),
            "GetLocalBranchesAsync" => previousRepositoryBranches.Task,
            "GetRemoteBranchesAsync" => Task.FromResult<IReadOnlyList<GitBranch>>([]),
            "get_Configuration" => configuration,
            _ => throw new NotSupportedException(method)
        });
        BranchesViewModel branches = new(
            window,
            null!,
            gitService,
            Stub.Create<ILocalizationService>((_, args) => args![0]),
            Stub.Create<IClipboardService>(),
            Stub.Create<IDialogService>(),
            messenger,
            Stub.Create<IAsyncCommandExecutor>(),
            Stub.Create<IExecutionContextService>());
        window.SetCurrentRepository(new RepositoryInfo("C:/first", "first", "main"), []);

        Task staleRefresh = branches.RefreshBranchesLocalAsync();
        window.SetCurrentRepository(new RepositoryInfo("C:/second", "second", "main"), []);
        previousRepositoryBranches.SetResult(
            [new GitBranch("first-branch", true, false, "", "", null)]);
        await staleRefresh;

        Assert.IsEmpty(branches.Branches);
        Assert.IsEmpty(branches.FilteredBranches);
    }

    private static MainWindowViewModel CreateWindow(
        AppSettings settings,
        IMessenger? messenger = null,
        Func<RepositoryInfo, string?>? getDefaultRemote = null)
    {
        messenger ??= new StrongReferenceMessenger();
        return new MainWindowViewModel(
            Stub.Create<IRecentRepositoriesService>((_, _) => Array.Empty<RepositoryInfo>()),
            Stub.Create<ILocalizationService>((_, args) => args![0]),
            Stub.Create<IGitService>((method, _) => method == "GetRemotesAsync"
                ? Task.FromResult<IReadOnlyList<GitRemote>>([new("origin", ".", "."), new("upstream", ".", ".")])
                : throw new NotSupportedException(method)),
            Stub.Create<IClipboardService>(),
            new TestProductInfoService(),
            messenger,
            Stub.Create<ISettingsService>((method, args) => method == "GetDefaultRemoteName"
                ? getDefaultRemote?.Invoke((RepositoryInfo)args![0]!) : settings));
    }
}
