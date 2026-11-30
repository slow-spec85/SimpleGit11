using SimpleGit11.Extensions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimpleGit11.Messages;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;

namespace SimpleGit11.ViewModels;

public sealed partial class SynchronizationViewModel : AppNotificationViewModelBase,
    IRecipient<RepositoryChangedMessage>
{
    private readonly IAsyncCommandExecutor _asyncCommandExecutor;
    private readonly MainWindowViewModel _mainWindowViewModel;
    private readonly IGitService _gitService;
    private readonly ILocalizationService _localizationService;
    private readonly IDialogService _dialogService;
    private readonly IClipboardService _clipboardService;
    private DispatcherQueue? _dispatcherQueue;
    private CancellationTokenSource? _remoteOperationCancellationTokenSource;
    private bool _hasRefreshed;
    private bool _isUpdatingRemoteSelection;
    private string? _lastRepositoryPath;
    private string? _snapshotRepositoryPath;
    private DateTimeOffset? _lastSuccessfulFetch;

    public SynchronizationViewModel(
        MainWindowViewModel mainWindowViewModel,
        IGitService gitService,
        ILocalizationService localizationService,
        IClipboardService clipboardService,
        IDialogService dialogService,
        IMessenger messenger,
        IAsyncCommandExecutor asyncCommandExecutor)
        : base(messenger)
    {
        _mainWindowViewModel = mainWindowViewModel;
        _gitService = gitService;
        _localizationService = localizationService;
        _dialogService = dialogService;
        _clipboardService = clipboardService;
        _asyncCommandExecutor = asyncCommandExecutor
            ?? throw new ArgumentNullException(nameof(asyncCommandExecutor));
        messenger.RegisterAll(this);
        Remotes = [];
        RemoteOptions = [];
        LocalBranches = [];
        Tags = [];
        IncomingBranches = [];
        LocalSubmoduleChanges = [];
        IncomingSubmoduleChanges = [];
        SubmodulesRequiringApplication = [];
        ProgressMessage = "";
    }

    public void Receive(RepositoryChangedMessage message)
    {
        _lastRepositoryPath = null;
        _lastSuccessfulFetch = null;
        _hasRefreshed = false;
        ClearNotification();
        ClearSynchronizationState();
        RemoteOptions = [];
    }

    [ObservableProperty]
    public partial IReadOnlyList<GitRemote> Remotes { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<RemoteSelectionItem> RemoteOptions { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<BranchSynchronizationViewItem> LocalBranches { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<TagSynchronizationViewItem> Tags { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<BranchSynchronizationViewItem> IncomingBranches { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<SubmoduleSynchronizationViewItem> LocalSubmoduleChanges { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<SubmoduleSynchronizationViewItem> IncomingSubmoduleChanges { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSynchronized))]
    [NotifyPropertyChangedFor(nameof(HasSynchronizationContent))]
    public partial IReadOnlyList<SubmoduleApplicationViewItem> SubmodulesRequiringApplication { get; private set; }

    [RelayCommand(CanExecute = nameof(CanRefreshSynchronization), FlowExceptionsToTaskScheduler = true)]
    private Task OnRefreshSynchronizationAsync() =>
        _asyncCommandExecutor.ExecuteAsync(RefreshSynchronizationAsync);

    private bool CanRefreshSynchronization() => !IsGitOperationRunning;

    [RelayCommand(CanExecute = nameof(CanSynchronize), FlowExceptionsToTaskScheduler = true)]
    private Task OnSynchronizeAsync() => _asyncCommandExecutor.ExecuteAsync(SynchronizeAsync);

    private bool CanSynchronize() => CanRunRemoteOperation && Snapshot?.CurrentBranch is not null;

    [RelayCommand(CanExecute = nameof(CanQuickSynchronize), FlowExceptionsToTaskScheduler = true)]
    private Task OnQuickSynchronizeAsync() => _asyncCommandExecutor.ExecuteAsync(QuickSynchronizeAsync);

    private bool CanQuickSynchronize() => _mainWindowViewModel.CurrentRepository is not null && !IsGitOperationRunning;

    private async Task QuickSynchronizeAsync()
    {
        if (!CanQuickSynchronize() || _mainWindowViewModel.CurrentRepository is not { } repository) { return; }
        bool refreshed = await RefreshSynchronizationLocalCoreAsync(reportMissingRemote: true);
        if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }

        if (refreshed && CanSynchronize())
        {
            await SynchronizeAsync();
        }
        else if (refreshed && Snapshot?.CurrentBranch is null)
        {
            ShowError(_localizationService.GetString("QuickSynchronizeRequiresBranch"));
        }
    }

    private async Task SynchronizeAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (!CanSynchronize() || !await PullAsync()
            || _mainWindowViewModel.CurrentRepository != repository)
        {
            return;
        }

        BranchSynchronizationViewItem? currentBranch = LocalBranches.FirstOrDefault(branch => branch.IsCurrentBranch);
        if (CanPushBranch(currentBranch))
        {
            await PushBranchAsync(currentBranch);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPull), FlowExceptionsToTaskScheduler = true)]
    private Task OnPullAsync() => _asyncCommandExecutor.ExecuteAsync(PullAsync);

    [RelayCommand(CanExecute = nameof(CanSwitchAndPull), FlowExceptionsToTaskScheduler = true)]
    private Task OnSwitchAndPullAsync(BranchSynchronizationViewItem? branch) =>
        _asyncCommandExecutor.ExecuteAsync(() => SwitchAndPullAsync(branch));

    private bool CanSwitchAndPull(BranchSynchronizationViewItem? branch) =>
        CanRunRemoteOperation && branch is { CanSwitchAndPull: true };

    [RelayCommand(CanExecute = nameof(CanPushAllChanges), FlowExceptionsToTaskScheduler = true)]
    private Task OnPushAsync() =>
        _asyncCommandExecutor.ExecuteAsync(() => PushAllChangesAsync(GitPushMode.Regular));

    [RelayCommand(CanExecute = nameof(CanPushAllChanges), FlowExceptionsToTaskScheduler = true)]
    private Task OnAtomicPushAsync() =>
        _asyncCommandExecutor.ExecuteAsync(() => PushAllChangesAsync(GitPushMode.Atomic));

    [RelayCommand(CanExecute = nameof(CanPushBranches), FlowExceptionsToTaskScheduler = true)]
    private Task OnPushAllBranchesAsync() => _asyncCommandExecutor.ExecuteAsync(PushAllBranchesAsync);

    [RelayCommand(CanExecute = nameof(CanPushTags), FlowExceptionsToTaskScheduler = true)]
    private Task OnPushAllTagsAsync() => _asyncCommandExecutor.ExecuteAsync(PushAllTagsAsync);

    [RelayCommand(CanExecute = nameof(CanPushBranch), FlowExceptionsToTaskScheduler = true)]
    private Task OnPushBranchAsync(BranchSynchronizationViewItem? branch) =>
        _asyncCommandExecutor.ExecuteAsync(() => PushBranchAsync(branch));

    private bool CanPushBranch(BranchSynchronizationViewItem? branch) =>
        CanRunRemoteOperation && branch is { CanPush: true };

    [RelayCommand(CanExecute = nameof(CanPushTag), FlowExceptionsToTaskScheduler = true)]
    private Task OnPushTagAsync(TagSynchronizationViewItem? tag) =>
        _asyncCommandExecutor.ExecuteAsync(() => PushTagAsync(tag));

    private bool CanPushTag(TagSynchronizationViewItem? tag) =>
        CanRunRemoteOperation && tag is { CanPush: true };

    [RelayCommand(CanExecute = nameof(CanCancelRemoteOperation))]
    private void OnCancelRemoteOperation() => CancelRemoteOperation();

    [RelayCommand(CanExecute = nameof(CanAddRemote), FlowExceptionsToTaskScheduler = true)]
    private Task OnAddRemoteAsync() => _asyncCommandExecutor.ExecuteAsync(AddRemoteAsync);

    [RelayCommand(CanExecute = nameof(CanRunRemoteOperation), FlowExceptionsToTaskScheduler = true)]
    private Task OnEditRemoteUrlAsync() => _asyncCommandExecutor.ExecuteAsync(EditRemoteUrlAsync);

    [RelayCommand(CanExecute = nameof(CanRemoveRemote), FlowExceptionsToTaskScheduler = true)]
    private Task OnRemoveRemoteAsync() => _asyncCommandExecutor.ExecuteAsync(RemoveRemoteAsync);

    [RelayCommand(CanExecute = nameof(CanApplySubmodule), FlowExceptionsToTaskScheduler = true)]
    private Task OnApplySubmoduleAsync(SubmoduleApplicationViewItem? submodule) =>
        _asyncCommandExecutor.ExecuteAsync(() => ApplySubmoduleAsync(submodule));

    private bool CanApplySubmodule(SubmoduleApplicationViewItem? submodule) =>
        submodule is not null
        && _mainWindowViewModel.CurrentRepository?.Path == _snapshotRepositoryPath
        && !IsGitOperationRunning;

    [RelayCommand(CanExecute = nameof(CanApplyAllSubmodules), FlowExceptionsToTaskScheduler = true)]
    private Task OnApplyAllSubmodulesAsync() =>
        _asyncCommandExecutor.ExecuteAsync(ApplyAllSubmodulesAsync);

    private bool CanApplyAllSubmodules() => _mainWindowViewModel.CurrentRepository?.Path == _snapshotRepositoryPath
        && SubmodulesRequiringApplication.Count > 0
        && !IsGitOperationRunning;

    [RelayCommand]
    private void OnCopyText(string? text)
    {
        if (text is not null)
        {
            _clipboardService.SetText(text);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationIncomingCount))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationOutgoingCount))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationIncomingVisibility))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationOutgoingVisibility))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationDescription))]
    public partial GitRemote? SelectedRemote { get; set; }

    [ObservableProperty]
    public partial RemoteSelectionItem? SelectedRemoteOption { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSynchronized))]
    [NotifyPropertyChangedFor(nameof(HasSynchronizationContent))]
    [NotifyPropertyChangedFor(nameof(CanPull))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationIncomingCount))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationOutgoingCount))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationIncomingVisibility))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationOutgoingVisibility))]
    [NotifyPropertyChangedFor(nameof(QuickSynchronizationDescription))]
    public partial SynchronizationSnapshot? Snapshot { get; private set; }

    private SynchronizationSnapshot? SelectedRemoteSnapshot =>
        Snapshot is { } snapshot && snapshot.Remote.Name == SelectedRemote?.Name ? snapshot : null;

    private (long Incoming, long Outgoing) QuickSynchronizationTotals => SelectedRemoteSnapshot is { } snapshot
        ? ((long)(snapshot.CurrentBranch?.BehindCount ?? 0) + snapshot.IncomingTagCount,
           (long)(snapshot.CurrentBranch?.PushAheadCount ?? 0) + snapshot.TagsToPush.Count)
        : default;

    public int QuickSynchronizationIncomingCount => (int)Math.Min(QuickSynchronizationTotals.Incoming, int.MaxValue);

    public int QuickSynchronizationOutgoingCount => (int)Math.Min(QuickSynchronizationTotals.Outgoing, int.MaxValue);

    public Visibility QuickSynchronizationIncomingVisibility =>
        QuickSynchronizationIncomingCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility QuickSynchronizationOutgoingVisibility =>
        QuickSynchronizationOutgoingCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string QuickSynchronizationDescription
    {
        get
        {
            if (SelectedRemoteSnapshot is not { } snapshot) { return ""; }

            (long incoming, long outgoing) = QuickSynchronizationTotals;
            return string.Format(CultureInfo.CurrentCulture, _localizationService.GetString("QuickSynchronizationCountsDescription"),
                incoming, outgoing, snapshot.CurrentBranch?.BehindCount ?? 0,
                snapshot.CurrentBranch?.PushAheadCount ?? 0, snapshot.IncomingTagCount, snapshot.TagsToPush.Count);
        }
    }

    [ObservableProperty]
    public partial string ProgressMessage { get; private set; }

    [ObservableProperty]
    public partial bool IsGitOperationRunning { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSynchronizationContent))]
    public partial bool HasNoRemotes { get; private set; }

    partial void OnRemotesChanged(IReadOnlyList<GitRemote> value)
    {
        UpdateRemoteOptions();
    }

    partial void OnSelectedRemoteChanged(GitRemote? value)
    {
        _mainWindowViewModel.SelectRemote(value?.Name);
        SyncSelectedRemoteOption();
        UpdateCommandStates();
        if (_hasRefreshed && !_isUpdatingRemoteSelection && !IsGitOperationRunning)
        {
            _ = RefreshSelectedRemoteAsync();
        }
    }

    partial void OnSelectedRemoteOptionChanged(RemoteSelectionItem? value)
    {
        if (_isUpdatingRemoteSelection)
        {
            return;
        }

        if (value?.IsAddNew == true)
        {
            _ = AddRemoteFromSelectorAsync();
            return;
        }

        SelectedRemote = value?.Remote;
    }

    partial void OnProgressMessageChanged(string value)
    {
        PublishSynchronizationOperationState();
    }

    partial void OnIsGitOperationRunningChanged(bool value)
    {
        UpdateCommandStates();
        PublishSynchronizationOperationState();
    }

    public bool IsSynchronized => Snapshot?.IsSynchronized == true
        && SubmodulesRequiringApplication.Count == 0;

    public bool HasSynchronizationContent => Snapshot is not null && !IsSynchronized && !HasNoRemotes;

    public bool HasLocalChanges => LocalBranches.Count > 0
        || Tags.Count > 0
        || LocalSubmoduleChanges.Count > 0;

    public bool HasBranchChanges => LocalBranches.Count > 0;

    public bool HasTagChanges => Tags.Count > 0;

    public int BranchChangesCount => LocalBranches.Count;

    public int TagChangesCount => Tags.Count;

    public bool HasLocalSubmoduleChanges => LocalSubmoduleChanges.Count > 0;

    public int LocalSubmoduleChangesCount => LocalSubmoduleChanges.Count;

    public bool HasRemoteChanges => IncomingBranches.Count > 0
        || IncomingSubmoduleChanges.Count > 0;

    public bool HasIncomingSubmoduleChanges => IncomingSubmoduleChanges.Count > 0;

    public int IncomingSubmoduleChangesCount => IncomingSubmoduleChanges.Count;

    public bool HasSubmodulesRequiringApplication => SubmodulesRequiringApplication.Count > 0;

    public int SubmodulesRequiringApplicationCount => SubmodulesRequiringApplication.Count;

    public string LastSuccessfulFetchText => _lastSuccessfulFetch is null
        ? _localizationService.GetString("SynchronizationFetchNotPerformed")
        : string.Format(
            _localizationService.GetString("SynchronizationLastFetch"),
            _lastSuccessfulFetch.Value.ToString("g", CultureInfo.CurrentCulture));

    public bool CanRunRemoteOperation => SelectedRemote is not null
        && _mainWindowViewModel.CurrentRepository is not null
        && !IsGitOperationRunning;

    public bool CanAddRemote => _mainWindowViewModel.CurrentRepository is not null
        && !IsGitOperationRunning;

    public bool CanUseRemoteSelector => _mainWindowViewModel.CurrentRepository is not null
        && !IsGitOperationRunning;

    public bool CanRemoveRemote => CanRunRemoteOperation;

    public bool CanPull => CanRunRemoteOperation
        && Snapshot?.CurrentBranch is not null;

    public bool CanPushBranches => CanRunRemoteOperation
        && LocalBranches.Any(item => item.CanPush);

    public bool CanPushTags => CanRunRemoteOperation
        && Tags.Any(item => item.CanPush);

    public bool CanPushAllChanges => CanPushBranches || CanPushTags;

    public bool IsRemoteOperationCancelable => _remoteOperationCancellationTokenSource is not null;

    public bool CanCancelRemoteOperation => _remoteOperationCancellationTokenSource is
    {
        IsCancellationRequested: false
    };

    public void InitializeDispatcherQueue(DispatcherQueue dispatcherQueue)
    {
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        _dispatcherQueue = dispatcherQueue;
    }

    public Task RefreshSynchronizationLocalAsync() => RefreshSynchronizationLocalCoreAsync();

    public Task RefreshNavigationCountsAsync() => RefreshSynchronizationLocalCoreAsync(showNotifications: false);

    private async Task<bool> RefreshSynchronizationLocalCoreAsync(
        bool reportMissingRemote = false, bool showNotifications = true)
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        bool hasKnownRemoteState = Snapshot is not null
            && _snapshotRepositoryPath == repository?.Path
            && Snapshot.Remote.Name == SelectedRemote?.Name;
        bool refreshed = false;
        await RunGitOperationAsync(
            _localizationService.GetString("RefreshingSynchronizationProgress"),
            async cancellationToken =>
            {
                if (ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository))
                {
                    refreshed = await RefreshCoreAsync(
                        fetch: false, useKnownRemoteTagState: hasKnownRemoteState,
                        cancellationToken, reportMissingRemote, showNotifications);
                }
            },
            canCancel: !hasKnownRemoteState);
        return refreshed;
    }

    private Task RefreshSynchronizationAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        return RunGitOperationAsync(
            _localizationService.GetString("RefreshingSynchronizationProgress"),
            cancellationToken => _mainWindowViewModel.CurrentRepository != repository
                ? Task.CompletedTask
                : RefreshCoreAsync(
                    fetch: true,
                    useKnownRemoteTagState: false,
                    cancellationToken),
            canCancel: true);
    }

    private Task RefreshSelectedRemoteAsync()
    {
        return RunGitOperationAsync(
            _localizationService.GetString("RefreshingSynchronizationProgress"),
            cancellationToken => RefreshSnapshotAsync(cancellationToken),
            canCancel: true);
    }

    private async Task<bool> RefreshCoreAsync(
        bool fetch,
        bool useKnownRemoteTagState,
        CancellationToken cancellationToken,
        bool reportMissingRemote = false,
        bool showNotifications = true)
    {
        if (showNotifications) { ClearNotification(); }
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null)
        {
            ClearSynchronizationState();
            if (showNotifications) { ShowError(_localizationService.GetString("OpenRepositoryBeforeSynchronization")); }
            return false;
        }

        try
        {
            GitRemote? remote = await LoadRemotesAsync(repository, cancellationToken);
            if (_mainWindowViewModel.CurrentRepository != repository)
            {
                return false;
            }

            await RefreshLastFetchTimeAsync(repository, cancellationToken);
            if (_mainWindowViewModel.CurrentRepository != repository)
            {
                return false;
            }

            if (remote is null)
            {
                if (reportMissingRemote)
                {
                    ShowError(_localizationService.GetString("SynchronizationNoRemotesInfoBar.Message"));
                }
                return false;
            }

            if (fetch)
            {
                await _gitService.Remotes.FetchSynchronizationRemotesAsync(repository, remote, cancellationToken);
                await RefreshLastFetchTimeAsync(repository, cancellationToken);
            }

            if (_mainWindowViewModel.CurrentRepository == repository)
            {
                return await RefreshSnapshotAsync(cancellationToken, useKnownRemoteTagState,
                    showNotifications: showNotifications);
            }
        }
        catch (Exception exception) when (IsExpectedGitException(exception))
        {
            if (showNotifications) { ShowGitError(exception, Remotes.Select(item => item.DisplayUrl)); }
        }
        return false;
    }

    private async Task RefreshLastFetchTimeAsync(RepositoryInfo repository, CancellationToken cancellationToken)
    {
        DateTimeOffset? lastFetch = await _gitService.GetLastFetchTimeAsync(repository, cancellationToken);
        if (_mainWindowViewModel.CurrentRepository == repository)
        {
            _lastSuccessfulFetch = lastFetch;
            OnPropertyChanged(nameof(LastSuccessfulFetchText));
        }
    }

    private async Task<GitRemote?> LoadRemotesAsync(RepositoryInfo repository, CancellationToken cancellationToken)
    {
        string? selectedRemoteName = string.IsNullOrWhiteSpace(_mainWindowViewModel.SelectedRemoteName)
            ? SelectedRemote?.Name
            : _mainWindowViewModel.SelectedRemoteName;
        IReadOnlyList<GitRemote> remotes = await _gitService.GetRemotesAsync(repository, cancellationToken);
        if (_mainWindowViewModel.CurrentRepository != repository)
        {
            return null;
        }

        _lastRepositoryPath = repository.Path;
        _hasRefreshed = true;
        _isUpdatingRemoteSelection = true;
        try
        {
            Remotes = CollectionSynchronization.ReuseItems(Remotes, remotes, remote => remote.Name,
                (previous, current) => previous.HasSameSnapshot(current));
            SelectedRemote = _mainWindowViewModel.ResolveSelectedRemote(Remotes, selectedRemoteName);
        }
        finally
        {
            _isUpdatingRemoteSelection = false;
        }

        HasNoRemotes = SelectedRemote is null;
        if (HasNoRemotes)
        {
            ClearSnapshot();
        }

        return SelectedRemote;
    }

    private async Task<bool> RefreshSnapshotAsync(
        CancellationToken cancellationToken,
        bool useKnownRemoteTagState = false,
        IReadOnlyDictionary<string, string>? fetchedTagReferences = null,
        bool showNotifications = true)
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        GitRemote? remote = SelectedRemote;
        if (repository is null || remote is null)
        {
            ClearSnapshot();
            return false;
        }

        try
        {
            SynchronizationSnapshot snapshot;
            if (useKnownRemoteTagState
                && Snapshot is SynchronizationSnapshot knownSnapshot
                && _snapshotRepositoryPath == repository.Path
                && knownSnapshot.Remote.Name == remote.Name)
            {
                snapshot = await _gitService.Remotes.GetLocalConfiguredSynchronizationSnapshotAsync(
                    repository,
                    remote,
                    knownSnapshot,
                    cancellationToken);
            }
            else
            {
                snapshot = await _gitService.Remotes.GetConfiguredSynchronizationSnapshotAsync(
                    repository,
                    remote,
                    cancellationToken,
                    fetchedTagReferences);
            }
            if (_mainWindowViewModel.CurrentRepository != repository
                || SelectedRemote?.Name != remote.Name)
            {
                return false;
            }

            await ApplySynchronizationSnapshotAsync(snapshot, repository, cancellationToken);
            return _mainWindowViewModel.CurrentRepository == repository && Snapshot == snapshot;
        }
        catch (Exception exception) when (IsExpectedGitException(exception))
        {
            if (showNotifications)
            {
                ShowGitError(exception, SelectedRemote is null ? [] : [SelectedRemote.FetchUrl]);
            }
            return false;
        }
    }

    private async Task ApplySynchronizationSnapshotAsync(
        SynchronizationSnapshot snapshot,
        RepositoryInfo repository,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<BranchSynchronizationViewItem> localBranches = snapshot.OutgoingBranches
            .Select(branch => new BranchSynchronizationViewItem(
                branch,
                _localizationService,
                BranchSynchronizationDirection.Outgoing))
            .ToList();
        IReadOnlyList<TagSynchronizationViewItem> tags = snapshot.Tags
            .Where(item => item.NeedsSynchronization)
            .Select(tag => new TagSynchronizationViewItem(tag, snapshot.Remote, _localizationService))
            .ToList();
        IReadOnlyList<BranchSynchronizationViewItem> incomingBranches = snapshot.IncomingBranches
            .Select(branch => new BranchSynchronizationViewItem(
                branch,
                _localizationService,
                BranchSynchronizationDirection.Incoming))
            .ToList();
        Task<IReadOnlyList<SubmoduleSynchronizationViewItem>> localSubmoduleChangesTask =
            CreateSubmoduleSynchronizationItemsAsync(
                repository,
                snapshot.OutgoingBranches,
                SubmoduleSynchronizationDirection.Outgoing,
                cancellationToken);
        Task<IReadOnlyList<SubmoduleSynchronizationViewItem>> incomingSubmoduleChangesTask =
            CreateSubmoduleSynchronizationItemsAsync(
                repository,
                snapshot.IncomingBranches,
                SubmoduleSynchronizationDirection.Incoming,
                cancellationToken);
        Task<IReadOnlyList<GitSubmoduleApplicationState>> applicationStatesTask =
            _gitService.Submodules.GetApplicationStatesAsync(repository, cancellationToken);
        await Task.WhenAll(
            localSubmoduleChangesTask,
            incomingSubmoduleChangesTask,
            applicationStatesTask);

        if (_mainWindowViewModel.CurrentRepository != repository
            || SelectedRemote?.Name != snapshot.Remote.Name)
        {
            return;
        }

        _snapshotRepositoryPath = repository.Path;
        LocalBranches = CollectionSynchronization.ReuseItems(LocalBranches, localBranches, item => item.Name,
            (previous, current) => previous.Branch.HasSameSnapshot(current.Branch) && previous.Description == current.Description);
        Tags = CollectionSynchronization.ReuseItems(Tags, tags, item => item.Name,
            (previous, current) => previous.Tag.LocalTag.HasSameSnapshot(current.Tag.LocalTag)
                && previous.Tag.RemoteReferenceObjectHash == current.Tag.RemoteReferenceObjectHash
                && previous.Tag.RemoteObjectHash == current.Tag.RemoteObjectHash && previous.Description == current.Description);
        IncomingBranches = CollectionSynchronization.ReuseItems(IncomingBranches, incomingBranches, item => item.Name,
            (previous, current) => previous.Branch.HasSameSnapshot(current.Branch) && previous.Description == current.Description);
        LocalSubmoduleChanges = ReuseSubmodules(LocalSubmoduleChanges, await localSubmoduleChangesTask);
        IncomingSubmoduleChanges = ReuseSubmodules(IncomingSubmoduleChanges, await incomingSubmoduleChangesTask);
        SubmodulesRequiringApplication = CollectionSynchronization.ReuseItems(SubmodulesRequiringApplication,
            (await applicationStatesTask).Select(state => new SubmoduleApplicationViewItem(state, _localizationService)),
            item => item.Path, (previous, current) => previous.State == current.State);
        Snapshot = snapshot;

        NotifySynchronizationStateChanged();
    }

    private static IReadOnlyList<SubmoduleSynchronizationViewItem> ReuseSubmodules(
        IReadOnlyList<SubmoduleSynchronizationViewItem> previous, IReadOnlyList<SubmoduleSynchronizationViewItem> current) =>
        CollectionSynchronization.ReuseItems(previous, current, item => (item.BranchName, item.Path),
            (old, item) => old.OldCommit == item.OldCommit && old.NewCommit == item.NewCommit
                && old.Kind == item.Kind && old.Description == item.Description);

    private async Task<IReadOnlyList<SubmoduleSynchronizationViewItem>> CreateSubmoduleSynchronizationItemsAsync(
        RepositoryInfo repository,
        IReadOnlyList<BranchSynchronizationItem> branches,
        SubmoduleSynchronizationDirection direction,
        CancellationToken cancellationToken)
    {
        List<SubmoduleSynchronizationViewItem> items = [];
        foreach (BranchSynchronizationItem branch in branches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? oldRevision = direction == SubmoduleSynchronizationDirection.Outgoing
                ? branch.IsPublishedToPushRemote ? branch.PushTrackingBranch : null
                : branch.Name;
            string newRevision = direction == SubmoduleSynchronizationDirection.Outgoing
                ? branch.Name
                : branch.RemoteTrackingBranch;
            if (string.IsNullOrWhiteSpace(newRevision))
            {
                continue;
            }

            IReadOnlyList<GitSubmoduleReferenceChange> changes =
                await _gitService.Submodules.GetReferenceChangesAsync(
                    repository.Path,
                    oldRevision,
                    newRevision,
                    cancellationToken);
            items.AddRange(changes.Select(change => new SubmoduleSynchronizationViewItem(
                change,
                branch.Name,
                direction,
                _localizationService)));
        }

        return items;
    }

    private Task ApplySubmoduleAsync(SubmoduleApplicationViewItem? submodule)
    {
        if (submodule is null
            || _mainWindowViewModel.CurrentRepository?.Path != _snapshotRepositoryPath)
        {
            return Task.CompletedTask;
        }

        GitSubmoduleApplicationState state = submodule.State;
        return RunSubmoduleApplicationAsync(
            string.Format(
                _localizationService.GetString("SynchronizationApplyingSubmoduleProgress"),
                state.Path),
            cancellationToken => _gitService.Submodules.ApplyPinnedAsync(
                state.OwnerRepositoryPath,
                state.RelativePath,
                recursive: true,
                cancellationToken: cancellationToken),
            string.Format(
                _localizationService.GetString("SynchronizationSubmoduleApplied"),
                state.Path));
    }

    private Task ApplyAllSubmodulesAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null
            || repository.Path != _snapshotRepositoryPath
            || SubmodulesRequiringApplication.Count == 0)
        {
            return Task.CompletedTask;
        }

        return RunSubmoduleApplicationAsync(
            _localizationService.GetString("SynchronizationApplyingAllSubmodulesProgress"),
            cancellationToken => _gitService.Submodules.ApplyPinnedAsync(
                repository.Path,
                recursive: true,
                cancellationToken: cancellationToken),
            _localizationService.GetString("SynchronizationAllSubmodulesApplied"));
    }

    private Task RunSubmoduleApplicationAsync(
        string progressMessage,
        Func<CancellationToken, Task> operation,
        string successMessage)
    {
        return RunGitOperationAsync(progressMessage, async cancellationToken =>
        {
            try
            {
                ClearNotification();
                await operation(cancellationToken);
                await RefreshSnapshotAsync(cancellationToken);
                ShowNotification(AppNotificationSeverity.Success, successMessage);
            }
            catch (Exception exception) when (IsExpectedGitException(exception))
            {
                await RefreshSnapshotAsync(cancellationToken);
                if (exception is GitCommandException)
                {
                    ShowError(
                        _localizationService.GetString("SynchronizationApplySubmoduleFailed"),
                        exception.Message);
                }
                else
                {
                    ShowGitError(exception);
                }
            }
        }, canCancel: true, mayChangeWorkingTree: true);
    }

    private Task<bool> PullAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        BranchSynchronizationItem? currentBranch = Snapshot?.CurrentBranch;
        GitRemote? defaultRemote = SelectedRemote;
        if (repository is null || currentBranch is null || defaultRemote is null)
        {
            return Task.FromResult(false);
        }

        return RunRemoteOperationAsync(
            _localizationService.GetString("PullingProgress"),
            async cancellationToken => await PullCurrentBranchAsync(
                repository, currentBranch.Name, currentBranch.HasUpstream, defaultRemote, cancellationToken),
            _localizationService.GetString("PullSucceeded"),
            mayCreateConflicts: true,
            remoteUrls: GetRemoteUrls(
                [currentBranch.HasUpstream ? currentBranch.UpstreamRemoteName : defaultRemote.Name],
                usePushUrl: false));
    }

    public Task RefreshOnRepositoryOpenAsync(RepositoryInfo repository, bool pull)
    {
        bool CanPullCurrentBranch() => !repository.IsDetachedHead && !string.IsNullOrWhiteSpace(repository.CurrentBranch);

        return RunGitOperationAsync(
            _localizationService.GetString("RefreshingSynchronizationProgress"),
            async cancellationToken =>
            {
                if (_mainWindowViewModel.CurrentRepository != repository)
                {
                    return;
                }

                ClearNotification();
                IReadOnlyDictionary<string, string>? fetchedTagReferences = null;
                GitRemoteOperationResult? pullResult = null;
                bool pulling = false;
                try
                {
                    GitRemote? remote = await LoadRemotesAsync(repository, cancellationToken);
                    if (remote is null)
                    {
                        return;
                    }

                    Dictionary<string, string> previousTags = (await _gitService.Tags.GetLocalTagsAsync(repository))
                        .ToDictionary(tag => tag.Name, tag => tag.ReferenceObjectHash, StringComparer.Ordinal);
                    if (_mainWindowViewModel.CurrentRepository != repository)
                    {
                        return;
                    }

                    (_, fetchedTagReferences) = await _gitService.Remotes.FetchSynchronizationRemotesAsync(
                        repository, remote, cancellationToken, captureTagReferences: true);
                    if (_mainWindowViewModel.CurrentRepository != repository)
                    {
                        return;
                    }

                    await RefreshLastFetchTimeAsync(repository, cancellationToken);
                    if (pull && CanPullCurrentBranch() && _mainWindowViewModel.CurrentRepository == repository)
                    {
                        string branchName = repository.CurrentBranch;
                        GitCurrentBranchRemoteStatus status = await _gitService.GetCurrentBranchRemoteStatusAsync(
                            repository, remote, cancellationToken);
                        if (_mainWindowViewModel.CurrentRepository != repository)
                        {
                            return;
                        }

                        if (repository.CurrentBranch == branchName
                            && status.TrackingTarget is { IsPublished: true, BehindCount: > 0 })
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            ProgressMessage = _localizationService.GetString("PullingProgress");
                            pulling = true;
                            pullResult = await PullCurrentBranchAsync(
                                repository, branchName, status.HasConfiguredUpstream, remote, cancellationToken);
                        }
                    }

                    if (_mainWindowViewModel.CurrentRepository != repository
                        || !await RefreshSnapshotAsync(cancellationToken, fetchedTagReferences: fetchedTagReferences)
                        || Snapshot is not { } snapshot)
                    {
                        return;
                    }

                    ShowOpeningSynchronizationDetails(snapshot, previousTags, pullResult);
                    NavigateToIncomingChanges(repository);
                }
                catch (Exception exception) when (IsExpectedGitException(exception))
                {
                    if (_mainWindowViewModel.CurrentRepository != repository)
                    {
                        return;
                    }

                    if (pulling)
                    {
                        bool refreshed = await RefreshSnapshotAsync(cancellationToken, fetchedTagReferences: fetchedTagReferences);
                        if (exception is GitCommandException gitException
                            && await _mainWindowViewModel.TryShowConflictWarningAsync(repository, this, gitException))
                        {
                            return;
                        }
                        if (refreshed)
                        {
                            NavigateToIncomingChanges(repository);
                        }
                    }
                    else if (exception is GitRemoteOperationException { Kind: GitRemoteOperationErrorKind.NonFastForward }
                        && await RefreshSnapshotAsync(cancellationToken))
                    {
                        NavigateToIncomingChanges(repository);
                    }

                    if (_mainWindowViewModel.CurrentRepository == repository)
                    {
                        ShowGitError(exception, Remotes.Select(item => item.DisplayUrl));
                    }
                }
            },
            canCancel: true,
            mayChangeWorkingTree: pull && CanPullCurrentBranch());
    }

    private void NavigateToIncomingChanges(RepositoryInfo repository)
    {
        if (_mainWindowViewModel.CurrentRepository == repository
            && (HasRemoteChanges || Snapshot is { ConflictingTags.Count: > 0 }))
        {
            _mainWindowViewModel.RequestNavigation(AppNavigationTarget.Synchronization, repository);
        }
    }

    private void ShowOpeningSynchronizationDetails(
        SynchronizationSnapshot snapshot,
        IReadOnlyDictionary<string, string> previousTags,
        GitRemoteOperationResult? pullResult)
    {
        string[] receivedTags = snapshot.Tags.Select(item => item.LocalTag)
            .Where(tag => !previousTags.TryGetValue(tag.Name, out string? hash)
                || !string.Equals(hash, tag.ReferenceObjectHash, StringComparison.OrdinalIgnoreCase))
            .Select(tag => tag.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (pullResult is null && receivedTags.Length == 0)
        {
            return;
        }

        List<string> details = [];
        if (!string.IsNullOrWhiteSpace(pullResult?.Output))
        {
            details.Add(pullResult.Output.Trim());
        }
        if (receivedTags.Length > 0)
        {
            details.Add(_localizationService.GetString("SynchronizationReceivedTagsDetails")
                + Environment.NewLine + string.Join(Environment.NewLine, receivedTags));
        }

        ShowNotification(
            AppNotificationSeverity.Success,
            _localizationService.GetString(pullResult is null ? "SynchronizationReceivedTags" : "PullSucceeded"),
            string.Join(Environment.NewLine + Environment.NewLine, details));
    }

    private async Task<GitRemoteOperationResult> PullCurrentBranchAsync(
        RepositoryInfo repository,
        string branchName,
        bool hasUpstream,
        GitRemote defaultRemote,
        CancellationToken cancellationToken)
    {
        GitRemoteOperationResult result = hasUpstream
            ? await _gitService.Remotes.PullAsync(repository, cancellationToken)
            : await _gitService.Remotes.PullAsync(repository, defaultRemote.Name, branchName, cancellationToken);
        await RefreshLastFetchTimeAsync(repository, cancellationToken);
        return result;
    }

    private async Task SwitchAndPullAsync(BranchSynchronizationViewItem? item)
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        GitRemote? defaultRemote = SelectedRemote;
        if (repository is null
            || defaultRemote is null
            || item is not { CanSwitchAndPull: true })
        {
            return;
        }

        BranchSynchronizationItem branch = item.Branch;
        await BranchSwitchAndPullOperation.RunWhenConfirmedAsync(
            () => _dialogService.ConfirmAsync(
                string.Format(
                    _localizationService.GetString("SwitchAndPullDialogTitle"),
                    branch.Name),
                string.Format(
                    _localizationService.GetString("SwitchAndPullDialogMessage"),
                    branch.Name,
                    branch.HasUpstream ? branch.UpstreamBranch : $"{defaultRemote.Name}/{branch.Name}"),
                _localizationService.GetString("SwitchAndPullDialogPrimaryButton")),
            () => RunRemoteOperationAsync(
                string.Format(_localizationService.GetString("SwitchingAndPullingProgress"), branch.Name),
                async cancellationToken =>
                {
                    GitRemoteOperationResult result = await BranchSwitchAndPullOperation.ExecuteAsync(
                        _gitService.Branches,
                        _gitService.Remotes,
                        repository,
                        branch,
                        defaultRemote,
                        branchName =>
                        {
                            if (_mainWindowViewModel.CurrentRepository == repository)
                            {
                                _mainWindowViewModel.UpdateCurrentBranch(branchName);
                            }
                        },
                        cancellationToken);
                    _lastSuccessfulFetch = await _gitService.GetLastFetchTimeAsync(repository, cancellationToken);
                    OnPropertyChanged(nameof(LastSuccessfulFetchText));
                    return result;
                },
                string.Format(_localizationService.GetString("SwitchAndPullSucceeded"), branch.Name),
                mayCreateConflicts: true,
                remoteUrls: GetRemoteUrls(
                    [branch.HasUpstream ? branch.UpstreamRemoteName : defaultRemote.Name],
                    usePushUrl: false)));
    }

    private Task PushAllChangesAsync(GitPushMode mode)
    {
        return ExecutePushBatchAsync(
            LocalBranches.Where(item => item.CanPush).Select(item => item.Branch),
            Tags.Where(item => item.CanPush).Select(item => item.Tag),
            mode,
            mode == GitPushMode.Atomic
                ? "SynchronizationPushingAllAtomicallyProgress"
                : "SynchronizationPushingAllProgress",
            mode == GitPushMode.Atomic
                ? "SynchronizationAtomicPushAllSucceeded"
                : "SynchronizationPushAllSucceeded");
    }

    private Task PushAllBranchesAsync()
    {
        return ExecutePushBatchAsync(
            LocalBranches.Where(item => item.CanPush).Select(item => item.Branch),
            [],
            GitPushMode.Regular,
            "SynchronizationPushingBranchesProgress",
            "SynchronizationPushBranchesSucceeded");
    }

    private Task PushAllTagsAsync()
    {
        return ExecutePushBatchAsync(
            [],
            Tags.Where(item => item.CanPush).Select(item => item.Tag),
            GitPushMode.Regular,
            "SynchronizationPushingTagsProgress",
            "SynchronizationPushTagsSucceeded");
    }

    private Task PushBranchAsync(object? parameter)
    {
        if (parameter is not BranchSynchronizationViewItem item || !item.CanPush)
        {
            return Task.CompletedTask;
        }

        return ExecutePushBatchAsync(
            [item.Branch],
            [],
            GitPushMode.Regular,
            "SynchronizationPushingBranchProgress",
            "SynchronizationPushBranchSucceeded",
            item.Name);
    }

    private Task PushTagAsync(object? parameter)
    {
        if (parameter is not TagSynchronizationViewItem item || !item.CanPush)
        {
            return Task.CompletedTask;
        }

        return ExecutePushBatchAsync(
            [],
            [item.Tag],
            GitPushMode.Regular,
            "SynchronizationPushingTagProgress",
            "SynchronizationPushTagSucceeded",
            item.Name);
    }

    public async Task<bool> ConfirmPushAndCloseAsync(
        RepositoryInfo repository,
        bool pushAll,
        Func<Task<bool?>> confirmPush,
        Func<Task<bool>>? confirmCloseWithoutChanges = null)
    {
        string branchName = repository.CurrentBranch;
        SynchronizationSnapshot? pushSnapshot = null;
        bool noRemote = false;
        await RunGitOperationAsync(
            _localizationService.GetString("RefreshingSynchronizationProgress"),
            async cancellationToken =>
            {
                if (_mainWindowViewModel.CurrentRepository != repository)
                {
                    return;
                }

                if (SelectedRemoteSnapshot is { } cachedSnapshot
                    && _snapshotRepositoryPath == repository.Path
                    && cachedSnapshot.Remote.Name == _mainWindowViewModel.SelectedRemoteName
                    && (pushAll || cachedSnapshot.CurrentBranch?.Name == branchName))
                {
                    pushSnapshot = cachedSnapshot;
                    return;
                }

                ClearNotification();
                try
                {
                    GitRemote? remote = await LoadRemotesAsync(repository, cancellationToken);
                    if (remote is null)
                    {
                        noRemote = true;
                        return;
                    }

                    pushSnapshot = pushAll
                        ? await _gitService.Remotes.GetConfiguredSynchronizationSnapshotAsync(repository, remote, cancellationToken)
                        : await _gitService.Remotes.GetLocalConfiguredSynchronizationSnapshotAsync(
                            repository, remote, cancellationToken: cancellationToken);
                }
                catch (Exception exception) when (IsExpectedGitException(exception))
                {
                    if (_mainWindowViewModel.CurrentRepository == repository)
                    {
                        ShowGitError(exception, Remotes.Select(remote => remote.DisplayUrl));
                    }
                }
            },
            canCancel: true);

        if (_mainWindowViewModel.CurrentRepository != repository)
        {
            return false;
        }

        if (pushSnapshot is null)
        {
            return noRemote && (confirmCloseWithoutChanges is null || await confirmCloseWithoutChanges());
        }

        BranchSynchronizationItem? branch = pushAll ? null : pushSnapshot.CurrentBranch;
        IReadOnlyList<BranchSynchronizationItem> branches = pushAll
            ? pushSnapshot.OutgoingBranches
            : branch is { CanPush: true } ? [branch] : [];
        IReadOnlyList<TagSynchronizationItem> tags = pushAll ? pushSnapshot.TagsToPush : [];
        if (branches.Count == 0 && tags.Count == 0)
        {
            return confirmCloseWithoutChanges is null || await confirmCloseWithoutChanges();
        }

        if (branch is not null && branch.Name != branchName)
        {
            ShowError(_localizationService.GetString("BranchChangedBeforeClosePush"));
            return false;
        }

        bool? shouldPush = await confirmPush();
        if (shouldPush != true || _mainWindowViewModel.CurrentRepository != repository)
        {
            return shouldPush == false;
        }

        return await ExecutePushBatchAsync(
            branches,
            tags,
            GitPushMode.Regular,
            pushAll ? "SynchronizationPushingAllProgress" : "SynchronizationPushingBranchProgress",
            pushAll ? "SynchronizationPushAllSucceeded" : "SynchronizationPushBranchSucceeded",
            branch?.Name,
            refreshSnapshot: false,
            tagRemote: pushSnapshot.Remote);
    }

    private async Task<bool> ExecutePushBatchAsync(
        IEnumerable<BranchSynchronizationItem> branches,
        IEnumerable<TagSynchronizationItem> tags,
        GitPushMode mode,
        string progressKey,
        string successKey,
        string? itemName = null,
        bool refreshSnapshot = true,
        GitRemote? tagRemote = null)
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        GitRemote? remote = tagRemote ?? SelectedRemote;
        if (repository is null || remote is null)
        {
            return false;
        }

        IReadOnlyList<BranchSynchronizationItem> branchList = branches.ToList();
        IReadOnlyList<TagSynchronizationItem> tagList = tags.ToList();
        if (branchList.Count == 0 && tagList.Count == 0)
        {
            return true;
        }
        List<BranchPushOperation> branchOperations = [];
        foreach (BranchSynchronizationItem branch in branchList)
        {
            string targetRemoteName = branch.ConfiguredPushRemoteName;
            if (string.IsNullOrWhiteSpace(targetRemoteName))
            {
                ShowError(string.Format(
                    _localizationService.GetString("BranchPushRemoteUnavailable"),
                    branch.Name));
                return false;
            }

            bool untrackedBranchRequiresForce = branch.NeedsUpstream
                && branch.HasIncomingFromPushRemote;
            branchOperations.Add(new BranchPushOperation(
                branch,
                targetRemoteName,
                branch.RequiresForcePush || untrackedBranchRequiresForce));
        }

        IReadOnlyList<BranchPushOperation> branchesRequiringForce = branchOperations
            .Where(operation => operation.ForceWithLease)
            .ToList();
        if (branchesRequiringForce.Count > 0)
        {
            string branchNames = string.Join(", ", branchesRequiringForce.Select(operation => operation.Branch.Name));
            string remoteNames = string.Join(", ", branchesRequiringForce
                .Select(operation => operation.RemoteName)
                .Distinct(StringComparer.Ordinal));
            bool confirmed = await _dialogService.ConfirmAsync(
                _localizationService.GetString("ForcePushDialogTitle"),
                string.Format(
                    _localizationService.GetString("ForcePushDialogMessage"),
                    branchNames,
                    remoteNames),
                _localizationService.GetString("ForcePushDialogPrimaryButton"));
            if (!confirmed)
            {
                return false;
            }
        }

        if (_mainWindowViewModel.CurrentRepository != repository)
        {
            return false;
        }

        string progress = itemName is null
            ? _localizationService.GetString(progressKey)
            : string.Format(_localizationService.GetString(progressKey), itemName);
        List<(string RemoteName, GitPushReferenceUpdate Reference)> referenceDestinations =
            branchOperations
                .Select(operation => (
                    operation.RemoteName,
                    new GitPushReferenceUpdate(
                        GitPushReferenceKind.Branch,
                        operation.Branch.Name,
                        operation.ForceWithLease)))
                .ToList();
        referenceDestinations.AddRange(tagList.Select(tag => (
            remote.Name,
            new GitPushReferenceUpdate(GitPushReferenceKind.Tag, tag.Name))));

        IReadOnlyList<GitPushRequest> pushRequests = referenceDestinations
            .GroupBy(destination => destination.RemoteName, StringComparer.Ordinal)
            .Select(group => new GitPushRequest(
                group.Key,
                group.Select(destination => destination.Reference).ToList(),
                mode))
            .ToList();
        IReadOnlyList<string> destinationsUsed = pushRequests
            .Select(request => request.RemoteName)
            .ToList();
        string destinationText = string.Join(", ", destinationsUsed);
        string success = destinationsUsed.Count <= 1
            ? itemName is null
                ? string.Format(_localizationService.GetString(successKey), destinationText)
                : string.Format(_localizationService.GetString(successKey), itemName, destinationText)
            : string.Format(
                _localizationService.GetString(mode == GitPushMode.Atomic
                    ? "SynchronizationAtomicPushMultipleRemotesSucceeded"
                    : "SynchronizationPushMultipleRemotesSucceeded"),
                destinationText);

        return await RunRemoteOperationAsync(progress, async cancellationToken =>
        {
            List<string> outputs = [];
            foreach (GitPushRequest request in pushRequests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_mainWindowViewModel.CurrentRepository != repository)
                {
                    return null;
                }

                GitRemoteOperationResult result = await _gitService.Remotes.PushAsync(
                    repository,
                    request,
                    cancellationToken);
                if (!string.IsNullOrWhiteSpace(result.Output))
                {
                    outputs.Add(result.Output.Trim());
                }
            }

            return new GitRemoteOperationResult(
                string.Join(Environment.NewLine + Environment.NewLine, outputs));
        },
            success,
            remoteUrls: GetRemoteUrls(destinationsUsed, usePushUrl: true),
            refreshSnapshot: refreshSnapshot);
    }

    private sealed record BranchPushOperation(
        BranchSynchronizationItem Branch,
        string RemoteName,
        bool ForceWithLease);

    private async Task AddRemoteAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null)
        {
            ShowError(_localizationService.GetString("OpenRepositoryBeforeSynchronization"));
            return;
        }

        string? remoteName = await GetRemoteNameForNewRemoteAsync(Remotes);
        if (string.IsNullOrWhiteSpace(remoteName))
        {
            return;
        }

        string? remoteUrl = await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            string.Format(_localizationService.GetString("AddRemoteUrlDialogTitle"), remoteName),
            _localizationService.GetString("AddRemoteUrlDialogTextBoxHeader"),
            "",
            _localizationService.GetString("AddRemoteUrlDialogPrimaryButton"),
            _localizationService.GetString("TextInputDialogCancelButton"),
            _localizationService.GetString("RemoteUrlPlaceholder")));

        if (string.IsNullOrWhiteSpace(remoteUrl))
        {
            return;
        }

        await RunRemoteOperationAsync(
            string.Format(_localizationService.GetString("AddRemoteProgress"), remoteName),
            async cancellationToken => await _gitService.Remotes.AddRemoteAsync(repository, remoteName, remoteUrl, cancellationToken),
            string.Format(_localizationService.GetString("RemoteAdded"), remoteName));

        await RefreshSynchronizationLocalAsync();

        GitRemote? addedRemote = Remotes.FirstOrDefault(remote => string.Equals(remote.Name, remoteName, StringComparison.Ordinal));
        if (addedRemote is not null)
        {
            SelectedRemote = addedRemote;
            await CheckRemoteAccessAsync(repository, addedRemote.DisplayUrl);
        }
    }

    private async Task AddRemoteFromSelectorAsync()
    {
        GitRemote? previousRemote = SelectedRemote;
        await AddRemoteAsync();
        if (SelectedRemote is null && previousRemote is not null)
        {
            SelectedRemote = previousRemote;
        }

        SyncSelectedRemoteOption();
    }

    private async Task<string?> GetRemoteNameForNewRemoteAsync(IReadOnlyList<GitRemote> remotes)
    {
        if (remotes.Count == 0)
        {
            return "origin";
        }

        string defaultRemoteName = GetDefaultRemoteName(remotes);
        string? remoteName = await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            _localizationService.GetString("AddRemoteNameDialogTitle"),
            _localizationService.GetString("AddRemoteNameDialogTextBoxHeader"),
            defaultRemoteName,
            _localizationService.GetString("AddRemoteNameDialogPrimaryButton"),
            _localizationService.GetString("TextInputDialogCancelButton"),
            _localizationService.GetString("AddRemoteNameDialogPlaceholder")));

        if (string.IsNullOrWhiteSpace(remoteName))
        {
            return null;
        }

        if (!IsValidRemoteName(remoteName))
        {
            ShowError(_localizationService.GetString("RemoteNameInvalid"));
            return null;
        }

        if (remotes.Any(remote => string.Equals(remote.Name, remoteName, StringComparison.Ordinal)))
        {
            ShowError(string.Format(_localizationService.GetString("RemoteAlreadyExists"), remoteName));
            return null;
        }

        return remoteName;
    }

    private async Task EditRemoteUrlAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        GitRemote? remote = SelectedRemote;
        if (repository is null || remote is null)
        {
            return;
        }

        string currentUrl = remote.DisplayUrl;
        string? newUrl = await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            string.Format(_localizationService.GetString("EditRemoteUrlDialogTitle"), remote.Name),
            _localizationService.GetString("EditRemoteUrlDialogTextBoxHeader"),
            currentUrl,
            _localizationService.GetString("EditRemoteUrlDialogPrimaryButton"),
            _localizationService.GetString("TextInputDialogCancelButton"),
            _localizationService.GetString("RemoteUrlPlaceholder")));

        if (string.IsNullOrWhiteSpace(newUrl) || newUrl == currentUrl)
        {
            return;
        }

        await RunRemoteOperationAsync(
            string.Format(_localizationService.GetString("EditRemoteUrlProgress"), remote.Name),
            async cancellationToken => await _gitService.Remotes.SetRemoteUrlAsync(
                repository,
                remote,
                newUrl,
                cancellationToken),
            string.Format(_localizationService.GetString("RemoteUrlUpdated"), remote.Name));

        await RefreshSynchronizationLocalAsync();
        GitRemote? updatedRemote = Remotes.FirstOrDefault(item => item.Name == remote.Name);
        if (updatedRemote is not null)
        {
            await CheckRemoteAccessAsync(repository, updatedRemote.DisplayUrl);
        }
    }

    private Task CheckRemoteAccessAsync(RepositoryInfo repository, string url)
    {
        return RunGitOperationAsync(
            _localizationService.GetString("RemoteAccessCheckProgress"),
            cancellationToken => CheckRemoteAccessCoreAsync(repository, url, cancellationToken),
            canCancel: true);
    }

    private async Task CheckRemoteAccessCoreAsync(
        RepositoryInfo repository,
        string url,
        CancellationToken cancellationToken)
    {
        try
        {
            await _gitService.Remotes.CheckAccessAsync(repository, url, cancellationToken);
            ShowNotification(AppNotificationSeverity.Success, _localizationService.GetString("RemoteAccessCheckSucceeded"));
        }
        catch (GitRemoteOperationException exception)
        {
            ShowRemoteOperationError(
                [url],
                exception.Kind,
                _localizationService.GetString("RemoteAccessCheckFailed"),
                exception.Message,
                _localizationService.GetString("CredentialManagerFailed"),
                _localizationService.GetString("RemoteSshAccessAuthenticationFailed"),
                _localizationService.GetString("OpenSshSettingsButton"),
                () => _mainWindowViewModel.RequestNavigation(AppNavigationTarget.Settings));
        }
    }

    private async Task RemoveRemoteAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        GitRemote? remote = SelectedRemote;
        if (repository is null || remote is null)
        {
            return;
        }

        bool confirmed = await _dialogService.ConfirmAsync(
            string.Format(_localizationService.GetString("RemoveRemoteDialogTitle"), remote.Name),
            string.Format(_localizationService.GetString("RemoveRemoteDialogMessage"), remote.Name),
            _localizationService.GetString("RemoveRemoteDialogPrimaryButton"));
        if (!confirmed)
        {
            return;
        }

        await RunGitOperationAsync(
            string.Format(_localizationService.GetString("RemoveRemoteProgress"), remote.Name),
            async cancellationToken =>
            {
                try
                {
                    ClearNotification();
                    GitRemoteOperationResult result = await _gitService.Remotes.RemoveRemoteAsync(repository, remote, cancellationToken);
                    await RefreshCoreAsync(fetch: false, useKnownRemoteTagState: false, cancellationToken);
                    string successMessage = string.Format(_localizationService.GetString("RemoteRemoved"), remote.Name);
                    ShowNotification(AppNotificationSeverity.Success, successMessage, result.Output);
                }
                catch (Exception exception) when (IsExpectedGitException(exception))
                {
                    await RefreshCoreAsync(fetch: false, useKnownRemoteTagState: false, cancellationToken);
                    ShowGitError(exception);
                }
            },
            canCancel: true);
    }

    private async Task<bool> RunRemoteOperationAsync(
        string progressMessage,
        Func<CancellationToken, Task<GitRemoteOperationResult?>> operation,
        string successMessage,
        bool mayCreateConflicts = false,
        IReadOnlyList<string>? remoteUrls = null,
        bool refreshSnapshot = true)
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        bool succeeded = false;
        await RunGitOperationAsync(progressMessage, async cancellationToken =>
        {
            if (_mainWindowViewModel.CurrentRepository != repository)
            {
                return;
            }

            try
            {
                ClearNotification();
                GitRemoteOperationResult? result = await operation(cancellationToken);
                if (result is null || _mainWindowViewModel.CurrentRepository != repository
                    || (refreshSnapshot && !await RefreshSnapshotAsync(cancellationToken)))
                {
                    return;
                }
                ShowNotification(AppNotificationSeverity.Success, successMessage, result.Output);
                succeeded = true;
            }
            catch (Exception exception) when (IsExpectedGitException(exception))
            {
                if (_mainWindowViewModel.CurrentRepository != repository)
                {
                    return;
                }

                if (refreshSnapshot)
                {
                    await RefreshSnapshotAsync(cancellationToken);
                }
                if (mayCreateConflicts && exception is GitCommandException gitException
                    && await _mainWindowViewModel.TryShowConflictWarningAsync(repository, this, gitException))
                {
                    return;
                }

                ShowGitError(exception, remoteUrls ?? []);
            }
        }, canCancel: true, mayChangeWorkingTree: mayCreateConflicts);
        return succeeded;
    }

    private async Task RunGitOperationAsync(
        string progressMessage,
        Func<CancellationToken, Task> operation,
        bool canCancel,
        bool mayChangeWorkingTree = false)
    {
        await _gitService.ExecuteAsync(() => RunOnUiThreadAsync(async () =>
        {
            using CancellationTokenSource? cancellationTokenSource = canCancel
                ? new CancellationTokenSource()
                : null;
            _remoteOperationCancellationTokenSource = cancellationTokenSource;
            NotifyCancellationStateChanged();
            IsGitOperationRunning = true;
            ProgressMessage = progressMessage;
            try
            {
                await operation(cancellationTokenSource?.Token ?? CancellationToken.None);
            }
            catch (OperationCanceledException) when (cancellationTokenSource?.IsCancellationRequested == true)
            {
                ShowNotification(
                    AppNotificationSeverity.Informational,
                    _localizationService.GetString("SynchronizationOperationCanceled"));
            }
            catch (COMException exception)
            {
                Debug.WriteLine(exception);
                ShowError(_localizationService.GetString("GitRemoteCommandFailed"));
            }
            finally
            {
                _remoteOperationCancellationTokenSource = null;
                NotifyCancellationStateChanged();
                ProgressMessage = "";
                IsGitOperationRunning = false;
            }
        }), mayChangeWorkingTree);
    }

    private void CancelRemoteOperation()
    {
        _remoteOperationCancellationTokenSource?.Cancel();
        NotifyCancellationStateChanged();
    }

    private void NotifyCancellationStateChanged()
    {
        OnPropertyChanged(nameof(IsRemoteOperationCancelable));
        OnPropertyChanged(nameof(CanCancelRemoteOperation));
        CancelRemoteOperationCommand.NotifyCanExecuteChanged();
        PublishSynchronizationOperationState();
    }

    private void PublishSynchronizationOperationState()
    {
        PublishOperationState(
            IsGitOperationRunning,
            ProgressMessage,
            CanCancelRemoteOperation ? CancelRemoteOperationCommand : null);
    }

    private void ClearSynchronizationState()
    {
        Remotes = [];
        SelectedRemote = null;
        HasNoRemotes = false;
        ClearSnapshot();
    }

    private void ClearSnapshot()
    {
        Snapshot = null;
        _snapshotRepositoryPath = null;
        LocalBranches = [];
        Tags = [];
        IncomingBranches = [];
        LocalSubmoduleChanges = [];
        IncomingSubmoduleChanges = [];
        SubmodulesRequiringApplication = [];
        NotifySynchronizationStateChanged();
    }

    private Task RunOnUiThreadAsync(Func<Task> operation)
    {
        DispatcherQueue dispatcherQueue = _dispatcherQueue
            ?? throw new InvalidOperationException("SynchronizationViewModel has not been attached to a DispatcherQueue.");
        if (dispatcherQueue.HasThreadAccess)
        {
            return operation();
        }

        TaskCompletionSource completionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool enqueued = dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await operation();
                completionSource.SetResult();
            }
            catch (Exception exception)
            {
                completionSource.SetException(exception);
            }
        });

        if (!enqueued)
        {
            completionSource.SetException(new InvalidOperationException("The synchronization update could not be queued on the UI thread."));
        }

        return completionSource.Task;
    }

    private void NotifySynchronizationStateChanged()
    {
        OnPropertyChanged(nameof(IsSynchronized));
        OnPropertyChanged(nameof(HasSynchronizationContent));
        OnPropertyChanged(nameof(HasLocalChanges));
        OnPropertyChanged(nameof(HasBranchChanges));
        OnPropertyChanged(nameof(HasTagChanges));
        OnPropertyChanged(nameof(BranchChangesCount));
        OnPropertyChanged(nameof(TagChangesCount));
        OnPropertyChanged(nameof(HasLocalSubmoduleChanges));
        OnPropertyChanged(nameof(LocalSubmoduleChangesCount));
        OnPropertyChanged(nameof(HasRemoteChanges));
        OnPropertyChanged(nameof(HasIncomingSubmoduleChanges));
        OnPropertyChanged(nameof(IncomingSubmoduleChangesCount));
        OnPropertyChanged(nameof(HasSubmodulesRequiringApplication));
        OnPropertyChanged(nameof(SubmodulesRequiringApplicationCount));
        UpdateCommandStates();
    }

    private void UpdateCommandStates()
    {
        RefreshSynchronizationCommand.NotifyCanExecuteChanged();
        SynchronizeCommand.NotifyCanExecuteChanged();
        QuickSynchronizeCommand.NotifyCanExecuteChanged();
        PullCommand.NotifyCanExecuteChanged();
        SwitchAndPullCommand.NotifyCanExecuteChanged();
        PushCommand.NotifyCanExecuteChanged();
        AtomicPushCommand.NotifyCanExecuteChanged();
        PushAllBranchesCommand.NotifyCanExecuteChanged();
        PushAllTagsCommand.NotifyCanExecuteChanged();
        PushBranchCommand.NotifyCanExecuteChanged();
        PushTagCommand.NotifyCanExecuteChanged();
        CancelRemoteOperationCommand.NotifyCanExecuteChanged();
        AddRemoteCommand.NotifyCanExecuteChanged();
        EditRemoteUrlCommand.NotifyCanExecuteChanged();
        RemoveRemoteCommand.NotifyCanExecuteChanged();
        ApplySubmoduleCommand.NotifyCanExecuteChanged();
        ApplyAllSubmodulesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRunRemoteOperation));
        OnPropertyChanged(nameof(CanAddRemote));
        OnPropertyChanged(nameof(CanUseRemoteSelector));
        OnPropertyChanged(nameof(CanRemoveRemote));
        OnPropertyChanged(nameof(CanPull));
        OnPropertyChanged(nameof(CanPushBranches));
        OnPropertyChanged(nameof(CanPushTags));
        OnPropertyChanged(nameof(CanPushAllChanges));
    }

    private static bool IsExpectedGitException(Exception exception)
    {
        return exception is FileNotFoundException
            or DirectoryNotFoundException
            or GitRemoteOperationException
            or GitCommandException;
    }

    private void ShowGitError(Exception exception, IEnumerable<string>? remoteUrls = null)
    {
        string message = exception switch
        {
            FileNotFoundException => _localizationService.GetString("GitExecutableNotFound"),
            DirectoryNotFoundException => _localizationService.GetString("RepositoryFolderNotFound"),
            GitRemoteOperationException remoteException => GetRemoteOperationErrorMessage(remoteException),
            _ => _localizationService.GetString("GitRemoteCommandFailed")
        };
        string? details = exception is GitCommandException ? exception.Message : null;
        if (exception is GitRemoteOperationException operationException && details is not null)
        {
            ShowRemoteOperationError(
                remoteUrls ?? [],
                operationException.Kind,
                message,
                details,
                _localizationService.GetString("CredentialManagerFailed"),
                _localizationService.GetString("RemoteSshAccessAuthenticationFailed"),
                _localizationService.GetString("OpenSshSettingsButton"),
                () => _mainWindowViewModel.RequestNavigation(AppNavigationTarget.Settings));
            return;
        }

        ShowError(message, details);
    }

    private IReadOnlyList<string> GetRemoteUrls(
        IEnumerable<string> remoteNames,
        bool usePushUrl)
    {
        HashSet<string> names = remoteNames
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.Ordinal);
        return Remotes
            .Where(remote => names.Contains(remote.Name))
            .Select(remote => usePushUrl && !string.IsNullOrWhiteSpace(remote.PushUrl)
                ? remote.PushUrl
                : remote.DisplayUrl)
            .Where(static url => !string.IsNullOrWhiteSpace(url))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string GetRemoteOperationErrorMessage(GitRemoteOperationException exception)
    {
        return exception.Kind switch
        {
            GitRemoteOperationErrorKind.HostKeyVerification =>
                exception.ExecutionMachineName is null
                    ? _localizationService.GetString("RemoteHostKeyVerificationFailed")
                    : string.Format(
                        _localizationService.GetString("RemoteExecutionHostKeyVerificationFailed"),
                        exception.ExecutionMachineName),
            GitRemoteOperationErrorKind.Authentication => _localizationService.GetString("RemoteAuthenticationFailed"),
            GitRemoteOperationErrorKind.CredentialManager => _localizationService.GetString("CredentialManagerFailed"),
            GitRemoteOperationErrorKind.Conflict => _localizationService.GetString("RemoteOperationConflicts"),
            GitRemoteOperationErrorKind.NonFastForward => _localizationService.GetString("RemoteOperationNonFastForward"),
            GitRemoteOperationErrorKind.AtomicNotSupported =>
                _localizationService.GetString("RemoteAtomicPushNotSupported"),
            _ => _localizationService.GetString("GitRemoteCommandFailed")
        };
    }

    private void ShowError(string message)
    {
        ShowNotification(AppNotificationSeverity.Error, message);
    }

    private void ShowError(string message, string? details)
    {
        ShowNotification(AppNotificationSeverity.Error, message, details);
    }

    private void UpdateRemoteOptions()
    {
        List<RemoteSelectionItem> options =
        [
            RemoteSelectionItem.CreateAddNew(_localizationService.GetString("AddRemoteSelectionItemText"))
        ];
        options.AddRange(Remotes.Select(RemoteSelectionItem.CreateRemote));
        RemoteOptions = options;
        SyncSelectedRemoteOption();
    }

    private void SyncSelectedRemoteOption()
    {
        RemoteSelectionItem? selectedOption = SelectedRemote is null
            ? null
            : RemoteOptions.FirstOrDefault(option => option.Remote?.Name == SelectedRemote.Name);

        _isUpdatingRemoteSelection = true;
        SelectedRemoteOption = selectedOption;
        _isUpdatingRemoteSelection = false;
    }

    private static string GetDefaultRemoteName(IReadOnlyList<GitRemote> remotes)
    {
        if (remotes.All(remote => !string.Equals(remote.Name, "origin", StringComparison.Ordinal)))
        {
            return "origin";
        }

        if (remotes.All(remote => !string.Equals(remote.Name, "upstream", StringComparison.Ordinal)))
        {
            return "upstream";
        }

        int index = remotes.Count + 1;
        string name;
        do
        {
            name = $"remote-{index++}";
        }
        while (remotes.Any(remote => string.Equals(remote.Name, name, StringComparison.Ordinal)));

        return name;
    }

    private static bool IsValidRemoteName(string remoteName)
    {
        return !string.IsNullOrWhiteSpace(remoteName)
            && !remoteName.StartsWith("-", StringComparison.Ordinal)
            && !remoteName.Any(char.IsWhiteSpace)
            && !remoteName.Contains("..", StringComparison.Ordinal)
            && !remoteName.Contains("@{", StringComparison.Ordinal)
            && remoteName.IndexOfAny(['~', '^', ':', '?', '*', '[', '\\']) < 0;
    }
}

public sealed class RemoteSelectionItem
{
    private RemoteSelectionItem(GitRemote? remote, string name, bool isAddNew)
    {
        Remote = remote;
        Name = name;
        IsAddNew = isAddNew;
    }

    public GitRemote? Remote { get; }

    public string Name { get; }

    public bool IsAddNew { get; }

    public static RemoteSelectionItem CreateAddNew(string text)
    {
        return new RemoteSelectionItem(null, text, true);
    }

    public static RemoteSelectionItem CreateRemote(GitRemote remote)
    {
        return new RemoteSelectionItem(remote, remote.Name, false);
    }
}
