using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using SimpleGit11.Extensions;
using SimpleGit11.Messages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Windows.Input;

namespace SimpleGit11.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase,
    IRecipient<AppNotificationMessage>,
    IRecipient<ClearAppNotificationMessage>,
    IRecipient<AppOperationMessage>,
    IRecipient<PropertyChangedMessage<bool>>
{
    private readonly IRecentRepositoriesService _recentRepositoriesService;
    private readonly ILocalizationService _localizationService;
    private readonly IGitService _gitService;
    private readonly IClipboardService _clipboardService;
    private readonly IProductInfoService _productInfoService;
    private readonly ISettingsService _settingsService;
    private readonly IMessenger _messenger;
    private readonly Dictionary<object, ActiveOperation> _activeOperations = new(ReferenceEqualityComparer.Instance);
    private object? _notificationSource;
    private string? _pendingChangesNotice;
    private string? _pendingChangesNoticeDetails;
    private long _operationSequence;
    private long _userIdentityLoadVersion;

    public MainWindowViewModel(
        IRecentRepositoriesService recentRepositoriesService,
        ILocalizationService localizationService,
        IGitService gitService,
        IClipboardService clipboardService,
        IProductInfoService productInfoService,
        IMessenger messenger,
        ISettingsService settingsService)
    {
        _recentRepositoriesService = recentRepositoriesService;
        _localizationService = localizationService;
        _gitService = gitService;
        _clipboardService = clipboardService;
        _productInfoService = productInfoService;
        _settingsService = settingsService;
        _messenger = messenger;
        messenger.RegisterAll(this);
        CurrentRepositoryDisplayName = _localizationService.GetString("NoRepositoryOpen");
        SelectedRemoteName = _localizationService.GetString("NoRemote");
        Remotes = [];
        CurrentUserName = "";
        NotificationMessage = "";
        NotificationDetails = "";
        ProgressMessage = "";

        foreach (var repository in _recentRepositoriesService.Load())
        {
            RecentRepositories.Add(repository);
        }

        _ = LoadCurrentUserAsync(null);
    }

    public string AppName => _productInfoService.ProductName;

    public bool ShowNavigationQuickActions => _settingsService.Current.ShowNavigationQuickActions;

    public void Receive(PropertyChangedMessage<bool> message)
    {
        if (message.PropertyName == nameof(AppSettings.ShowNavigationQuickActions))
        {
            OnPropertyChanged(nameof(ShowNavigationQuickActions));
        }
    }

    public event EventHandler<NavigationRequestedEventArgs>? NavigationRequested;
    public event EventHandler<(RepositoryInfo Repository, bool Pull)>? OpeningSynchronizationRequested;

    [ObservableProperty]
    public partial bool IsNotificationOpen { get; set; }

    [ObservableProperty]
    public partial string NotificationMessage { get; private set; }

    [ObservableProperty]
    public partial string NotificationDetails { get; private set; }

    [ObservableProperty]
    public partial InfoBarSeverity NotificationSeverity { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotificationActionVisibility))]
    public partial ICommand? NotificationActionCommand { get; private set; }

    [ObservableProperty]
    public partial string? NotificationActionText { get; private set; }

    public Visibility NotificationActionVisibility => NotificationActionCommand is null
        ? Visibility.Collapsed
        : Visibility.Visible;

    [ObservableProperty]
    public partial bool IsOperationRunning { get; private set; }

    [ObservableProperty]
    public partial string ProgressMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OperationCancelButtonVisibility))]
    public partial ICommand? OperationCancelCommand { get; private set; }

    public Visibility OperationCancelButtonVisibility => OperationCancelCommand is null
        ? Visibility.Collapsed
        : Visibility.Visible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentBranch))]
    public partial RepositoryInfo? CurrentRepository { get; private set; }

    [ObservableProperty]
    public partial string CurrentRepositoryDisplayName { get; set; }

    public string CurrentBranch => CurrentRepository?.CurrentBranch ?? _localizationService.GetString("NoBranch");

    [ObservableProperty]
    public partial string SelectedRemoteName { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<GitRemote> Remotes { get; private set; }

    public ObservableCollection<RepositoryInfo> RecentRepositories { get; } = [];

    [ObservableProperty]
    public partial RepositoryInfo? SelectedRecentRepository { get; set; }

    [ObservableProperty]
    public partial string CurrentUserName { get; private set; }

    [ObservableProperty]
    public partial string? CurrentUserEmail { get; private set; }

    public Visibility UnsetUserNameVisibility => IsUnsetUser
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility GlobalUserNameVisibility => IsCurrentUserFromGlobalConfig
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility LocalUserNameVisibility => IsCurrentUserFromGlobalConfig || IsUnsetUser
        ? Visibility.Collapsed
        : Visibility.Visible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GlobalUserNameVisibility))]
    [NotifyPropertyChangedFor(nameof(LocalUserNameVisibility))]
    private partial bool IsCurrentUserFromGlobalConfig { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnsetUserNameVisibility))]
    [NotifyPropertyChangedFor(nameof(LocalUserNameVisibility))]
    private partial bool IsUnsetUser { get; set; }

    partial void OnCurrentRepositoryChanged(RepositoryInfo? value)
    {
        _messenger.Send(new RepositoryChangedMessage(value));
        CurrentRepositoryDisplayName = value is null
            ? _localizationService.GetString("NoRepositoryOpen")
            : value.Name;
        _ = LoadCurrentUserAsync(value);
    }

    partial void OnSelectedRecentRepositoryChanged(RepositoryInfo? value)
    {
        if (value is not null)
        {
            App.GetService<RepositoryViewModel>().OpenRecentRepositoryCommand.TryExecute(value);
            SelectedRecentRepository = null;
        }
    }

    public void SetCurrentRepository(RepositoryInfo repository, IReadOnlyList<RepositoryInfo> recentRepositories)
    {
        SelectedRemoteName = _localizationService.GetString("NoRemote");
        Remotes = [];

        CurrentRepository = repository;
        RecentRepositories.Clear();

        foreach (var recentRepository in recentRepositories)
        {
            RecentRepositories.Add(recentRepository);
        }

    }

    public void CloseCurrentRepository()
    {
        CurrentRepository = null;
        SelectedRemoteName = _localizationService.GetString("NoRemote");
        Remotes = [];
        _ = LoadCurrentUserAsync(null);
    }

    public void RefreshRecentRepositoriesForExecutionContext()
    {
        RecentRepositories.Clear();
        foreach (RepositoryInfo repository in _recentRepositoriesService.Load())
        {
            RecentRepositories.Add(repository);
        }
    }

    public void OpenLastRecentRepositoryIfEnabled()
    {
        if (_settingsService.Current.OpenLastRepositoryOnStartup && RecentRepositories.Count > 0)
        {
            App.GetService<RepositoryViewModel>().OpenRecentRepositoryCommand.TryExecute(RecentRepositories[0]);
        }
    }

    public void SelectRemote(string? remoteName)
    {
        SelectedRemoteName = remoteName ?? _localizationService.GetString("NoRemote");
    }

    public Task RefreshCurrentUserAsync()
    {
        return LoadCurrentUserAsync(CurrentRepository);
    }

    public async Task RefreshRemotesAsync()
    {
        RepositoryInfo? repository = CurrentRepository;
        if (repository is null)
        {
            Remotes = [];
            SelectRemote(null);
            return;
        }

        try
        {
            IReadOnlyList<GitRemote> remotes = await _gitService.GetRemotesAsync(repository);
            if (CurrentRepository != repository)
            {
                return;
            }

            Remotes = remotes;
            GitRemote? selectedRemote = ResolveSelectedRemote(remotes, SelectedRemoteName);
            SelectRemote(selectedRemote?.Name);
        }
        catch
        {
            if (CurrentRepository == repository)
            {
                Remotes = [];
                SelectRemote(null);
            }
        }
    }

    public void RequestChangesNavigation(string message, string? details = null)
    {
        _pendingChangesNotice = message;
        _pendingChangesNoticeDetails = details;
        RequestNavigation(AppNavigationTarget.Changes);
    }

    public GitRemote? ResolveSelectedRemote(IReadOnlyList<GitRemote> remotes, string? selectedName)
    {
        GitRemote? selected = remotes.FirstOrDefault(remote => remote.Name == selectedName);
        if (selected is not null || remotes.Count == 0)
        {
            return selected;
        }

        string? preferredName = CurrentRepository is { } repository
            ? _settingsService.GetDefaultRemoteName(repository)
            : null;
        return remotes.FirstOrDefault(remote => remote.Name == preferredName)
            ?? remotes.FirstOrDefault(remote => remote.Name == "origin")
            ?? remotes.FirstOrDefault();
    }

    public void CompleteRepositoryOpen(RepositoryInfo repository)
    {
        if (CurrentRepository != repository || !_settingsService.Current.FetchOnRepositoryOpen)
        {
            return;
        }

        OpeningSynchronizationRequested?.Invoke(this, (repository, _settingsService.Current.PullOnRepositoryOpen));
    }

    public async Task<bool> TryShowConflictWarningAsync(
        RepositoryInfo? repository,
        object source,
        GitCommandException exception)
    {
        if (repository is null || !ReferenceEquals(CurrentRepository, repository))
        {
            return false;
        }

        if (exception is GitRemoteOperationException
            { Kind: GitRemoteOperationErrorKind.HostKeyVerification
                or GitRemoteOperationErrorKind.Authentication
                or GitRemoteOperationErrorKind.CredentialManager
                or GitRemoteOperationErrorKind.NonFastForward
                or GitRemoteOperationErrorKind.AtomicNotSupported })
        {
            return false;
        }

        try
        {
            GitStatusSnapshot status = await _gitService.GetStatusAsync(repository);
            if (status.ConflictedChanges.Count == 0 || !ReferenceEquals(CurrentRepository, repository))
            {
                return false;
            }
        }
        catch (Exception statusException) when (statusException is GitCommandException
            or System.IO.IOException or UnauthorizedAccessException)
        {
            // A failed status check must not replace the original operation error.
            return false;
        }

        string message = _localizationService.GetString("GitOperationConflictsTitle")
            + Environment.NewLine
            + _localizationService.GetString("ConflictResolutionRequiredOnChangesPage");
        Receive(new AppNotificationMessage(
            source,
            AppNotificationSeverity.Warning,
            message,
            exception.Message,
            new RelayCommand(
                () =>
                {
                    if (ReferenceEquals(CurrentRepository, repository))
                    {
                        RequestChangesNavigation(message, exception.Message);
                    }
                },
                () => ReferenceEquals(CurrentRepository, repository)),
            _localizationService.GetString("OpenChangesForConflictsButtonText")));
        return true;
    }

    public void RequestNavigation(AppNavigationTarget target, object? parameter = null)
    {
        NavigationRequested?.Invoke(this, new NavigationRequestedEventArgs(target, parameter));
    }

    public bool TryConsumeChangesNotice(out string message, out string? details)
    {
        if (string.IsNullOrWhiteSpace(_pendingChangesNotice))
        {
            message = "";
            details = null;
            return false;
        }

        message = _pendingChangesNotice;
        details = _pendingChangesNoticeDetails;
        _pendingChangesNotice = null;
        _pendingChangesNoticeDetails = null;
        return true;
    }

    private async Task LoadCurrentUserAsync(RepositoryInfo? repository)
    {
        long loadVersion = ++_userIdentityLoadVersion;
        CurrentUserEmail = null;
        string name = "";
        bool isFromGlobalConfig = false;
        try
        {
            if (repository is not null)
            {
                name = await _gitService.Configuration.GetUserNameAsync(ConfigScope.Local, repository);
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                name = await _gitService.Configuration.GetUserNameAsync(ConfigScope.Global, null);
                isFromGlobalConfig = !string.IsNullOrWhiteSpace(name);
            }
        }
        catch
        { }

        string email = "";
        try
        {
            if (repository is not null)
            {
                email = await _gitService.Configuration.GetUserEmailAsync(ConfigScope.Local, repository);
            }

            if (string.IsNullOrWhiteSpace(email))
            {
                email = await _gitService.Configuration.GetUserEmailAsync(ConfigScope.Global, null);
            }
        }
        catch
        { }

        if (loadVersion != _userIdentityLoadVersion)
        {
            return;
        }

        IsCurrentUserFromGlobalConfig = isFromGlobalConfig;
        IsUnsetUser = string.IsNullOrWhiteSpace(name);
        CurrentUserName = IsUnsetUser ? _localizationService.GetString("NoUser") : name;
        CurrentUserEmail = string.IsNullOrWhiteSpace(email) ? null : email;
    }

    public void UpdateCurrentBranch(string branchName)
    {
        if (CurrentRepository is null)
        {
            return;
        }

        if (string.Equals(CurrentRepository.CurrentBranch, branchName, System.StringComparison.Ordinal))
        {
            return;
        }

        CurrentRepository.CurrentBranch = branchName;
        OnPropertyChanged(nameof(CurrentBranch));
    }

    public void UpdateCurrentRepositoryInfo(RepositoryInfo repository)
    {
        if (CurrentRepository is null || CurrentRepository.Path != repository.Path)
        {
            return;
        }

        bool branchChanged = !string.Equals(
            CurrentRepository.CurrentBranch,
            repository.CurrentBranch,
            System.StringComparison.Ordinal);

        CurrentRepository.Name = repository.Name;
        CurrentRepository.CurrentBranch = repository.CurrentBranch;
        CurrentRepository.CommonGitDirectory = repository.CommonGitDirectory;
        CurrentRepository.MainWorktreePath = repository.MainWorktreePath;
        CurrentRepository.IsMainWorktree = repository.IsMainWorktree;
        CurrentRepositoryDisplayName = repository.Name;
        if (branchChanged)
        {
            OnPropertyChanged(nameof(CurrentBranch));
        }
    }

    public void Receive(AppNotificationMessage message)
    {
        _notificationSource = message.Source;
        NotificationSeverity = message.Severity switch
        {
            AppNotificationSeverity.Success => InfoBarSeverity.Success,
            AppNotificationSeverity.Warning => InfoBarSeverity.Warning,
            AppNotificationSeverity.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };
        NotificationMessage = message.Message;
        NotificationDetails = message.Details;
        NotificationActionCommand = message.ActionCommand;
        NotificationActionText = message.ActionText;
        IsNotificationOpen = true;
    }

    public void Receive(ClearAppNotificationMessage message)
    {
        if (!ReferenceEquals(_notificationSource, message.Source))
        {
            return;
        }

        _notificationSource = null;
        IsNotificationOpen = false;
        NotificationMessage = "";
        NotificationDetails = "";
        NotificationActionCommand = null;
        NotificationActionText = null;
    }

    public void Receive(AppOperationMessage message)
    {
        if (message.IsRunning)
        {
            _activeOperations[message.Source] = new ActiveOperation(
                message.Message,
                message.CancelCommand,
                ++_operationSequence);
        }
        else
        {
            _activeOperations.Remove(message.Source);
        }

        ActiveOperation? operation = _activeOperations.Values.MaxBy(item => item.Sequence);
        IsOperationRunning = operation is not null;
        ProgressMessage = operation?.Message ?? "";
        OperationCancelCommand = operation?.CancelCommand;
    }

    [RelayCommand]
    private void OnCopyNotificationText(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            _clipboardService.SetText(text);
        }
    }

    [RelayCommand]
    private void OnRemoveRecentRepository(RepositoryInfo? repository)
    {
        if (repository is null)
        {
            return;
        }

        IReadOnlyList<RepositoryInfo> repositories = _recentRepositoriesService.Remove(repository);
        RecentRepositories.Clear();
        foreach (RepositoryInfo recentRepository in repositories)
        {
            RecentRepositories.Add(recentRepository);
        }
    }

    private sealed record ActiveOperation(
        string Message,
        ICommand? CancelCommand,
        long Sequence);
}
