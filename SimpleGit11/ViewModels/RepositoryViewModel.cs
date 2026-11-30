using SimpleGit11.Extensions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Newtonsoft.Json.Linq;
using SimpleGit11.Messages;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;
using SimpleGit11.Services.Execution;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SimpleGit11.ViewModels;

public sealed partial class RepositoryViewModel : AppNotificationViewModelBase
{
    private readonly IStoragePickerService _storagePickerService;
    private readonly IRecentRepositoriesService _recentRepositoriesService;
    private readonly IGitService _gitService;
    private readonly ILocalizationService _localizationService;
    private readonly IClipboardService _clipboardService;
    private readonly IFileExplorerService _fileExplorerService;
    private readonly IApplicationInstanceLauncher _applicationInstanceLauncher;
    private readonly IDialogService _dialogService;
    private readonly MainWindowViewModel _mainWindowViewModel;
    private readonly IAsyncCommandExecutor _asyncCommandExecutor;
    private readonly IExecutionContextService _executionContextService;
    private readonly IExecutionRepositoryDiscoveryService _executionRepositoryDiscoveryService;
    private readonly List<FoundRepositoryViewItem> _foundRepositoryItems = [];
    private IReadOnlyList<GitRemote> _remotes = [];
    private CancellationTokenSource? _remoteOperationCancellationTokenSource;

    public RepositoryViewModel(
        IStoragePickerService storagePickerService,
        IRecentRepositoriesService recentRepositoriesService,
        IGitService gitService,
        ILocalizationService localizationService,
        IClipboardService clipboardService,
        IFileExplorerService fileExplorerService,
        IDialogService dialogService,
        MainWindowViewModel mainWindowViewModel,
        IMessenger messenger,
        IAsyncCommandExecutor asyncCommandExecutor,
        IExecutionContextService executionContextService,
        IExecutionRepositoryDiscoveryService executionRepositoryDiscoveryService,
        IApplicationInstanceLauncher applicationInstanceLauncher)
        : base(messenger)
    {
        _storagePickerService = storagePickerService;
        _recentRepositoriesService = recentRepositoriesService;
        _gitService = gitService;
        _localizationService = localizationService;
        _clipboardService = clipboardService;
        _fileExplorerService = fileExplorerService;
        _dialogService = dialogService;
        _mainWindowViewModel = mainWindowViewModel;
        _asyncCommandExecutor = asyncCommandExecutor
            ?? throw new ArgumentNullException(nameof(asyncCommandExecutor));
        _executionContextService = executionContextService;
        _executionRepositoryDiscoveryService = executionRepositoryDiscoveryService;
        _applicationInstanceLauncher = applicationInstanceLauncher
            ?? throw new ArgumentNullException(nameof(applicationInstanceLauncher));
        _executionContextService.CurrentChanged += OnExecutionContextChanged;
        RepositoryName = _localizationService.GetString("NoRepositoryOpen");
        RepositoryPath = "";
        CurrentBranch = _localizationService.GetString("NoBranch");
        ProgressMessage = "";
        CurrentUser = "";
        CurrentEmail = "";
        RepositoryState = "";
        LastCommitSummary = "";
        LastCommitDetails = "";
        TrackingSummary = "";
        TrackingUrl = "";
        TrackingRemoteName = "";
        PushSummary = "";
        PushUrl = "";
        CloneRepositoryUrl = "";
        CloneSubmodulesRecursively = true;
        FoundRepositoryFilterText = "";
        RepositorySearchStartPath = _gitService.RepositorySearch.LoadStartPath();
        ResetRepositoryDetails();

        LoadPersistedFoundRepositories();
    }

    private bool CanRunWhenIdle()
    {
        return !IsGitOperationRunning;
    }

    private bool CanRunWithOpenRepository()
    {
        return IsRepositoryOpen && !IsGitOperationRunning;
    }

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnOpenRepositoryAsync() => _asyncCommandExecutor.ExecuteAsync(OpenRepositoryAsync);

    [RelayCommand(CanExecute = nameof(CanOpenRepositoryInNewWindow), FlowExceptionsToTaskScheduler = true)]
    private Task OnOpenRepositoryInNewWindowAsync() =>
        _asyncCommandExecutor.ExecuteAsync(OpenRepositoryInNewWindowAsync);

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnCreateRepositoryAsync() => _asyncCommandExecutor.ExecuteAsync(CreateRepositoryAsync);

