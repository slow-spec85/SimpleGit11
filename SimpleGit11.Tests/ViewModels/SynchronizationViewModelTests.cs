using CommunityToolkit.Mvvm.Messaging;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;
using SimpleGit11.Tests.TestInfrastructure;
using SimpleGit11.ViewModels;
using Stub = SimpleGit11.Tests.ViewModels.SettingsPullSettingsTests.ServiceStub;

namespace SimpleGit11.Tests.ViewModels;

[TestClass]
public sealed class SynchronizationViewModelTests
{
    private static Func<string, Guid, IntPtr>? _previousActivationHandler;

    [DllImport("CoreMessagingXP.dll", ExactSpelling = true)]
    private static extern int DllGetActivationFactory(IntPtr className, out IntPtr factory);

    [ClassInitialize]
    public static void InitializeRuntime(TestContext context)
    {
        // Activate the self-contained dispatcher without the app executable's manifest.
        _previousActivationHandler = WinRT.ActivationFactory.ActivationHandler;
        WinRT.ActivationFactory.ActivationHandler = (className, interfaceId) =>
        {
            if (!className.StartsWith("Microsoft.UI.Dispatching.", StringComparison.Ordinal))
            {
                return _previousActivationHandler?.Invoke(className, interfaceId) ?? IntPtr.Zero;
            }

            WinRT.MarshalString name = WinRT.MarshalString.CreateMarshaler(className);
            IntPtr factory = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(DllGetActivationFactory(name.GetAbi(), out factory));
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory, ref interfaceId, out IntPtr result));
                return result;
            }
            finally
            {
                if (factory != IntPtr.Zero)
                {
                    Marshal.Release(factory);
                }
                name.Dispose();
            }
        };
    }

    [ClassCleanup]
    public static void CleanupRuntime() => WinRT.ActivationFactory.ActivationHandler = _previousActivationHandler;

    [TestMethod]
    public async Task QuickSynchronizationCounts_SumCurrentBranchCommitsAndTagsByDirection()
    {
        await using Fixture fixture = new()
        {
            HasOutgoingBeforePull = true,
            HasIncomingOnCurrentBranch = true,
            HasOutgoingOnOtherBranch = true,
            HasIncomingOnOtherBranch = true,
            HasIncomingTags = true
        };
        await fixture.InitializeAsync();
        Assert.AreEqual(Visibility.Visible, fixture.ViewModel.QuickSynchronizationIncomingVisibility);
        Assert.AreEqual(Visibility.Visible, fixture.ViewModel.QuickSynchronizationOutgoingVisibility);
        Assert.AreEqual(3, fixture.ViewModel.QuickSynchronizationIncomingCount);
        Assert.AreEqual(2, fixture.ViewModel.QuickSynchronizationOutgoingCount);

        fixture.Window.CloseCurrentRepository();
        Assert.AreEqual(Visibility.Collapsed, fixture.ViewModel.QuickSynchronizationIncomingVisibility);
        Assert.AreEqual(Visibility.Collapsed, fixture.ViewModel.QuickSynchronizationOutgoingVisibility);
        Assert.AreEqual("", fixture.ViewModel.QuickSynchronizationDescription);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task QuickSynchronizationCounts_HideZeroValuesIndependently(bool hasIncoming, bool hasOutgoing)
    {
        await using Fixture fixture = new()
        {
            HasIncomingOnCurrentBranch = hasIncoming,
            HasUnpublishedTag = hasOutgoing
        };
        await fixture.InitializeAsync();

        Assert.AreEqual(hasIncoming ? Visibility.Visible : Visibility.Collapsed,
            fixture.ViewModel.QuickSynchronizationIncomingVisibility);
        Assert.AreEqual(hasOutgoing ? Visibility.Visible : Visibility.Collapsed,
            fixture.ViewModel.QuickSynchronizationOutgoingVisibility);
    }

    [TestMethod]
    public async Task UnchangedSnapshotPreservesListsAndCards()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        IReadOnlyList<BranchSynchronizationViewItem> branches = fixture.ViewModel.LocalBranches;
        IReadOnlyList<TagSynchronizationViewItem> tags = fixture.ViewModel.Tags;
        IReadOnlyList<GitRemote> remotes = fixture.ViewModel.Remotes;

        await fixture.ViewModel.RefreshSynchronizationLocalAsync();

        Assert.AreSame(branches, fixture.ViewModel.LocalBranches);
        Assert.AreSame(branches[0], fixture.ViewModel.LocalBranches[0]);
        Assert.AreSame(tags, fixture.ViewModel.Tags);
        Assert.AreSame(remotes, fixture.ViewModel.Remotes);
    }

    [TestMethod]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    [DataRow(true, true, false)]
    public async Task OpeningRepository_FetchesBeforeOptionalPull(bool enabled, bool pull, bool hasUpstream)
    {
        await using Fixture fixture = new() { HasUpstream = hasUpstream, HasIncomingOnCurrentBranch = enabled && pull };
        fixture.Settings.FetchOnRepositoryOpen = enabled;
        fixture.Settings.PullOnRepositoryOpen = pull;

        await fixture.OpenAsync();

        string[] expected = (enabled, pull) switch
        {
            (true, true) => ["fetch", "pull", "snapshot"],
            (true, false) => ["fetch", "snapshot"],
            _ => []
        };
        CollectionAssert.AreEqual(expected, fixture.Operations);
        Assert.AreEqual(enabled && pull ? (hasUpstream ? 2 : 4) : 0, fixture.PullArgumentCount);
        Assert.AreEqual(enabled, fixture.CapturedTagReferences);
        Assert.AreSame(enabled ? fixture.FetchedTagReferences : null, fixture.SnapshotTagReferences);

        fixture.Operations.Clear();
        await fixture.ViewModel.RefreshSynchronizationLocalAsync();
        CollectionAssert.AreEqual(new[] { "snapshot" }, fixture.Operations);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OpeningRepository_DoesNotPullWithoutRemoteOrCurrentBranch(bool hasRemotes)
    {
        await using Fixture fixture = new()
        {
            HasRemotes = hasRemotes,
            HasCurrentBranch = !hasRemotes
        };
        fixture.Settings.FetchOnRepositoryOpen = true;
        fixture.Settings.PullOnRepositoryOpen = true;

        await fixture.OpenAsync();

        CollectionAssert.AreEqual(hasRemotes ? new[] { "fetch", "snapshot" } : Array.Empty<string>(), fixture.Operations);
        Assert.IsFalse(fixture.ViewModel.IsGitOperationRunning);
    }

    [TestMethod]
    [DataRow(false, true, false, false, true)]
    [DataRow(true, true, false, false, false)]
    [DataRow(true, true, true, false, true)]
    [DataRow(true, false, true, false, true)]
    [DataRow(false, false, false, true, true)]
    public async Task OpeningRepository_NavigatesOnlyForRemainingIncomingChanges(
        bool pull, bool currentBranchIncoming, bool otherBranchIncoming, bool tagConflict, bool navigates)
    {
        await using Fixture fixture = new()
        {
            HasIncomingOnCurrentBranch = currentBranchIncoming,
            HasIncomingOnOtherBranch = otherBranchIncoming,
            HasConflictingTag = tagConflict
        };
        fixture.Settings.FetchOnRepositoryOpen = true;
        fixture.Settings.PullOnRepositoryOpen = pull;

        await fixture.OpenAsync();

        Assert.HasCount(navigates ? 1 : 0, fixture.Navigations);
        if (navigates)
        {
            NavigationRequestedEventArgs navigation = fixture.Navigations.Single();
            Assert.AreEqual(AppNavigationTarget.Synchronization, navigation.Target);
            Assert.AreSame(fixture.Window.CurrentRepository, navigation.Parameter);
            Assert.AreEqual("snapshot", fixture.Operations[^2]);
            Assert.AreEqual("navigate", fixture.Operations[^1]);
        }
        Assert.AreEqual(pull && currentBranchIncoming, fixture.Operations.Contains("pull"));
        if (pull && currentBranchIncoming)
        {
            Assert.AreEqual("pulled", fixture.Window.NotificationDetails);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OpeningRepository_ReportsReceivedTagsWithoutNavigating(bool pull)
    {
        await using Fixture fixture = new() { HasNewTag = true };
        fixture.Settings.FetchOnRepositoryOpen = true;
        fixture.Settings.PullOnRepositoryOpen = pull;

        await fixture.OpenAsync();

        Assert.IsEmpty(fixture.Navigations);
        Assert.IsTrue(fixture.Window.IsNotificationOpen);
        StringAssert.Contains(fixture.Window.NotificationDetails, "SynchronizationReceivedTagsDetails");
        StringAssert.Contains(fixture.Window.NotificationDetails, "v2");
        Assert.IsFalse(fixture.Window.NotificationDetails.Contains("v1", StringComparison.Ordinal));
        Assert.IsFalse(fixture.Operations.Contains("pull"));
        Assert.IsFalse(fixture.Window.NotificationDetails.Contains("pulled", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OpeningRepository_SkipsPullWhenTrackingTargetHasNoIncomingCommits(bool hasTrackingTarget)
    {
        await using Fixture fixture = new()
        {
            HasTrackingTarget = hasTrackingTarget,
            HasOutgoingBeforePull = true,
            CurrentBranchPushBehind = 1
        };
        fixture.Settings.FetchOnRepositoryOpen = true;
        fixture.Settings.PullOnRepositoryOpen = true;

        await fixture.OpenAsync();

        CollectionAssert.AreEqual(new[] { "fetch", "snapshot" }, fixture.Operations);
        Assert.IsFalse(fixture.Window.IsNotificationOpen);
    }

    [TestMethod]
    public async Task OpeningRepository_SuppressesNavigationWhenRepositoryChangesDuringFetch()
    {
        TaskCompletionSource resumeFetch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using Fixture fixture = new() { ResumeFetch = resumeFetch.Task, HasIncomingOnCurrentBranch = true };
        fixture.Settings.FetchOnRepositoryOpen = true;
        Task opening = fixture.OpenAsync();
        try
        {
            await fixture.FetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsEmpty(fixture.Navigations);
            string path = fixture.Window.CurrentRepository!.Path;
            fixture.Window.SetCurrentRepository(new RepositoryInfo(path, "reopened", "main"), []);
        }
        finally
        {
            resumeFetch.SetResult();
        }

        await opening;
        CollectionAssert.AreEqual(new[] { "fetch" }, fixture.Operations);
        Assert.IsEmpty(fixture.Navigations);
        Assert.IsFalse(fixture.Window.IsNotificationOpen);
    }

    [TestMethod]
    public async Task OpeningRepository_FailedFetchSkipsPull()
    {
        await using Fixture fixture = new() { Failure = "fetch" };
        fixture.Settings.FetchOnRepositoryOpen = true;
        fixture.Settings.PullOnRepositoryOpen = true;

        await fixture.OpenAsync();

        CollectionAssert.AreEqual(new[] { "fetch" }, fixture.Operations);
    }

    [TestMethod]
    [DataRow("pull", false)]
    [DataRow("rejected fetch", true)]
    public async Task OpeningRepository_CanShowRemainingChangesAfterGitRejectsUpdates(string failure, bool tagConflict)
    {
        await using Fixture fixture = new()
        {
            Failure = failure,
            HasIncomingOnCurrentBranch = !tagConflict,
            HasConflictingTag = tagConflict
        };
        fixture.Settings.FetchOnRepositoryOpen = true;
        fixture.Settings.PullOnRepositoryOpen = true;

        await fixture.OpenAsync();

        Assert.HasCount(1, fixture.Navigations);
        Assert.AreEqual(AppNavigationTarget.Synchronization, fixture.Navigations[0].Target);
        Assert.AreEqual(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, fixture.Window.NotificationSeverity);
        Assert.AreEqual(!tagConflict, fixture.Operations.Contains("pull"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PullIsAvailableWithoutFetchOrKnownIncomingCommits(bool hasUpstream)
    {
        await using Fixture fixture = new() { HasUpstream = hasUpstream };
        await fixture.InitializeAsync();

        Assert.AreEqual(0, fixture.ViewModel.Snapshot!.CurrentBranch!.BehindCount);
        Assert.IsTrue(fixture.ViewModel.CanPull);
        Assert.IsTrue(fixture.ViewModel.PullCommand.CanExecute(null));

        await fixture.ViewModel.PullCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { "pull", "snapshot" }, fixture.Operations);
        Assert.AreEqual(hasUpstream ? 2 : 4, fixture.PullArgumentCount);
        Assert.IsTrue(fixture.ViewModel.PullCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task PullIsDisabledWithoutCurrentBranchOrRemote()
    {
        await using Fixture fixture = new();
        Assert.IsFalse(fixture.ViewModel.PullCommand.CanExecute(null));
        fixture.HasCurrentBranch = false;
        await fixture.InitializeAsync();
        Assert.IsFalse(fixture.ViewModel.PullCommand.CanExecute(null));
        fixture.ViewModel.SelectedRemote = null;
        Assert.IsFalse(fixture.ViewModel.PullCommand.CanExecute(null));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SynchronizePullsBeforePushingUsingRefreshedSnapshot(bool hasUpstream)
    {
        await using Fixture fixture = new() { HasUpstream = hasUpstream };
        await fixture.InitializeAsync();

        await fixture.ViewModel.SynchronizeCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { "pull", "snapshot", "push", "snapshot" }, fixture.Operations);
        GitPushRequest request = fixture.PushRequests.Single();
        GitPushReferenceUpdate reference = request.References.Single();
        Assert.AreEqual(GitPushReferenceKind.Branch, reference.Kind);
        Assert.AreEqual("main", reference.Name);
        Assert.AreEqual(hasUpstream ? 2 : 4, fixture.PullArgumentCount);
        Assert.IsTrue(fixture.ViewModel.SynchronizeCommand.CanExecute(null));
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task QuickSynchronize_LoadsSnapshotWithoutVisitingPage(bool hasRemotes, bool hasCurrentBranch)
    {
        await using Fixture fixture = new() { HasRemotes = hasRemotes, HasCurrentBranch = hasCurrentBranch };
        fixture.AttachDispatcher();
        Assert.IsNull(fixture.ViewModel.Snapshot);
        Assert.IsTrue(fixture.ViewModel.QuickSynchronizeCommand.CanExecute(null));

        await fixture.ViewModel.QuickSynchronizeCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(
            hasRemotes && hasCurrentBranch
                ? new[] { "snapshot", "pull", "snapshot", "push", "snapshot" }
                : hasRemotes ? new[] { "snapshot" } : Array.Empty<string>(),
            fixture.Operations);
        Assert.IsEmpty(fixture.Navigations);
    }

    [TestMethod]
    public async Task PushBranchUsesConfiguredRemoteWithoutConfirmationWhenAnotherRemoteIsSelected()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        BranchSynchronizationViewItem branch = fixture.ViewModel.LocalBranches.Single(item => item.Name == "feature");
        Assert.AreEqual("origin", fixture.ViewModel.SelectedRemote?.Name);
        Assert.IsTrue(fixture.ViewModel.PushBranchCommand.CanExecute(branch));

        await fixture.ViewModel.PushBranchCommand.ExecuteAsync(branch);

        CollectionAssert.AreEqual(new[] { "push", "snapshot" }, fixture.Operations);
        GitPushRequest request = fixture.PushRequests.Single();
        Assert.AreEqual("fork", request.RemoteName);
        GitPushReferenceUpdate reference = request.References.Single();
        Assert.AreEqual(GitPushReferenceKind.Branch, reference.Kind);
        Assert.AreEqual("feature", reference.Name);
    }

    [TestMethod]
    [DataRow("pull")]
    [DataRow("cancel")]
    [DataRow("snapshot")]
    public async Task SynchronizeDoesNotPushAfterPullFailureCancellationOrRefreshFailure(string failure)
    {
        await using Fixture fixture = new() { Failure = failure };
        await fixture.InitializeAsync();

        await fixture.ViewModel.SynchronizeCommand.ExecuteAsync(null);

        Assert.IsFalse(fixture.Operations.Contains("push"));
        Assert.IsFalse(fixture.ViewModel.IsGitOperationRunning);
    }

    [TestMethod]
    public async Task SynchronizeSkipsPushWhenOnlyOtherBranchesAndTagsHaveOutgoingChanges()
    {
        await using Fixture fixture = new() { HasOutgoingAfterPull = false };
        await fixture.InitializeAsync();

        await fixture.ViewModel.SynchronizeCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { "pull", "snapshot" }, fixture.Operations);
    }

    [TestMethod]
    public async Task SynchronizeIsDisabledWithoutCurrentBranchOrRemote()
    {
        await using Fixture fixture = new();
        Assert.IsFalse(fixture.ViewModel.SynchronizeCommand.CanExecute(null));
        fixture.HasCurrentBranch = false;
        await fixture.InitializeAsync();
        Assert.IsFalse(fixture.ViewModel.SynchronizeCommand.CanExecute(null));
        fixture.ViewModel.SelectedRemote = null;
        Assert.IsFalse(fixture.ViewModel.SynchronizeCommand.CanExecute(null));
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(null, false)]
    public async Task ClosingPush_RequiresAffirmativeConfirmation(bool? choice, bool shouldClose)
    {
        await using Fixture fixture = new() { HasOutgoingBeforePull = true };
        bool result = await fixture.CloseWithPushAsync(pushAll: true, () => Task.FromResult(choice));

        Assert.AreEqual(shouldClose, result);
        CollectionAssert.AreEqual(new[] { "snapshot" }, fixture.Operations);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClosingPush_UsesSelectedScopeAndConfiguredDestinations(bool pushAll)
    {
        await using Fixture fixture = new() { HasOutgoingBeforePull = true };
        bool result = await fixture.CloseWithPushAsync(pushAll, () =>
        {
            CollectionAssert.AreEqual(new[] { "snapshot" }, fixture.Operations);
            return Task.FromResult<bool?>(true);
        });

        Assert.IsTrue(result);
        CollectionAssert.AreEqual(
            pushAll ? new[] { "snapshot", "push", "push" } : new[] { "snapshot", "push" },
            fixture.Operations);
        Assert.AreEqual(pushAll ? 1 : 0, fixture.FullSnapshotRequests);
        GitPushRequest origin = fixture.PushRequests.Single(request => request.RemoteName == "origin");
        Assert.IsTrue(origin.References.Any(reference => reference.Kind == GitPushReferenceKind.Branch
            && reference.Name == "main"));
        Assert.AreEqual(pushAll, origin.References.Any(reference => reference.Kind == GitPushReferenceKind.Tag
            && reference.Name == "v1"));
        Assert.AreEqual(pushAll, fixture.PushRequests.Any(request => request.RemoteName == "fork"
            && request.References.Single().Name == "feature"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClosingPush_ConfirmsForceWithLeaseSeparately(bool approveForce)
    {
        await using Fixture fixture = new()
        {
            HasOutgoingBeforePull = true,
            CurrentBranchPushBehind = 1,
            ForcePushConfirmation = approveForce
        };
        bool result = await fixture.CloseWithPushAsync(pushAll: false, () => Task.FromResult<bool?>(true));

        Assert.AreEqual(approveForce, result);
        Assert.AreEqual(1, fixture.ForceConfirmations);
        if (approveForce)
        {
            Assert.IsTrue(fixture.PushRequests.Single().References.Single().ForceWithLease);
        }
        else
        {
            Assert.IsEmpty(fixture.PushRequests);
        }
    }

    [TestMethod]
    public async Task ClosingPush_FailureKeepsWindowOpenAndShowsError()
    {
        await using Fixture fixture = new() { HasOutgoingBeforePull = true, Failure = "push" };
        bool result = await fixture.CloseWithPushAsync(pushAll: false, () => Task.FromResult<bool?>(true));

        Assert.IsFalse(result);
        Assert.AreEqual(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, fixture.Window.NotificationSeverity);
        CollectionAssert.AreEqual(new[] { "snapshot", "push" }, fixture.Operations);
    }

    [TestMethod]
    public async Task ClosingPush_RepositoryChangedDuringConfirmationDoesNotPush()
    {
        await using Fixture fixture = new() { HasOutgoingBeforePull = true };
        bool result = await fixture.CloseWithPushAsync(pushAll: true, () =>
        {
            fixture.Window.SetCurrentRepository(new RepositoryInfo(Environment.CurrentDirectory, "another", "main"), []);
            return Task.FromResult<bool?>(true);
        });

        Assert.IsFalse(result);
        CollectionAssert.AreEqual(new[] { "snapshot" }, fixture.Operations);
    }

    [TestMethod]
    [DataRow(false, true, true)]
    [DataRow(true, false, false)]
    public async Task ClosingPush_SkipsPromptWhenSelectedScopeHasNoOutgoingChanges(
        bool pushAll, bool otherBranchOutgoing, bool unpublishedTag)
    {
        await using Fixture fixture = new() { HasOutgoingOnOtherBranch = otherBranchOutgoing, HasUnpublishedTag = unpublishedTag };
        bool result = await fixture.CloseWithPushAsync(pushAll,
            () => throw new AssertFailedException("No changes in the selected scope."));

        Assert.IsTrue(result);
        CollectionAssert.AreEqual(new[] { "snapshot" }, fixture.Operations);
    }

    [TestMethod]
    public async Task ClosingPush_OffersConfirmationForAnUnpublishedTagAlone()
    {
        await using Fixture fixture = new() { HasOutgoingOnOtherBranch = false };
        bool result = await fixture.CloseWithPushAsync(pushAll: true, () => Task.FromResult<bool?>(true));

        Assert.IsTrue(result);
        GitPushReferenceUpdate update = fixture.PushRequests.Single().References.Single();
        Assert.AreEqual(GitPushReferenceKind.Tag, update.Kind);
        Assert.AreEqual("v1", update.Name);
    }

    [TestMethod]
    [DataRow(false, false, false, true, false)]
    [DataRow(false, true, false, false, true)]
    [DataRow(true, false, false, false, false)]
    [DataRow(true, false, true, false, true)]
    [DataRow(true, false, false, true, true)]
    public async Task ClosingPush_ReusesIndicatorSnapshotForSelectedScope(
        bool pushAll, bool currentBranchOutgoing, bool otherBranchOutgoing, bool unpublishedTag, bool expectPrompt)
    {
        await using Fixture fixture = new()
        {
            HasOutgoingBeforePull = currentBranchOutgoing,
            HasOutgoingOnOtherBranch = otherBranchOutgoing,
            HasUnpublishedTag = unpublishedTag
        };
        await fixture.InitializeAsync();
        int remoteReads = fixture.RemoteReads;
        int prompts = 0;

        bool result = await fixture.CloseWithPushAsync(pushAll, () =>
        {
            prompts++;
            return Task.FromResult<bool?>(true);
        });

        Assert.IsTrue(result);
        Assert.AreEqual(expectPrompt ? 1 : 0, prompts);
        Assert.AreEqual(remoteReads, fixture.RemoteReads);
        CollectionAssert.AreEqual(expectPrompt ? new[] { "push" } : Array.Empty<string>(), fixture.Operations);
    }

    [TestMethod]
    public async Task ClosingPush_NoRemoteUsesExistingCloseConfirmation()
    {
        await using Fixture fixture = new() { HasRemotes = false };
        bool result = await fixture.CloseWithPushAsync(pushAll: true,
            () => throw new AssertFailedException("No remote to push to."),
            () => Task.FromResult(false));

        Assert.IsFalse(result);
        Assert.IsEmpty(fixture.Operations);
        Assert.IsFalse(fixture.Window.IsNotificationOpen);
    }

    [TestMethod]
    public async Task ClosingPush_FailedCheckKeepsWindowOpenWithoutOfferingPush()
    {
        await using Fixture fixture = new() { Failure = "preflight" };
        bool result = await fixture.CloseWithPushAsync(pushAll: true,
            () => throw new AssertFailedException("Checking for outgoing changes failed."));

        Assert.IsFalse(result);
        Assert.IsEmpty(fixture.PushRequests);
        Assert.AreEqual(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, fixture.Window.NotificationSeverity);
    }

    [TestMethod]
    public async Task ClosingPush_RepositoryChangedDuringBatchSkipsRemainingRemotes()
    {
        await using Fixture fixture = new() { HasOutgoingBeforePull = true, SwitchRepositoryOnPush = true };
        bool result = await fixture.CloseWithPushAsync(pushAll: true, () => Task.FromResult<bool?>(true));

        Assert.IsFalse(result);
        Assert.HasCount(1, fixture.PushRequests);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly GitRemote _remote = new("origin", "https://example.test/repo", "https://example.test/repo");
        private readonly GitRemote _fork = new("fork", "https://example.test/fork", "https://example.test/fork");
        private bool _pulled;
        private bool _fetched;
        private readonly DispatcherQueueController _queue = DispatcherQueueController.CreateOnDedicatedThread();
        public MainWindowViewModel Window { get; }
        public AppSettings Settings { get; } = new();
        public SynchronizationViewModel ViewModel { get; }
        public List<string> Operations { get; } = [];
        public List<GitPushRequest> PushRequests { get; } = [];
        public bool HasUpstream { get; init; } = true;
        public bool HasRemotes { get; init; } = true;
        public bool HasOutgoingBeforePull { get; init; }
        public bool HasOutgoingOnOtherBranch { get; init; } = true;
        public bool HasUnpublishedTag { get; init; } = true;
        public int CurrentBranchPushBehind { get; init; }
        public bool ForcePushConfirmation { get; init; }
        public bool SwitchRepositoryOnPush { get; init; }
        public int ForceConfirmations { get; private set; }
        public int FullSnapshotRequests { get; private set; }
        public int RemoteReads { get; private set; }
        public bool HasOutgoingAfterPull { get; init; } = true;
        public bool HasCurrentBranch { get; set; } = true;
        public bool HasIncomingOnCurrentBranch { get; init; }
        public bool HasTrackingTarget { get; init; } = true;
        public bool HasIncomingOnOtherBranch { get; init; }
        public bool HasConflictingTag { get; init; }
        public bool HasNewTag { get; init; }
        public bool HasIncomingTags { get; init; }
        public Task? ResumeFetch { get; init; }
        public TaskCompletionSource FetchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<NavigationRequestedEventArgs> Navigations { get; } = [];
        public string? Failure { get; init; }
        public int PullArgumentCount { get; private set; }
        public bool CapturedTagReferences { get; private set; }
        public IReadOnlyDictionary<string, string> FetchedTagReferences { get; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, string>? SnapshotTagReferences { get; private set; }

        public Fixture()
        {
            StrongReferenceMessenger messenger = new();
            ILocalizationService strings = Stub.Create<ILocalizationService>((method, args) =>
                method == "get_CurrentLanguage" ? AppLanguage.English : args![0] + " {0}");
            IGitRemoteService remotes = Stub.Create<IGitRemoteService>((method, args) => method switch
            {
                "GetConfiguredSynchronizationSnapshotAsync" =>
                    GetSnapshotAsync((IReadOnlyDictionary<string, string>?)args![3], full: true),
                "GetLocalConfiguredSynchronizationSnapshotAsync" => GetSnapshotAsync(),
                "FetchSynchronizationRemotesAsync" => FetchAsync((bool)args![3]!),
                "PullAsync" => PullAsync(args!),
                "PushAsync" => PushAsync((GitPushRequest)args![1]!),
                _ => throw new NotSupportedException(method)
            });
            IGitSubmoduleService submodules = Stub.Create<IGitSubmoduleService>((method, _) => method switch
            {
                "GetApplicationStatesAsync" => Task.FromResult<IReadOnlyList<GitSubmoduleApplicationState>>([]),
                "GetReferenceChangesAsync" => Task.FromResult<IReadOnlyList<GitSubmoduleReferenceChange>>([]),
                _ => throw new NotSupportedException(method)
            });
            IGitTagService tags = Stub.Create<IGitTagService>((method, _) => method == "GetLocalTagsAsync"
                ? Task.FromResult<IReadOnlyList<GitTag>>([new("v1", false, false, "hash", "", null)])
                : throw new NotSupportedException(method));
            IGitService git = Stub.Create<IGitService>((method, args) => method switch
            {
                "get_Remotes" => remotes,
                "get_Submodules" => submodules,
                "get_Tags" => tags,
                "ExecuteAsync" => ((Func<Task>)args![0]!)(),
                "GetRemotesAsync" => GetRemotesAsync(),
                "GetCurrentBranchRemoteStatusAsync" => Task.FromResult(new GitCurrentBranchRemoteStatus(
                    HasUpstream,
                    HasTrackingTarget ? new GitRemoteBranchStatus("origin", "origin/main", true,
                        HasOutgoingBeforePull ? 1 : 0, HasIncomingOnCurrentBranch ? 1 : 0) : null,
                    new GitRemoteBranchStatus("fork", "fork/main", true, 0, CurrentBranchPushBehind))),
                "GetLastFetchTimeAsync" => Task.FromResult<DateTimeOffset?>(null),
                _ => throw new NotSupportedException(method)
            });
            Window = new MainWindowViewModel(
                Stub.Create<IRecentRepositoriesService>((_, _) => Array.Empty<RepositoryInfo>()), strings, git,
                Stub.Create<IClipboardService>(), new TestProductInfoService(), messenger,
                Stub.Create<ISettingsService>((method, _) => method == "GetDefaultRemoteName" ? null : Settings));
            Window.SetCurrentRepository(new RepositoryInfo(Environment.CurrentDirectory, "repo", "main"), []);
            ViewModel = new SynchronizationViewModel(Window, git, strings, Stub.Create<IClipboardService>(),
                Stub.Create<IDialogService>((method, _) =>
                {
                    if (method != "ConfirmAsync")
                    {
                        throw new NotSupportedException(method);
                    }
                    ForceConfirmations++;
                    return Task.FromResult(ForcePushConfirmation);
                }), messenger,
                Stub.Create<IAsyncCommandExecutor>((_, args) => ((Func<Task>)args![0]!)()));
            Window.NavigationRequested += (_, args) =>
            {
                Operations.Add("navigate");
                Navigations.Add(args);
            };
        }

        public async ValueTask DisposeAsync() => await _queue.ShutdownQueueAsync();

        public void AttachDispatcher() => ViewModel.InitializeDispatcherQueue(_queue.DispatcherQueue);

        public Task<bool> CloseWithPushAsync(bool pushAll, Func<Task<bool?>> confirm, Func<Task<bool>>? confirmClose = null)
        {
            ViewModel.InitializeDispatcherQueue(_queue.DispatcherQueue);
            return ViewModel.ConfirmPushAndCloseAsync(Window.CurrentRepository!, pushAll, confirm, confirmClose);
        }

        public Task OpenAsync()
        {
            ViewModel.InitializeDispatcherQueue(_queue.DispatcherQueue);
            if (!HasCurrentBranch)
            {
                Window.UpdateCurrentBranch("Detached HEAD");
            }
            Task opening = Task.CompletedTask;
            Window.OpeningSynchronizationRequested += OnOpeningRequested;
            Window.CompleteRepositoryOpen(Window.CurrentRepository!);
            Window.OpeningSynchronizationRequested -= OnOpeningRequested;
            return opening;

            void OnOpeningRequested(object? _, (RepositoryInfo Repository, bool Pull) request) =>
                opening = ViewModel.RefreshOnRepositoryOpenAsync(request.Repository, request.Pull);
        }

        public async Task InitializeAsync()
        {
            AttachDispatcher();
            await ViewModel.RefreshSynchronizationLocalAsync();
            Operations.Clear();
        }

        private Task<SynchronizationSnapshot> GetSnapshotAsync(
            IReadOnlyDictionary<string, string>? fetchedTags = null, bool full = false)
        {
            Operations.Add("snapshot");
            if (full)
            {
                FullSnapshotRequests++;
            }
            SnapshotTagReferences = fetchedTags;
            if (Failure == "preflight" || (_pulled && Failure == "snapshot"))
            {
                throw new DirectoryNotFoundException("snapshot failed");
            }

            int ahead = (_pulled ? HasOutgoingAfterPull : HasOutgoingBeforePull) ? 1 : 0;
            BranchSynchronizationItem branch = new("main", HasCurrentBranch,
                HasUpstream ? "origin/main" : "", "origin", "=", "origin", "", "origin/main", ">",
                ahead, CurrentBranchPushBehind, false, "origin/main", true, true, ahead, HasIncomingOnCurrentBranch && !_pulled ? 1 : 0);
            int otherAhead = HasOutgoingOnOtherBranch ? 1 : 0;
            BranchSynchronizationItem otherBranch = new("feature", false,
                "origin/feature", "origin", "=", "fork", "fork", "fork/feature", ">",
                otherAhead, 0, true, "origin/feature", true, true, otherAhead, HasIncomingOnOtherBranch ? 1 : 0);
            string remoteHash = HasConflictingTag ? "different" : HasUnpublishedTag ? "" : "hash";
            List<TagSynchronizationItem> tags = [new(new GitTag("v1", false, false, "hash", "", null), remoteHash, remoteHash)];
            if (_fetched && HasNewTag)
            {
                tags.Add(new(new GitTag("v2", false, false, "new", "", null), "new", "new"));
            }
            Dictionary<string, (string ReferenceObjectHash, string ObjectHash)>? remoteTagReferences = null;
            if (HasIncomingTags)
            {
                remoteTagReferences = tags.Where(tag => tag.IsPublishedToRemote)
                    .ToDictionary(tag => tag.Name, tag => (tag.RemoteReferenceObjectHash, tag.RemoteObjectHash));
                remoteTagReferences.Add("remote-only-1", ("first", "first"));
                remoteTagReferences.Add("remote-only-2", ("second", "second"));
            }
            return Task.FromResult(new SynchronizationSnapshot(_remote, [branch, otherBranch], tags, remoteTagReferences));
        }

        private Task<IReadOnlyList<GitRemote>> GetRemotesAsync()
        {
            RemoteReads++;
            return Task.FromResult<IReadOnlyList<GitRemote>>(HasRemotes ? [_remote, _fork] : []);
        }

        private async Task<(GitRemoteOperationResult, IReadOnlyDictionary<string, string>?)> FetchAsync(bool captureTagReferences)
        {
            Operations.Add("fetch");
            CapturedTagReferences = captureTagReferences;
            if (Failure == "fetch")
            {
                throw new DirectoryNotFoundException("fetch failed");
            }
            if (Failure == "rejected fetch")
            {
                throw new GitRemoteOperationException("would clobber existing tag", 1, GitRemoteOperationErrorKind.NonFastForward);
            }

            FetchStarted.TrySetResult();
            if (ResumeFetch is not null)
            {
                await ResumeFetch;
            }
            _fetched = true;
            return (new GitRemoteOperationResult("fetched"), captureTagReferences ? FetchedTagReferences : null);
        }

        private Task<GitRemoteOperationResult> PullAsync(object?[] args)
        {
            Operations.Add("pull");
            PullArgumentCount = args.Length;
            Assert.IsFalse(ViewModel.SynchronizeCommand.CanExecute(null));
            Assert.IsFalse(ViewModel.PullCommand.CanExecute(null));
            if (Failure == "pull")
            {
                throw new DirectoryNotFoundException("pull failed");
            }
            if (Failure == "cancel")
            {
                ViewModel.CancelRemoteOperationCommand.Execute(null);
                ((CancellationToken)args[^1]!).ThrowIfCancellationRequested();
            }
            _pulled = true;
            return Task.FromResult(new GitRemoteOperationResult("pulled"));
        }

        private Task<GitRemoteOperationResult> PushAsync(GitPushRequest request)
        {
            Operations.Add("push");
            PushRequests.Add(request);
            if (Failure == "push")
            {
                throw new DirectoryNotFoundException("push failed");
            }
            if (SwitchRepositoryOnPush)
            {
                Window.SetCurrentRepository(new RepositoryInfo(Environment.CurrentDirectory, "another", "main"), []);
            }
            return Task.FromResult(new GitRemoteOperationResult("pushed"));
        }
    }
}