    [RelayCommand(CanExecute = nameof(CanCloneRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnCloneRepositoryAsync() => _asyncCommandExecutor.ExecuteAsync(CloneRepositoryAsync);

    [RelayCommand(CanExecute = nameof(CanCancelRemoteOperation))]
    private void OnCancelRemoteOperation() => CancelRemoteOperation();

    [RelayCommand(CanExecute = nameof(CanRunGitOperation), FlowExceptionsToTaskScheduler = true)]
    private Task OnAddRemoteAsync() => _asyncCommandExecutor.ExecuteAsync(AddRemoteAsync);

    [RelayCommand(CanExecute = nameof(CanRunGitOperation), FlowExceptionsToTaskScheduler = true)]
    private Task OnRenameRemoteAsync(RemoteViewItem? item) =>
        _asyncCommandExecutor.ExecuteAsync(() => RenameRemoteAsync(item));

    [RelayCommand(CanExecute = nameof(CanRunGitOperation), FlowExceptionsToTaskScheduler = true)]
    private Task OnEditRemoteUrlAsync(RemoteViewItem? item) => 
        _asyncCommandExecutor.ExecuteAsync(() => EditRemoteUrlAsync(item));

    [RelayCommand(CanExecute = nameof(CanRunGitOperation), FlowExceptionsToTaskScheduler = true)]
    private Task OnCheckRemoteAccessAsync(RemoteViewItem? item) =>
        _asyncCommandExecutor.ExecuteAsync(() => CheckRemoteAccessAsync(item));

    [RelayCommand(CanExecute = nameof(CanRemoveTrackingRemote), FlowExceptionsToTaskScheduler = true)]
    private Task OnRemoveRemoteAsync(RemoteViewItem? item) => 
        _asyncCommandExecutor.ExecuteAsync(() => RemoveRemoteAsync(item));

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnRefreshRepositoryAsync() =>
        _asyncCommandExecutor.ExecuteAsync(RefreshCurrentRepositoryAsync);

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnBrowseRepositorySearchStartPathAsync() =>
        _asyncCommandExecutor.ExecuteAsync(BrowseRepositorySearchStartPathAsync);

    [RelayCommand(CanExecute = nameof(CanSearchRepositories), FlowExceptionsToTaskScheduler = true)]
    private Task OnSearchRepositoriesAsync() => _asyncCommandExecutor.ExecuteAsync(SearchRepositoriesAsync);

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnOpenFoundRepositoryAsync(RepositoryInfo? repository) =>
        _asyncCommandExecutor.ExecuteAsync(() => OpenFoundRepositoryAsync(repository));

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnOpenRecentRepositoryAsync(RepositoryInfo? repository) =>
        _asyncCommandExecutor.ExecuteAsync(() => OpenRecentRepositoryAsync(repository));

    [RelayCommand(CanExecute = nameof(CanOpenRepositoryInNewWindow), FlowExceptionsToTaskScheduler = true)]
    private Task OnOpenRecentRepositoryInNewWindowAsync(RepositoryInfo? repository) =>
        _asyncCommandExecutor.ExecuteAsync(() => OpenRecentRepositoryInNewWindowAsync(repository));

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnCreateWorktreeAsync() => _asyncCommandExecutor.ExecuteAsync(CreateWorktreeAsync);

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnOpenWorktreeAsync(WorktreeViewItem? item) =>
        _asyncCommandExecutor.ExecuteAsync(() => OpenWorktreeAsync(item));

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnMoveWorktreeAsync(WorktreeViewItem? item) =>
        _asyncCommandExecutor.ExecuteAsync(() => MoveWorktreeAsync(item));

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnRemoveWorktreeAsync(WorktreeViewItem? item) =>
        _asyncCommandExecutor.ExecuteAsync(() => RemoveWorktreeAsync(item));

    [RelayCommand(CanExecute = nameof(CanRunWhenIdle), FlowExceptionsToTaskScheduler = true)]
    private Task OnToggleWorktreeLockAsync(WorktreeViewItem? item) =>
        _asyncCommandExecutor.ExecuteAsync(() => ToggleWorktreeLockAsync(item));

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnPruneWorktreesAsync() => _asyncCommandExecutor.ExecuteAsync(PruneWorktreesAsync);

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnRepairWorktreesAsync() => _asyncCommandExecutor.ExecuteAsync(RepairWorktreesAsync);

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnAddSubmoduleAsync() => _asyncCommandExecutor.ExecuteAsync(AddSubmoduleAsync);

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnInitializeAllSubmodulesAsync() =>
        _asyncCommandExecutor.ExecuteAsync(InitializeAllSubmodulesAsync);

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnCheckoutAllSubmodulesAsync() =>
        _asyncCommandExecutor.ExecuteAsync(CheckoutAllSubmodulesAsync);

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnUpdateAllSubmodulesAsync() =>
        _asyncCommandExecutor.ExecuteAsync(UpdateAllSubmodulesAsync);

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnSyncAllSubmodulesAsync() =>
        _asyncCommandExecutor.ExecuteAsync(SyncAllSubmodulesAsync);

    [RelayCommand(CanExecute = nameof(CanRunWithOpenRepository), FlowExceptionsToTaskScheduler = true)]
    private Task OnArchiveAsync() => _asyncCommandExecutor.ExecuteAsync(ArchiveAsync);

    [RelayCommand(CanExecute = nameof(CanCloseRepository))]
    private void OnCloseRepository()
    {
        CloseRepository();
    }

    private bool CanCloseRepository()
    {
        return IsRepositoryOpen && !IsGitOperationRunning;
    }

    [RelayCommand(CanExecute = nameof(CanCopyRepositoryPath))]
    private void OnCopyRepositoryPath()
    {
        _clipboardService.SetText(RepositoryPath);
    }

    private bool CanCopyRepositoryPath()
    {
        return !string.IsNullOrWhiteSpace(RepositoryPath);
    }

    [RelayCommand(CanExecute = nameof(CanOpenCurrentRepositoryFolder), FlowExceptionsToTaskScheduler = true)]
    private Task OnOpenCurrentRepositoryFolderAsync() => _asyncCommandExecutor.ExecuteAsync(async () =>
    {
        if (_mainWindowViewModel.CurrentRepository is not { } repository || !CanOpenLocalFolders) { return; }
        try
        {
            _fileExplorerService.OpenFolder(repository.Path);
        }
        catch (Exception exception) when (exception is Win32Exception or DirectoryNotFoundException)
        {
            await _dialogService.ShowMessageAsync(
                _localizationService.GetString("CurrentRepositoryFolderOpenFailed"),
                exception.Message,
                _localizationService.GetString("CloseButtonText"));
        }
    });

    private bool CanOpenCurrentRepositoryFolder() => IsRepositoryOpen && CanOpenLocalFolders;

    [RelayCommand]
    private void OnCopyText(string? text)
    {
        if (text is not null)
        {
            _clipboardService.SetText(text);
        }
    }

    public ObservableCollection<RepositoryInfo> FoundRepositories { get; } = [];

    public ObservableCollection<FoundRepositoryViewItem> FilteredFoundRepositories { get; } = [];

    public ObservableCollection<WorktreeViewItem> Worktrees { get; } = [];

    public ObservableCollection<SubmoduleViewItem> Submodules { get; } = [];

    public ObservableCollection<RemoteViewItem> RemoteViewItems { get; } = [];


    [ObservableProperty]
    public partial string RepositoryName { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepositoryPathDisplayText))]
    [NotifyCanExecuteChangedFor(nameof(CopyRepositoryPathCommand))]
    public partial string RepositoryPath { get; private set; }

    public string RepositoryPathDisplayText => string.IsNullOrWhiteSpace(RepositoryPath)
        ? _localizationService.GetString("RepositoryPathUnavailable")
        : RepositoryPath;

    [ObservableProperty]
    public partial string CurrentBranch { get; private set; }

    [ObservableProperty]
    public partial string ProgressMessage { get; private set; }

    [ObservableProperty]
    public partial string CurrentUser { get; set; }

    [ObservableProperty]
    public partial string CurrentEmail { get; set; }

    [ObservableProperty]
    public partial string RepositoryState { get; private set; }

    [ObservableProperty]
    public partial string LastCommitSummary { get; private set; }

    [ObservableProperty]
    public partial string LastCommitDetails { get; private set; }

    [ObservableProperty]
    public partial string TrackingSummary { get; private set; }

    [ObservableProperty]
    public partial string TrackingUrl { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemoveTrackingRemote))]
    [NotifyCanExecuteChangedFor(nameof(RemoveRemoteCommand))]
    public partial string TrackingRemoteName { get; private set; }

    [ObservableProperty]
    public partial string PushSummary { get; private set; }

    [ObservableProperty]
    public partial string PushUrl { get; private set; }

    [ObservableProperty]
    public partial bool HasPushTarget { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloneRepository))]
    [NotifyCanExecuteChangedFor(nameof(CloneRepositoryCommand))]
    public partial string CloneRepositoryUrl { get; set; }

    [ObservableProperty]
    public partial bool CloneSubmodulesRecursively { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSearchRepositories))]
    [NotifyCanExecuteChangedFor(nameof(SearchRepositoriesCommand))]
    public partial string RepositorySearchStartPath { get; set; }

    [ObservableProperty]
    public partial string FoundRepositoryFilterText { get; set; }

    [ObservableProperty]
    public partial WorktreeViewItem? CurrentWorktreeItem { get; private set; }

    [ObservableProperty]
    public partial RemoteViewItem? CurrentRemoteItem { get; private set; }

    [ObservableProperty]
    public partial int StagedCount { get; private set; }

    [ObservableProperty]
    public partial int UnstagedCount { get; private set; }

    [ObservableProperty]
    public partial int ConflictCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OperationProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(CanCloneRepository))]
    [NotifyPropertyChangedFor(nameof(CanSearchRepositories))]
    [NotifyPropertyChangedFor(nameof(HasNoFoundRepositories))]
    [NotifyPropertyChangedFor(nameof(HasNoFilteredFoundRepositories))]
    public partial bool IsGitOperationRunning { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFoundRepositoryCommand))]
    public partial RepositoryInfo? SelectedFoundRepository { get; set; }

    partial void OnProgressMessageChanged(string value)
    {
        PublishRepositoryOperationState();
    }

    partial void OnRepositorySearchStartPathChanged(string value)
    {
        _gitService.RepositorySearch.SaveStartPath(value);
    }

    partial void OnFoundRepositoryFilterTextChanged(string value)
    {
        ApplyFoundRepositoryFilter();
    }

    partial void OnIsGitOperationRunningChanged(bool value)
    {
        UpdateCommandStates();
        PublishRepositoryOperationState();
    }

    public bool IsRepositoryOpen => _mainWindowViewModel.CurrentRepository is not null;

    public bool CanRunGitOperation => IsRepositoryOpen && !IsGitOperationRunning;

    public bool CanRemoveTrackingRemote => IsRepositoryOpen
        && !IsGitOperationRunning
        && !string.IsNullOrWhiteSpace(TrackingRemoteName);

    public bool CanCloneRepository => !IsGitOperationRunning && !string.IsNullOrWhiteSpace(CloneRepositoryUrl);

    public bool CanCancelRemoteOperation => _remoteOperationCancellationTokenSource is
    {
        IsCancellationRequested: false
    };

    public bool CanSearchRepositories => !IsGitOperationRunning && !string.IsNullOrWhiteSpace(RepositorySearchStartPath);

    public bool HasNoFoundRepositories => !IsGitOperationRunning && FoundRepositories.Count == 0;

    public bool HasNoFilteredFoundRepositories => !IsGitOperationRunning
        && FoundRepositories.Count > 0
        && FilteredFoundRepositories.Count == 0;

    public bool HasNoWorktrees => IsRepositoryOpen && Worktrees.Count == 0;
    public bool HasNoRemotes => IsRepositoryOpen && RemoteViewItems.Count == 0;
    public bool HasSubmodules => Submodules.Count > 0;

    public Visibility OperationProgressVisibility => IsGitOperationRunning ? Visibility.Visible : Visibility.Collapsed;

    private void PublishRepositoryOperationState()
    {
        PublishOperationState(
            IsGitOperationRunning,
            ProgressMessage,
            CanCancelRemoteOperation ? CancelRemoteOperationCommand : null);
    }

    private async Task OpenRepositoryAsync()
    {
        ClearResultMessages();

        string? selectedPath = _executionContextService.Current.IsLocal
            ? await _storagePickerService.PickFolderAsync()
            : await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
                _localizationService.GetString("OpenRemoteRepositoryDialogTitle"),
                _localizationService.GetString("RemoteRepositoryPathHeader"),
                "",
                _localizationService.GetString("OpenRemoteRepositoryButton"),
                _localizationService.GetString("ConfirmationDialogCancelButton"),
                _executionContextService.Current.Runtime.Paths.Style == RepositoryPathStyle.Windows
                    ? @"C:\Source\Repository"
                    : "/srv/repository"));
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        RepositoryInfo? repository = await DiscoverSelectedRepositoryAsync(selectedPath);
        if (repository is null)
        {
            return;
        }

        await OpenRepositoryAsync(repository);
    }

    private async Task OpenRepositoryInNewWindowAsync()
    {
        ClearResultMessages();

        string? selectedPath = await _storagePickerService.PickFolderAsync();
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        RepositoryInfo? repository = await DiscoverSelectedRepositoryAsync(selectedPath);
        if (repository is null)
        {
            return;
        }

        _applicationInstanceLauncher.OpenRepository(repository.Path);
    }

    private async Task<RepositoryInfo?> DiscoverSelectedRepositoryAsync(string selectedPath)
    {
        try
        {
            RepositoryInfo? repository =
                await _executionRepositoryDiscoveryService.TryOpenRepositoryAsync(selectedPath);
            if (repository is null)
            {
                ShowError(_localizationService.GetString("SelectedFolderNotGitRepository"));
            }

            return repository;
        }
        catch (FileNotFoundException)
        {
            ShowError(_localizationService.GetString("GitExecutableNotFound"));
            return null;
        }
    }

    private async Task CreateRepositoryAsync()
    {
        ClearResultMessages();

        string? selectedPath = _executionContextService.Current.IsLocal
            ? await _storagePickerService.PickFolderAsync()
            : await ShowRemotePathDialogAsync(
                "CreateRemoteRepositoryDialogTitle",
                "CreateRemoteRepositoryButton");
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        await RunGitOperationAsync(_localizationService.GetString("CreatingRepositoryProgress"), async () =>
        {
            try
            {
                RepositoryInfo repository = await _gitService.RepositoryOperations.CreateAsync(selectedPath);
                await OpenRepositoryAsync(repository);
                ShowSuccess(string.Format(_localizationService.GetString("RepositoryCreated"), repository.Name));
            }
            catch (FileNotFoundException)
            {
                ShowError(_localizationService.GetString("GitExecutableNotFound"));
            }
            catch (DirectoryNotFoundException)
            {
                ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
            }
            catch (GitCommandException exception)
            {
                ShowError(_localizationService.GetString("GitInitCommandFailed"), exception.Message);
            }
        });
    }

    private async Task ArchiveAsync()
    {
        ClearResultMessages();

        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null)
        {
            ShowError(_localizationService.GetString("OpenRepositoryBeforeArchive"));
            return;
        }

        GitArchiveDialogResult? dialogResult = await _dialogService.ShowArchiveDialogAsync(repository);
        if (dialogResult is null)
        {
            return;
        }

        string archiveName = CreateArchiveName(repository, dialogResult.StartPoint);
        string? outputPath;
        try
        {
            outputPath = await _storagePickerService.PickArchiveFileAsync(
                archiveName,
                dialogResult.Format);
        }
        catch (Exception exception)
        {
            ShowError(_localizationService.GetString("ArchiveFileSelectionFailed"), exception.Message);
            return;
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        GitArchiveRequest request = new(
            dialogResult.ResolvedCommitHash,
            outputPath,
            dialogResult.Format,
            dialogResult.IncludeRootDirectory ? archiveName : "");

        await RunGitOperationAsync(_localizationService.GetString("CreatingArchiveProgress"), async () =>
        {
            try
            {
                await _gitService.Archive.CreateAsync(repository, request, System.Threading.CancellationToken.None);
                ShowSuccess(_localizationService.GetString("ArchiveCreated"), outputPath);
            }
            catch (FileNotFoundException)
            {
                ShowError(_localizationService.GetString("GitExecutableNotFound"));
            }
            catch (DirectoryNotFoundException exception)
            {
                ShowError(_localizationService.GetString("ArchiveFileWriteFailed"), exception.Message);
            }
            catch (GitCommandException exception)
            {
                ShowError(_localizationService.GetString("GitArchiveCommandFailed"), exception.Message);
            }
            catch (IOException exception)
            {
                ShowError(_localizationService.GetString("ArchiveFileWriteFailed"), exception.Message);
            }
            catch (UnauthorizedAccessException exception)
            {
                ShowError(_localizationService.GetString("ArchiveFileWriteFailed"), exception.Message);
            }
            catch (ArgumentException exception)
            {
                ShowError(_localizationService.GetString("ArchiveFileWriteFailed"), exception.Message);
            }
        });
    }

    private async Task CloneRepositoryAsync()
    {
        ClearResultMessages();

        string remoteUrl = CloneRepositoryUrl.Trim();
        if (string.IsNullOrWhiteSpace(remoteUrl))
        {
            return;
        }

        string? selectedPath = _executionContextService.Current.IsLocal
            ? await _storagePickerService.PickFolderAsync()
            : await ShowRemotePathDialogAsync(
                "CloneRemoteRepositoryDialogTitle",
                "CloneRemoteRepositoryButton");
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        await RunGitOperationAsync(
            _localizationService.GetString("CloningRepositoryProgress"),
            async cancellationToken =>
            {
                try
                {
                    RepositoryInfo repository = await _gitService.RepositoryOperations.CloneAsync(
                        selectedPath,
                        remoteUrl,
                        CloneSubmodulesRecursively,
                        cancellationToken);
                    await OpenRepositoryAsync(repository);
                    CloneRepositoryUrl = "";
                    ShowSuccess(string.Format(_localizationService.GetString("RepositoryCloned"), repository.Name));
                }
                catch (FileNotFoundException)
                {
                    ShowError(_localizationService.GetString("GitExecutableNotFound"));
                }
                catch (DirectoryNotFoundException)
                {
                    ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
                }
                catch (GitCommandException exception)
                {
                    ShowRemoteOperationError(
                        [remoteUrl],
                        GitRemoteOperationErrorClassifier.Classify(exception.Message),
                        _localizationService.GetString("GitCloneCommandFailed"),
                        exception.Message,
                        _localizationService.GetString("CredentialManagerFailed"),
                        _localizationService.GetString("RemoteSshAccessAuthenticationFailed"),
                        _localizationService.GetString("OpenSshSettingsButton"),
                        () => _mainWindowViewModel.RequestNavigation(AppNavigationTarget.Settings));
                }
            },
            canCancel: true);
    }

    private async Task AddRemoteAsync()
    {
        ClearResultMessages();

        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null)
        {
            return;
        }

        string? remoteName = await GetRemoteNameForNewRemoteAsync(_remotes);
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

        await RunGitOperationAsync(
            string.Format(_localizationService.GetString("AddRemoteProgress"), remoteName),
            async cancellationToken =>
            {
                try
                {
                    await _gitService.Remotes.AddRemoteAsync(
                        repository,
                        remoteName,
                        remoteUrl,
                        cancellationToken);
                    await LoadRemoteDetailsAsync(repository);
                    await CheckRemoteAccessCoreAsync(repository, remoteUrl, cancellationToken);
                }
                catch (FileNotFoundException)
                {
                    ShowError(_localizationService.GetString("GitExecutableNotFound"));
                }
                catch (DirectoryNotFoundException)
                {
                    ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
                }
                catch (GitCommandException exception)
                {
                    ShowError(_localizationService.GetString("GitRemoteCommandFailed"), exception.Message);
                }
            },
            canCancel: true);
    }

    private void SelectRemote(object? parameter)
    {
        if (parameter is not RemoteViewItem remoteItem)
            return;
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null)
            return;

        _mainWindowViewModel.SelectRemote(remoteItem.Name);
        UpdateCommandStates();
        if (!IsGitOperationRunning)
        {
            _ = LoadRemoteDetailsAsync(repository);
        }
    }

    private async Task RenameRemoteAsync(object? parameter)
    {
        if (parameter is not RemoteViewItem remoteItem)
            return;

        ClearResultMessages();
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        GitRemote remote = remoteItem.Remote;
        if (repository is null)
        {
            return;
        }

        string currentName = remote.Name;
        string? newName = await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            string.Format(_localizationService.GetString("RenameRemoteDialogTitle"), currentName),
            _localizationService.GetString("RenameRemoteDialogTextBoxHeader"),
            currentName,
            _localizationService.GetString("RenameRemoteDialogPrimaryButton"),
            _localizationService.GetString("TextInputDialogCancelButton"),
            _localizationService.GetString("RemoteNamePlaceholder")));

        if (string.IsNullOrWhiteSpace(newName) || newName == currentName)
        {
            return;
        }

        await RunGitOperationAsync(string.Format(_localizationService.GetString("RenameRemoteProgress"), currentName, newName), async () =>
        {
            try
            {
                GitRemoteOperationResult result = await _gitService.Remotes.RenameRemoteAsync(repository, remote, newName);
                _mainWindowViewModel?.SelectRemote(newName);
                await LoadRemoteDetailsAsync(repository);
                string successMessage = string.Format(_localizationService.GetString("RemoteNameUpdated"), currentName);
                ShowSuccess(successMessage, result.Output);
            }
            catch (FileNotFoundException)
            {
                ShowError(_localizationService.GetString("GitExecutableNotFound"));
            }
            catch (DirectoryNotFoundException)
            {
                ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
            }
            catch (GitCommandException exception)
            {
                ShowError(_localizationService.GetString("GitRemoteCommandFailed"), exception.Message);
            }
        });
    }

    private async Task EditRemoteUrlAsync(object? parameter)
    {
        if (parameter is not RemoteViewItem remoteItem)
            return;

        ClearResultMessages();
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        GitRemote remote = remoteItem.Remote;
        if (repository is null)
        {
            return;
        }

        string currentName = remote.DisplayUrl;
        string? newUrl = await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            string.Format(_localizationService.GetString("EditRemoteUrlDialogTitle"), remote.Name),
            _localizationService.GetString("EditRemoteUrlDialogTextBoxHeader"),
            currentName,
            _localizationService.GetString("EditRemoteUrlDialogPrimaryButton"),
            _localizationService.GetString("TextInputDialogCancelButton"),
            _localizationService.GetString("RemoteUrlPlaceholder")));

        if (string.IsNullOrWhiteSpace(newUrl) || newUrl == currentName)
        {
            return;
        }

        await RunGitOperationAsync(
            string.Format(_localizationService.GetString("EditRemoteUrlProgress"), remote.Name),
            async cancellationToken =>
            {
                try
                {
                    await _gitService.Remotes.SetRemoteUrlAsync(
                        repository,
                        remote,
                        newUrl,
                        cancellationToken);
                    await LoadRemoteDetailsAsync(repository);
                    await CheckRemoteAccessCoreAsync(repository, newUrl, cancellationToken);
                }
                catch (FileNotFoundException)
                {
                    ShowError(_localizationService.GetString("GitExecutableNotFound"));
                }
                catch (DirectoryNotFoundException)
                {
                    ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
                }
                catch (GitCommandException exception)
                {
                    ShowError(_localizationService.GetString("GitRemoteCommandFailed"), exception.Message);
                }
            },
            canCancel: true);
    }

    private async Task RemoveRemoteAsync(object? parameter)
    {
        if (parameter is not RemoteViewItem remoteItem)
            return;
        
        ClearResultMessages();
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        GitRemote remote = remoteItem.Remote;
        if (repository is null)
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

        await RunGitOperationAsync(string.Format(_localizationService.GetString("RemoveRemoteProgress"), remote.Name), async () =>
        {
            try
            {
                GitRemoteOperationResult result = await _gitService.Remotes.RemoveRemoteAsync(repository, remote);
                await LoadRemoteDetailsAsync(repository);
                string successMessage = string.Format(_localizationService.GetString("RemoteRemoved"), remote.Name);
                ShowSuccess(successMessage, result.Output);
            }
            catch (FileNotFoundException)
            {
                ShowError(_localizationService.GetString("GitExecutableNotFound"));
            }
            catch (DirectoryNotFoundException)
            {
                ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
            }
            catch (GitCommandException exception)
            {
                ShowError(_localizationService.GetString("GitRemoteCommandFailed"), exception.Message);
            }
        });
    }

    private async Task BrowseRepositorySearchStartPathAsync()
    {
        string? selectedPath = _executionContextService.Current.IsLocal
            ? await _storagePickerService.PickFolderAsync()
            : await ShowRemotePathDialogAsync(
                "SearchRemoteRepositoriesDialogTitle",
                "SearchRemoteRepositoriesButton");
        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            RepositorySearchStartPath = selectedPath;
            _ = SearchRepositoriesAsync();
        }
    }

    private async Task SearchRepositoriesAsync()
    {
        ClearResultMessages();

        string startPath = RepositorySearchStartPath.Trim();
        if (string.IsNullOrWhiteSpace(startPath))
        {
            return;
        }

        IsGitOperationRunning = true;
        ProgressMessage = _localizationService.GetString("SearchingRepositoriesProgress");
        try
        {
            IReadOnlyList<RepositoryInfo> repositories = await _gitService.RepositorySearch.SearchAsync(startPath);
            ReplaceFoundRepositories(repositories);
            _gitService.RepositorySearch.SaveFoundRepositories(repositories);
        }
        catch (DirectoryNotFoundException)
        {
            ShowError(_localizationService.GetString("RepositorySearchFolderNotFound"));
        }
        finally
        {
            IsGitOperationRunning = false;
        }
    }

    private async Task OpenFoundRepositoryAsync(RepositoryInfo? repository)
    {
        repository ??= SelectedFoundRepository;
        if (repository is not null)
        {
            await OpenRepositoryAsync(repository);
        }
    }

    private async Task OpenRecentRepositoryAsync(RepositoryInfo? repository)
    {
        if (repository is null)
        {
            return;
        }

        ClearResultMessages();

        RepositoryInfo? refreshedRepository =
            await _executionRepositoryDiscoveryService.TryOpenRepositoryAsync(repository.Path);
        if (refreshedRepository is null && !string.IsNullOrWhiteSpace(repository.MainWorktreePath))
        {
            refreshedRepository = await _executionRepositoryDiscoveryService.TryOpenRepositoryAsync(
                repository.MainWorktreePath);
        }
        if (refreshedRepository is null)
        {
            ShowError(_localizationService.GetString("RecentRepositoryCannotBeOpened"));
            return;
        }

        await OpenRepositoryAsync(refreshedRepository);
    }

    private async Task CheckRemoteAccessAsync(object? parameter)
    {
        if (parameter is not RemoteViewItem remoteItem
            || _mainWindowViewModel.CurrentRepository is not RepositoryInfo repository)
        {
            return;
        }

        ClearResultMessages();
        await RunGitOperationAsync(
            _localizationService.GetString("RemoteAccessCheckProgress"),
            cancellationToken => CheckRemoteAccessCoreAsync(
                repository,
                remoteItem.ReferenceText,
                cancellationToken),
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
            ShowSuccess(_localizationService.GetString("RemoteAccessCheckSucceeded"));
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

    private async Task OpenRecentRepositoryInNewWindowAsync(RepositoryInfo? repository)
    {
        if (repository is null)
        {
            return;
        }

        ClearResultMessages();

        RepositoryInfo? refreshedRepository =
            await _executionRepositoryDiscoveryService.TryOpenRepositoryAsync(repository.Path);
        if (refreshedRepository is null && !string.IsNullOrWhiteSpace(repository.MainWorktreePath))
        {
            refreshedRepository = await _executionRepositoryDiscoveryService.TryOpenRepositoryAsync(
                repository.MainWorktreePath);
        }
        if (refreshedRepository is null)
        {
            ShowError(_localizationService.GetString("RecentRepositoryCannotBeOpened"));
            return;
        }

        _applicationInstanceLauncher.OpenRepository(refreshedRepository.Path);
    }

    public async Task RefreshCurrentRepositoryAsync()
    {
        ClearResultMessages();

        if (_mainWindowViewModel.CurrentRepository is null)
        {
            ClearRepository();
            return;
        }

        RepositoryInfo? refreshedRepository = await RefreshCurrentRepositoryIdentityAsync();
        if (refreshedRepository is null)
        {
            ShowError(_localizationService.GetString("RecentRepositoryCannotBeOpened"));
            return;
        }

        await LoadRepositoryDetailsAsync(refreshedRepository);
    }

    public async Task<RepositoryInfo?> RefreshCurrentRepositoryIdentityAsync()
    {
        RepositoryInfo? currentRepository = _mainWindowViewModel.CurrentRepository;
        if (currentRepository is null)
        {
            return null;
        }

        RepositoryInfo? refreshedRepository =
            await _executionRepositoryDiscoveryService.TryOpenRepositoryAsync(currentRepository.Path);
        if (refreshedRepository is null)
        {
            return null;
        }

        if (!ReferenceEquals(currentRepository, _mainWindowViewModel.CurrentRepository)) { return null; }
        UpdateRepositoryIdentity(refreshedRepository);
        CurrentBranch = refreshedRepository.CurrentBranch;
        _mainWindowViewModel.UpdateCurrentRepositoryInfo(refreshedRepository);
        return currentRepository;
    }

    public async Task RefreshSelectedRemoteAsync()
    {
        RepositoryInfo? currentRepository = _mainWindowViewModel.CurrentRepository;
        if (currentRepository is null)
        {
            return;
        }

        await LoadRemoteDetailsAsync(currentRepository);
    }

    private async Task OpenRepositoryAsync(RepositoryInfo repository)
    {
        UpdateRepositoryIdentity(repository);
        CurrentBranch = repository.CurrentBranch;

        IReadOnlyList<RepositoryInfo> recentRepositories = _recentRepositoriesService.Add(repository);
        _mainWindowViewModel.SetCurrentRepository(repository, recentRepositories);
        OnPropertyChanged(nameof(IsRepositoryOpen));
        UpdateCommandStates();

        await LoadRepositoryDetailsAsync(repository);
        _mainWindowViewModel.CompleteRepositoryOpen(repository);
    }

    public async Task<bool> OpenRepositoryPathAsync(string path)
    {
        RepositoryInfo? repository = await _executionRepositoryDiscoveryService.TryOpenRepositoryAsync(path);
        if (repository is null)
        {
            ShowError(_localizationService.GetString("RecentRepositoryCannotBeOpened"));
            return false;
        }

        await OpenRepositoryAsync(repository);
        return true;
    }

    private void CloseRepository()
    {
        ClearResultMessages();
        _mainWindowViewModel.CloseCurrentRepository();
        ClearRepository();
        UpdateCommandStates();
    }

    public void UpdateCurrentBranch(string branchName)
    {
        CurrentBranch = branchName;
    }

    private async Task LoadRepositoryDetailsAsync(RepositoryInfo repository)
    {
        await Task.WhenAll(LoadUserAsync(), LoadStatusAsync(repository), LoadLastCommitAsync(repository),
            LoadRemoteDetailsAsync(repository), LoadWorktreesAsync(repository), LoadSubmodulesAsync(repository));

        async Task LoadUserAsync()
        {
            try
            {
                Task<string> nameTask = _gitService.Configuration.GetUserNameAsync(ConfigScope.None, repository);
                Task<string> emailTask = _gitService.Configuration.GetUserEmailAsync(ConfigScope.None, repository);
                await Task.WhenAll(nameTask, emailTask);
                if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
                CurrentUser = await nameTask;
                CurrentEmail = await emailTask;
            }
            catch
            {
                if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
                CurrentUser = "";
                CurrentEmail = "";
            }
        }
    }

    private async Task LoadSubmodulesAsync(RepositoryInfo repository)
    {
        try
        {
            IReadOnlyList<GitSubmodule> submodules =
                await _gitService.Submodules.GetSubmodulesAsync(repository);
            ReplaceSubmodules(repository, submodules);
        }
        catch (Exception exception) when (exception is GitCommandException
            or FileNotFoundException
            or DirectoryNotFoundException)
        {
            if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
            ShowError(_localizationService.GetString("SubmoduleListFailed"), exception.Message);
        }
    }

    private Task<string?> ShowRemotePathDialogAsync(
        string titleResourceKey,
        string primaryButtonResourceKey)
    {
        return _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            _localizationService.GetString(titleResourceKey),
            _localizationService.GetString("RemoteParentPathHeader"),
            RepositorySearchStartPath,
            _localizationService.GetString(primaryButtonResourceKey),
            _localizationService.GetString("ConfirmationDialogCancelButton"),
            _executionContextService.Current.Runtime.Paths.Style == RepositoryPathStyle.Windows
                ? @"C:\Source"
                : "/srv"));
    }

    public void CloseForExecutionContextChange()
    {
        CloseRepository();
    }

    private void ReplaceSubmodules(
        RepositoryInfo repository,
        IReadOnlyList<GitSubmodule> submodules)
    {
        if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
        Submodules.SynchronizeWith(submodules.Select(submodule => new SubmoduleViewItem(
                submodule,
                _localizationService,
                _asyncCommandExecutor,
                OpenRepositoryPathAsync,
                OpenRepositoryInNewWindowPathAsync,
                OpenSubmoduleFolder,
                ExecuteSubmoduleActionAsync,
                _clipboardService.SetText,
                repository.Path,
                CanOpenLocalFolders)), item => item.Submodule.Path,
            (previous, current) => previous.OwnerRepositoryPath == current.OwnerRepositoryPath
                && previous.Submodule.HasSameSnapshot(current.Submodule));

        OnPropertyChanged(nameof(HasSubmodules));
    }

    private void ClearSubmodules()
    {
        Submodules.Clear();
        OnPropertyChanged(nameof(HasSubmodules));
    }

    private void OpenSubmoduleFolder(string path)
    {
        try
        {
            _fileExplorerService.OpenFolder(path);
        }
        catch (Exception exception) when (exception is Win32Exception or DirectoryNotFoundException)
        {
            ShowError(_localizationService.GetString("SubmoduleFolderOpenFailed"), exception.Message);
        }
    }

    private Task OpenRepositoryInNewWindowPathAsync(string path)
    {
        _applicationInstanceLauncher.OpenRepository(path);
        return Task.CompletedTask;
    }

    private async Task AddSubmoduleAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null)
        {
            return;
        }

        SubmoduleAddRequest? request = await _dialogService.ShowAddSubmoduleDialogAsync("External/");
        if (request is null)
        {
            return;
        }

        await ExecuteSubmoduleOperationAsync(
            _localizationService.GetString("AddingSubmoduleProgress"),
            _localizationService.GetString("SubmoduleAdded"),
            () => _gitService.Submodules.AddAsync(repository, request));
    }

    private Task InitializeAllSubmodulesAsync()
    {
        return ExecuteRootSubmoduleOperationAsync(
            _localizationService.GetString("InitializingSubmodulesProgress"),
            _localizationService.GetString("SubmodulesInitialized"),
            path => _gitService.Submodules.InitializeAsync(path));
    }

    private Task CheckoutAllSubmodulesAsync()
    {
        return ExecuteRootSubmoduleOperationAsync(
            _localizationService.GetString("CheckingOutSubmodulesProgress"),
            _localizationService.GetString("SubmodulesCheckedOut"),
            path => _gitService.Submodules.CheckoutRecordedAsync(path));
    }

    private Task UpdateAllSubmodulesAsync()
    {
        return ExecuteRootSubmoduleOperationAsync(
            _localizationService.GetString("UpdatingSubmodulesProgress"),
            _localizationService.GetString("SubmodulesUpdated"),
            path => _gitService.Submodules.UpdateFromRemoteAsync(path));
    }

    private Task SyncAllSubmodulesAsync()
    {
        return ExecuteRootSubmoduleOperationAsync(
            _localizationService.GetString("SyncingSubmodulesProgress"),
            _localizationService.GetString("SubmodulesSynchronized"),
            path => _gitService.Submodules.SyncAsync(path));
    }

    private Task ExecuteRootSubmoduleOperationAsync(
        string progressMessage,
        string successMessage,
        Func<string, Task> operation)
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        return repository is null
            ? Task.CompletedTask
            : ExecuteSubmoduleOperationAsync(
                progressMessage,
                successMessage,
                () => operation(repository.Path));
    }

    private async Task ExecuteSubmoduleActionAsync(
        SubmoduleViewItem item,
        SubmoduleAction action)
    {
        switch (action)
        {
            case SubmoduleAction.Initialize:
                await ExecuteSubmoduleOperationAsync(
                    _localizationService.GetString("InitializingSubmodulesProgress"),
                    _localizationService.GetString("SubmoduleInitialized"),
                    () => _gitService.Submodules.InitializeAsync(
                        item.OwnerRepositoryPath,
                        item.Path));
                break;
            case SubmoduleAction.CheckoutRecorded:
                await ExecuteSubmoduleOperationAsync(
                    _localizationService.GetString("CheckingOutSubmodulesProgress"),
                    _localizationService.GetString("SubmoduleCheckedOut"),
                    () => _gitService.Submodules.CheckoutRecordedAsync(
                        item.OwnerRepositoryPath,
                        item.Path));
                break;
            case SubmoduleAction.UpdateFromRemote:
                await ExecuteSubmoduleOperationAsync(
                    _localizationService.GetString("UpdatingSubmodulesProgress"),
                    _localizationService.GetString("SubmoduleUpdated"),
                    () => _gitService.Submodules.UpdateFromRemoteAsync(
                        item.OwnerRepositoryPath,
                        item.Path));
                break;
            case SubmoduleAction.Sync:
                await ExecuteSubmoduleOperationAsync(
                    _localizationService.GetString("SyncingSubmodulesProgress"),
                    _localizationService.GetString("SubmoduleSynchronized"),
                    () => _gitService.Submodules.SyncAsync(
                        item.OwnerRepositoryPath,
                        item.Path));
                break;
            case SubmoduleAction.EditUrl:
                await EditSubmoduleUrlAsync(item);
                break;
            case SubmoduleAction.EditBranch:
                await EditSubmoduleBranchAsync(item);
                break;
            case SubmoduleAction.Deinitialize:
                await DeinitializeSubmoduleAsync(item);
                break;
            case SubmoduleAction.Remove:
                await RemoveSubmoduleAsync(item);
                break;
        }
    }

    private async Task EditSubmoduleUrlAsync(SubmoduleViewItem item)
    {
        string? url = await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            _localizationService.GetString("EditSubmoduleUrlDialogTitle"),
            _localizationService.GetString("SubmoduleUrlTextBoxHeader"),
            item.Url,
            _localizationService.GetString("SaveButton"),
            _localizationService.GetString("ConfirmationDialogCancelButton")));
        if (string.IsNullOrWhiteSpace(url) || string.Equals(url, item.Url, StringComparison.Ordinal))
        {
            return;
        }

        await ExecuteSubmoduleOperationAsync(
            _localizationService.GetString("EditingSubmoduleProgress"),
            _localizationService.GetString("SubmoduleUrlUpdated"),
            () => _gitService.Submodules.SetUrlAsync(item.OwnerRepositoryPath, item.Path, url));
    }

    private async Task EditSubmoduleBranchAsync(SubmoduleViewItem item)
    {
        string? branch = await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            _localizationService.GetString("EditSubmoduleBranchDialogTitle"),
            _localizationService.GetString("SubmoduleBranchTextBoxHeader"),
            item.Branch,
            _localizationService.GetString("SaveButton"),
            _localizationService.GetString("ConfirmationDialogCancelButton"),
            _localizationService.GetString("SubmoduleBranchTextBoxPlaceholder"),
            allowEmpty: true));
        if (branch is null || string.Equals(branch.Trim(), item.Branch, StringComparison.Ordinal))
        {
            return;
        }

        await ExecuteSubmoduleOperationAsync(
            _localizationService.GetString("EditingSubmoduleProgress"),
            _localizationService.GetString("SubmoduleBranchUpdated"),
            () => _gitService.Submodules.SetBranchAsync(
                item.OwnerRepositoryPath,
                item.Path,
                branch));
    }

    private async Task DeinitializeSubmoduleAsync(SubmoduleViewItem item)
    {
        bool confirmed = await _dialogService.ConfirmAsync(
            _localizationService.GetString("DeinitializeSubmoduleDialogTitle"),
            string.Format(
                _localizationService.GetString("DeinitializeSubmoduleDialogMessage"),
                item.Path),
            _localizationService.GetString("DeinitializeSubmoduleButton"));
        if (!confirmed)
        {
            return;
        }

        await ExecuteSubmoduleOperationAsync(
            _localizationService.GetString("DeinitializingSubmoduleProgress"),
            _localizationService.GetString("SubmoduleDeinitialized"),
            () => _gitService.Submodules.DeinitializeAsync(item.OwnerRepositoryPath, item.Path));
    }

    private async Task RemoveSubmoduleAsync(SubmoduleViewItem item)
    {
        bool confirmed = await _dialogService.ConfirmAsync(
            _localizationService.GetString("RemoveSubmoduleDialogTitle"),
            string.Format(_localizationService.GetString("RemoveSubmoduleDialogMessage"), item.Path),
            _localizationService.GetString("RemoveSubmoduleButton"));
        if (!confirmed)
        {
            return;
        }

        await ExecuteSubmoduleOperationAsync(
            _localizationService.GetString("RemovingSubmoduleProgress"),
            _localizationService.GetString("SubmoduleRemoved"),
            () => _gitService.Submodules.RemoveAsync(item.OwnerRepositoryPath, item.Path));
    }

    private async Task ExecuteSubmoduleOperationAsync(
        string progressMessage,
        string successMessage,
        Func<Task> operation)
    {
        await RunGitOperationAsync(progressMessage, async () =>
        {
            try
            {
                await operation();
                RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
                if (repository is not null)
                {
                    await LoadSubmodulesAsync(repository);
                    await LoadStatusAsync(repository);
                }

                ShowSuccess(successMessage);
            }
            catch (Exception exception) when (exception is GitCommandException
                or FileNotFoundException
                or DirectoryNotFoundException)
            {
                ShowError(_localizationService.GetString("SubmoduleOperationFailed"), exception.Message);
            }
        }, mayChangeWorkingTree: true);
    }

    private async Task LoadWorktreesAsync(RepositoryInfo repository)
    {
        try
        {
            IReadOnlyList<GitWorktree> worktrees = await _gitService.GetWorktreesAsync(repository);
            if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
            Worktrees.SynchronizeWith(worktrees.Where(item => !item.IsBare).Select(worktree =>
                new WorktreeViewItem(worktree, _localizationService, _asyncCommandExecutor,
                    OpenWorktreeFolder, item => OpenWorktreeAsync(item), item => MoveWorktreeAsync(item),
                    item => RemoveWorktreeAsync(item), item => ToggleWorktreeLockAsync(item),
                    _clipboardService.SetText, CanOpenLocalFolders)), item => item.Path,
                (previous, current) => previous.Worktree == current.Worktree);
            CurrentWorktreeItem = Worktrees.FirstOrDefault(item => item.Worktree.IsCurrent);
        }
        catch (Exception exception) when (exception is GitCommandException or FileNotFoundException or DirectoryNotFoundException)
        {
            if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
            ShowError(_localizationService.GetString("WorktreeListFailed"), exception.Message);
        }

        OnPropertyChanged(nameof(HasNoWorktrees));
    }

    private async Task CreateWorktreeAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null)
        {
            return;
        }

        string mainWorktreePath = string.IsNullOrWhiteSpace(repository.MainWorktreePath)
            ? repository.Path
            : repository.MainWorktreePath;
        IRepositoryPathService paths = _executionContextService.Current.Runtime.Paths;
        string trimmedMainWorktreePath = mainWorktreePath.TrimEnd('/', '\\');
        string parentPath = paths.GetParent(trimmedMainWorktreePath) ?? mainWorktreePath;
        string repositoryName = paths.GetFileName(trimmedMainWorktreePath);
        string defaultPath = paths.Combine(parentPath, $"{repositoryName}-worktree");
        string detachedStartPoint = repository.CurrentBranch.StartsWith("Detached at ", StringComparison.Ordinal)
            ? repository.CurrentBranch["Detached at ".Length..]
            : "HEAD";
        string startPoint = repository.IsDetachedHead
            ? Worktrees.FirstOrDefault(item => item.Worktree.IsCurrent)?.Worktree.HeadHash ?? detachedStartPoint
            : repository.CurrentBranch;
        WorktreeCreationRequest? request = await _dialogService.ShowCreateWorktreeDialogAsync(
            repository,
            defaultPath,
            startPoint,
            creationMode: WorktreeCreationMode.Detached,
            startPointKind: repository.IsDetachedHead
                ? GitRevisionKind.Commit
                : GitRevisionKind.Branch);
        if (request is null)
        {
            return;
        }

        if (request.CreationMode == WorktreeCreationMode.ExistingBranch)
        {
            string branchName = request.StartPoint.StartsWith("refs/heads/", StringComparison.Ordinal)
                ? request.StartPoint[11..]
                : request.StartPoint;
            IReadOnlyList<GitWorktree> worktrees = await _gitService.GetWorktreesAsync(repository);
            GitWorktree? occupiedWorktree = worktrees.FirstOrDefault(item =>
                string.Equals(item.BranchName, branchName, StringComparison.Ordinal));
            if (occupiedWorktree is not null)
            {
                ShowError(
                    _localizationService.GetString("WorktreeBranchAlreadyCheckedOut"),
                    occupiedWorktree.Path);
                return;
            }
        }

        await ExecuteWorktreeOperationAsync(
            _localizationService.GetString("CreatingWorktreeProgress"),
            async () =>
            {
                await _gitService.Worktrees.AddAsync(repository, request);
                await OpenRepositoryPathAsync(request.Path);
                ShowSuccess(string.Format(_localizationService.GetString("WorktreeCreated"), request.Path));
            });
    }

    private Task OpenWorktreeAsync(object? parameter)
    {
        return parameter is WorktreeViewItem item && item.CanOpen
            ? OpenRepositoryPathAsync(item.Path)
            : Task.CompletedTask;
    }

    private void OpenWorktreeFolder(WorktreeViewItem item)
    {
        try
        {
            _fileExplorerService.OpenFolder(item.Path);
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException or InvalidOperationException or Win32Exception)
        {
            ShowError(_localizationService.GetString("WorktreeFolderOpenFailed"), exception.Message);
        }
    }

    private async Task MoveWorktreeAsync(object? parameter)
    {
        if (parameter is not WorktreeViewItem { CanMove: true } item ||
            _mainWindowViewModel.CurrentRepository is not RepositoryInfo repository)
        {
            return;
        }

        string? newPath = await _dialogService.ShowTextInputAsync(new TextInputDialogRequest(
            _localizationService.GetString("MoveWorktreeDialogTitle"),
            _localizationService.GetString("MoveWorktreePathHeader"),
            item.Path,
            _localizationService.GetString("MoveWorktreeButton"),
            _localizationService.GetString("ConfirmationDialogCancelButton")));
        if (string.IsNullOrWhiteSpace(newPath) ||
            string.Equals(newPath, item.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await ExecuteWorktreeOperationAsync(
            _localizationService.GetString("MovingWorktreeProgress"),
            async () =>
            {
                await _gitService.Worktrees.MoveAsync(repository, item.Worktree, newPath);
                if (item.Worktree.IsCurrent)
                {
                    await OpenRepositoryPathAsync(newPath);
                }
                else
                {
                    await LoadWorktreesAsync(repository);
                }

                ShowSuccess(_localizationService.GetString("WorktreeMoved"));
            });
    }

    private async Task RemoveWorktreeAsync(object? parameter)
    {
        if (parameter is not WorktreeViewItem { CanRemove: true } item ||
            _mainWindowViewModel.CurrentRepository is not RepositoryInfo repository)
        {
            return;
        }

        bool confirmed = await _dialogService.ConfirmAsync(
            _localizationService.GetString("RemoveWorktreeDialogTitle"),
            string.Format(_localizationService.GetString("RemoveWorktreeDialogMessage"), item.Path),
            _localizationService.GetString("RemoveWorktreeButton"));
        if (!confirmed)
        {
            return;
        }

        await ExecuteWorktreeOperationAsync(
            _localizationService.GetString("RemovingWorktreeProgress"),
            async () =>
            {
                bool wasCurrent = item.Worktree.IsCurrent;
                WorktreeRemovalState state = await _gitService.Worktrees.GetRemovalStateAsync(repository, item.Worktree);
                if (!state.CanRemove)
                {
                    string reasonKey = state.Blocker switch
                    {
                        WorktreeRemovalBlocker.MainOrBare => "WorktreeRemovalMainBlocked",
                        WorktreeRemovalBlocker.Locked => "WorktreeRemovalLockedBlocked",
                        _ => "WorktreeRemovalUnavailable"
                    };
                    ShowError(_localizationService.GetString(reasonKey));
                    await LoadWorktreesAsync(repository);
                    return;
                }

                if (state.RequiresForce)
                {
                    List<string> reasons = [];
                    if (state.HasSubmodules)
                    {
                        reasons.Add(_localizationService.GetString("WorktreeRemovalSubmodulesReason"));
                    }
                    if (state.HasChanges)
                    {
                        reasons.Add(_localizationService.GetString("WorktreeRemovalChangesReason"));
                    }

                    bool forceConfirmed = await _dialogService.ConfirmAsync(
                        _localizationService.GetString("ForceRemoveWorktreeDialogTitle"),
                        string.Format(_localizationService.GetString("ForceRemoveWorktreeDialogMessage"),
                            item.Path, string.Join(Environment.NewLine, reasons)),
                        _localizationService.GetString("ForceRemoveWorktreeButton"));
                    if (!forceConfirmed)
                    {
                        return;
                    }
                }

                await _gitService.Worktrees.RemoveAsync(repository, item.Worktree, state.RequiresForce);
                if (wasCurrent)
                {
                    await OpenRepositoryPathAsync(repository.MainWorktreePath);
                }
                else
                {
                    await LoadWorktreesAsync(repository);
                }

                ShowSuccess(_localizationService.GetString("WorktreeRemoved"));
            });
    }

    private async Task ToggleWorktreeLockAsync(object? parameter)
    {
        if (parameter is not WorktreeViewItem item ||
            _mainWindowViewModel.CurrentRepository is not RepositoryInfo repository)
        {
            return;
        }

        await ExecuteWorktreeOperationAsync(
            item.Worktree.IsLocked
                ? _localizationService.GetString("UnlockingWorktreeProgress")
                : _localizationService.GetString("LockingWorktreeProgress"),
            async () =>
            {
                if (item.Worktree.IsLocked)
                {
                    await _gitService.Worktrees.UnlockAsync(repository, item.Worktree);
                }
                else
                {
                    await _gitService.Worktrees.LockAsync(repository, item.Worktree, "Managed by SimpleGit11");
                }

                await LoadWorktreesAsync(repository);
                ShowSuccess(item.Worktree.IsLocked
                    ? _localizationService.GetString("WorktreeUnlocked")
                    : _localizationService.GetString("WorktreeLocked"));
            });
    }

    private async Task PruneWorktreesAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is null)
        {
            return;
        }

        string preview;
        try
        {
            preview = await _gitService.Worktrees.GetPrunePreviewAsync(repository);
        }
        catch (GitCommandException exception)
        {
            ShowError(_localizationService.GetString("WorktreePruneFailed"), exception.Message);
            return;
        }

        if (string.IsNullOrWhiteSpace(preview))
        {
            ShowSuccess(_localizationService.GetString("NoWorktreesToPrune"));
            return;
        }

        bool confirmed = await _dialogService.ConfirmAsync(
            _localizationService.GetString("PruneWorktreesDialogTitle"),
            preview.Trim(),
            _localizationService.GetString("PruneWorktreesButton"));
        if (!confirmed)
        {
            return;
        }

        await ExecuteWorktreeOperationAsync(
            _localizationService.GetString("PruningWorktreesProgress"),
            async () =>
            {
                await _gitService.Worktrees.PruneAsync(repository);
                await LoadWorktreesAsync(repository);
                ShowSuccess(_localizationService.GetString("WorktreesPruned"));
            });
    }

    private Task RepairWorktreesAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        return repository is null
            ? Task.CompletedTask
            : ExecuteWorktreeOperationAsync(
                _localizationService.GetString("RepairingWorktreesProgress"),
                async () =>
                {
                    await _gitService.Worktrees.RepairAsync(repository);
                    await LoadWorktreesAsync(repository);
                    ShowSuccess(_localizationService.GetString("WorktreesRepaired"));
                });
    }

    private async Task ExecuteWorktreeOperationAsync(string progressMessage, Func<Task> operation)
    {
        await RunGitOperationAsync(progressMessage, async () =>
        {
            try
            {
                await operation();
            }
            catch (Exception exception) when (exception is GitCommandException or FileNotFoundException or DirectoryNotFoundException)
            {
                ShowError(_localizationService.GetString("WorktreeOperationFailed"), exception.Message);
            }
        }, mayChangeWorkingTree: true);
    }

    private async Task LoadStatusAsync(RepositoryInfo repository)
    {
        try
        {
            GitStatusSnapshot snapshot = await _gitService.GetStatusAsync(repository);
            if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
            StagedCount = snapshot.StagedChanges.Count;
            UnstagedCount = snapshot.UnstagedChanges.Count;
            ConflictCount = snapshot.ConflictedChanges.Count;

            if (ConflictCount > 0)
            {
                RepositoryState = string.Format(_localizationService.GetString("RepositoryStateConflicts"), ConflictCount);
            }
            else if (StagedCount == 0 && UnstagedCount == 0)
            {
                RepositoryState = _localizationService.GetString("RepositoryStateClean");
            }
            else
            {
                RepositoryState = string.Format(
                    _localizationService.GetString("RepositoryStateChanged"),
                    StagedCount,
                    UnstagedCount);
            }
        }
        catch (FileNotFoundException)
        {
            ShowError(_localizationService.GetString("GitExecutableNotFound"));
        }
        catch (DirectoryNotFoundException)
        {
            ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
        }
        catch (GitCommandException exception)
        {
            ShowError(_localizationService.GetString("GitStatusCommandFailed"), exception.Message);
        }
    }

    private async Task LoadLastCommitAsync(RepositoryInfo repository)
    {
        try
        {
            GitCommit commit = await _gitService.GetLastCommitAsync(repository);
            if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
            if (string.IsNullOrWhiteSpace(commit.Hash))
            {
                LastCommitSummary = _localizationService.GetString("NoCommitsYet");
                LastCommitDetails = "";
                return;
            }

            LastCommitSummary = $"{commit.ShortHash} {commit.Title}";
            LastCommitDetails = string.IsNullOrWhiteSpace(commit.DisplayDate)
                ? commit.DisplayAuthor
                : $"{commit.DisplayAuthor} - {commit.DisplayDate}";
        }
        catch (FileNotFoundException)
        {
            ShowError(_localizationService.GetString("GitExecutableNotFound"));
        }
        catch (DirectoryNotFoundException)
        {
            ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
        }
        catch (GitCommandException exception)
        {
            ShowError(_localizationService.GetString("GitLogCommandFailed"), exception.Message);
        }
    }

    private async Task LoadRemoteDetailsAsync(RepositoryInfo repository)
    {
        try
        {
            IReadOnlyList<GitRemote> remotes = await _gitService.GetRemotesAsync(repository);
            if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
            _remotes = remotes.ToList();
            LoadRemoteViewItems(remotes);
            GitCurrentBranchRemoteStatus status =
                await _gitService.GetCurrentBranchRemoteStatusAsync(
                    repository,
                    CurrentRemoteItem?.Remote);
            if (!ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
            GitRemoteBranchStatus? trackingTarget = status.TrackingTarget;
            if (trackingTarget is null)
            {
                TrackingSummary = _localizationService.GetString("NoUpstreamConfigured");
                TrackingUrl = "";
                TrackingRemoteName = "";
            }
            else
            {
                GitRemote? trackingRemote = remotes.FirstOrDefault(
                    remote => remote.Name == trackingTarget.RemoteName);
                TrackingRemoteName = trackingRemote?.Name ?? "";
                TrackingSummary = FormatRemoteBranchSummary(trackingTarget);
                TrackingUrl = trackingRemote?.DisplayUrl ?? "";
            }

            GitRemoteBranchStatus? pushTarget = status.PushTarget;
            HasPushTarget = pushTarget is not null;
            if (pushTarget is null)
            {
                PushSummary = "";
                PushUrl = "";
            }
            else
            {
                GitRemote? pushRemote = remotes.FirstOrDefault(
                    remote => remote.Name == pushTarget.RemoteName);
                PushSummary = FormatRemoteBranchSummary(pushTarget);
                PushUrl = pushRemote?.DisplayUrl ?? "";
            }
        }
        catch (FileNotFoundException)
        {
            ShowError(_localizationService.GetString("GitExecutableNotFound"));
        }
        catch (DirectoryNotFoundException)
        {
            ShowError(_localizationService.GetString("RepositoryFolderNotFound"));
        }
        catch (GitCommandException exception)
        {
            ShowError(_localizationService.GetString("GitRemoteCommandFailed"), exception.Message);
        }
    }

    private void LoadRemoteViewItems(IReadOnlyList<GitRemote> remotes)
    {
        string? selectedRemoteName = string.IsNullOrWhiteSpace(_mainWindowViewModel.SelectedRemoteName)
            ? CurrentRemoteItem?.Name
            : _mainWindowViewModel.SelectedRemoteName;
        selectedRemoteName = _mainWindowViewModel.ResolveSelectedRemote(remotes, selectedRemoteName)?.Name;
        RemoteViewItems.SynchronizeWith(remotes.Select(remote => new RemoteViewItem(remote,
            _localizationService, _asyncCommandExecutor, item => SelectRemote(item),
            item => RenameRemoteAsync(item), item => EditRemoteUrlAsync(item), item => CheckRemoteAccessAsync(item),
            item => RemoveRemoteAsync(item), _clipboardService.SetText, selectedRemoteName == remote.Name)),
            item => item.Name, (previous, current) => previous.IsCurrent == current.IsCurrent
                && previous.Remote.HasSameSnapshot(current.Remote));
        CurrentRemoteItem = RemoteViewItems.FirstOrDefault(item => item.IsCurrent);

        OnPropertyChanged(nameof(HasNoRemotes));
    }

    private Task RunGitOperationAsync(string progressMessage, Func<Task> operation, bool mayChangeWorkingTree = false)
    {
        return RunGitOperationAsync(progressMessage, _ => operation(), canCancel: false, mayChangeWorkingTree);
    }

    private async Task RunGitOperationAsync(
        string progressMessage,
        Func<CancellationToken, Task> operation,
        bool canCancel,
        bool mayChangeWorkingTree = false)
    {
        await _gitService.ExecuteAsync(async () =>
        {
            using CancellationTokenSource? cancellationTokenSource = canCancel
                ? new CancellationTokenSource()
                : null;
            _remoteOperationCancellationTokenSource = cancellationTokenSource;
            IsGitOperationRunning = true;
            ProgressMessage = progressMessage;
            NotifyRemoteCancellationStateChanged();
            try
            {
                await operation(cancellationTokenSource?.Token ?? CancellationToken.None);
            }
            catch (OperationCanceledException) when (cancellationTokenSource?.IsCancellationRequested == true)
            {
                ShowNotification(
                    AppNotificationSeverity.Informational,
                    _localizationService.GetString("RemoteOperationCanceled"));
            }
            finally
            {
                _remoteOperationCancellationTokenSource = null;
                ProgressMessage = "";
                IsGitOperationRunning = false;
                NotifyRemoteCancellationStateChanged();
            }
        }, mayChangeWorkingTree);
    }

    private void CancelRemoteOperation()
    {
        _remoteOperationCancellationTokenSource?.Cancel();
        NotifyRemoteCancellationStateChanged();
    }

    private void NotifyRemoteCancellationStateChanged()
    {
        OnPropertyChanged(nameof(CanCancelRemoteOperation));
        CancelRemoteOperationCommand.NotifyCanExecuteChanged();
        PublishRepositoryOperationState();
    }

    private void ClearRepository()
    {
        RepositoryName = _localizationService.GetString("NoRepositoryOpen");
        RepositoryPath = "";
        CurrentBranch = _localizationService.GetString("NoBranch");
        CurrentUser = "";
        CurrentEmail = "";
        ResetRepositoryDetails();
        OnPropertyChanged(nameof(IsRepositoryOpen));
    }

    private void UpdateRepositoryIdentity(RepositoryInfo repository)
    {
        string mainRepositoryPath = string.IsNullOrWhiteSpace(repository.MainWorktreePath)
            ? repository.Path
            : repository.MainWorktreePath;
        RepositoryName = _executionContextService.Current.Runtime.Paths.GetFileName(
            mainRepositoryPath.TrimEnd('/', '\\'));
        RepositoryPath = mainRepositoryPath;
    }

    private void ResetRepositoryDetails()
    {
        RepositoryState = _localizationService.GetString("RepositoryStateEmpty");
        LastCommitSummary = _localizationService.GetString("NoCommitSelected");
        LastCommitDetails = "";
        TrackingSummary = _localizationService.GetString("NoUpstreamConfigured");
        TrackingUrl = "";
        TrackingRemoteName = "";
        PushSummary = "";
        PushUrl = "";
        HasPushTarget = false;
        _remotes = [];
        StagedCount = 0;
        UnstagedCount = 0;
        ConflictCount = 0;
        Worktrees.Clear();
        ClearSubmodules();
        RemoteViewItems.Clear();
        OnPropertyChanged(nameof(HasNoWorktrees));
    }

    private string FormatRemoteBranchSummary(GitRemoteBranchStatus target)
    {
        if (!target.IsPublished)
        {
            return string.Format(
                _localizationService.GetString("RepositoryRemoteBranchNotPublished"),
                target.TrackingBranch);
        }

        return string.Format(
            _localizationService.GetString("RepositoryRemoteBranchSummary"),
            target.TrackingBranch,
            target.AheadCount,
            target.BehindCount);
    }

    private void ClearResultMessages()
    {
        ClearNotification();
    }

    private void ShowError(string message)
    {
        ShowNotification(AppNotificationSeverity.Error, message);
    }

    private void ShowError(string message, string? details)
    {
        ShowNotification(AppNotificationSeverity.Error, message, details);
    }

    private void ShowSuccess(string message)
    {
        ShowNotification(AppNotificationSeverity.Success, message);
    }

    private void ShowSuccess(string message, string? details)
    {
        ShowNotification(AppNotificationSeverity.Success, message, details);
    }

    private void UpdateCommandStates()
    {
        OpenRepositoryCommand.NotifyCanExecuteChanged();
        OpenCurrentRepositoryFolderCommand.NotifyCanExecuteChanged();
        OpenRepositoryInNewWindowCommand.NotifyCanExecuteChanged();
        CreateRepositoryCommand.NotifyCanExecuteChanged();
        CloneRepositoryCommand.NotifyCanExecuteChanged();
        AddRemoteCommand.NotifyCanExecuteChanged();
        RemoveRemoteCommand.NotifyCanExecuteChanged();
        CloseRepositoryCommand.NotifyCanExecuteChanged();
        RefreshRepositoryCommand.NotifyCanExecuteChanged();
        OpenFoundRepositoryCommand.NotifyCanExecuteChanged();
        OpenRecentRepositoryCommand.NotifyCanExecuteChanged();
        OpenRecentRepositoryInNewWindowCommand.NotifyCanExecuteChanged();
        BrowseRepositorySearchStartPathCommand.NotifyCanExecuteChanged();
        SearchRepositoriesCommand.NotifyCanExecuteChanged();
        CreateWorktreeCommand.NotifyCanExecuteChanged();
        PruneWorktreesCommand.NotifyCanExecuteChanged();
        RepairWorktreesCommand.NotifyCanExecuteChanged();
        AddSubmoduleCommand.NotifyCanExecuteChanged();
        InitializeAllSubmodulesCommand.NotifyCanExecuteChanged();
        CheckoutAllSubmodulesCommand.NotifyCanExecuteChanged();
        UpdateAllSubmodulesCommand.NotifyCanExecuteChanged();
        SyncAllSubmodulesCommand.NotifyCanExecuteChanged();
        ArchiveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRunGitOperation));
        OnPropertyChanged(nameof(CanRemoveTrackingRemote));
    }

    private void LoadPersistedFoundRepositories()
    {
        ReplaceFoundRepositories(_gitService.RepositorySearch.LoadFoundRepositories());
    }

    private void ReplaceFoundRepositories(IReadOnlyList<RepositoryInfo> repositories)
    {
        string? selectedPath = SelectedFoundRepository?.Path;
        FoundRepositories.Clear();
        _foundRepositoryItems.Clear();
        foreach (RepositoryInfo repository in repositories)
        {
            FoundRepositories.Add(repository);
            _foundRepositoryItems.Add(new FoundRepositoryViewItem(
                repository,
                _asyncCommandExecutor,
                async path => await OpenRepositoryPathAsync(path),
                OpenRepositoryInNewWindowPathAsync,
                OpenFoundRepositoryFolder,
                _clipboardService.SetText,
                CanOpenLocalFolders));
        }

        SelectedFoundRepository = FoundRepositories.FirstOrDefault(
            repository => string.Equals(repository.Path, selectedPath, StringComparison.OrdinalIgnoreCase));
        ApplyFoundRepositoryFilter();
        OnPropertyChanged(nameof(HasNoFoundRepositories));
    }

    private void OnExecutionContextChanged(object? sender, ExecutionContextChangedEventArgs e)
    {
        RepositorySearchStartPath = _gitService.RepositorySearch.LoadStartPath();
        LoadPersistedFoundRepositories();
        UpdateCommandStates();
    }

    private void OpenFoundRepositoryFolder(string path)
    {
        try
        {
            _fileExplorerService.OpenFolder(path);
        }
        catch (Exception exception) when (exception is Win32Exception or DirectoryNotFoundException)
        {
            ShowError(
                _localizationService.GetString("FoundRepositoryFolderOpenFailed"),
                exception.Message);
        }
    }

    private bool CanOpenLocalFolders => _executionContextService.Current.Runtime.Capabilities.HasFlag(
        ExecutionCapabilities.OpenInLocalFileExplorer);

    private bool CanOpenRepositoryInNewWindow =>
        _executionContextService.Current.IsLocal && !IsGitOperationRunning;

    private void ApplyFoundRepositoryFilter()
    {
        string filter = FoundRepositoryFilterText.Trim();

        IEnumerable<FoundRepositoryViewItem> repositories = _foundRepositoryItems;
        if (!string.IsNullOrWhiteSpace(filter))
        {
            repositories = repositories.Where(repository =>
                repository.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || repository.Path.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        FilteredFoundRepositories.Clear();
        foreach (FoundRepositoryViewItem repository in repositories)
        {
            FilteredFoundRepositories.Add(repository);
        }

        OnPropertyChanged(nameof(HasNoFilteredFoundRepositories));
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

    private static string CreateArchiveName(RepositoryInfo repository, string startPoint)
    {
        string revisionName = string.Equals(startPoint, "HEAD", StringComparison.OrdinalIgnoreCase)
            ? repository.CurrentBranch
            : startPoint;
        if (revisionName.Length == 40 && revisionName.All(Uri.IsHexDigit))
        {
            revisionName = revisionName[..8];
        }

        string name = $"{repository.Name}-{revisionName}";
        char[] invalidCharacters = Path.GetInvalidFileNameChars();
        char[] sanitizedCharacters = name
            .Select(character =>
                invalidCharacters.Contains(character) || character is '/' or '\\'
                    ? '-'
                    : character)
            .ToArray();
        string sanitizedName = new string(sanitizedCharacters).Trim(' ', '.', '-');
        return string.IsNullOrWhiteSpace(sanitizedName)
            ? $"{repository.Name}-archive"
            : sanitizedName;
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
