using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using CommunityToolkit.Mvvm.Messaging;
using SimpleGit11.Extensions;
using SimpleGit11.Extensibility.Presentation;
using SimpleGit11.Models;
using SimpleGit11.Pages;
using SimpleGit11.Presentation.Execution;
using SimpleGit11.Presentation.Navigation;
using SimpleGit11.Presentation.Theming;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;
using SimpleGit11.Services.Execution;
using SimpleGit11.ViewModels;
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppExecutionContext = SimpleGit11.Services.Execution.ExecutionContext;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace SimpleGit11;

/// <summary>
/// An empty window that can be used on its own or navigated to within a Frame.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly HashSet<Type> TopLevelPageTypes =
    [
        typeof(RepositoryPage),
        typeof(ChangesPage),
        typeof(HistoryPage),
        typeof(BranchesPage),
        typeof(SynchronizationPage),
        typeof(SettingsPage)
    ];
    private const double ShortWindowHeight = 760;
    private const double TallWindowHeight = 820;
    private const double OneRecentRepositoryHeight = 56;
    private const double TwoRecentRepositoriesHeight = 112;
    private const double ThreeRecentRepositoriesHeight = 168;
    private const double PaneHeaderMenuMaxHeight = 480;
    private static readonly TimeSpan MinimumWindowInactiveDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AutomaticRefreshCooldown = TimeSpan.FromSeconds(10);
    private readonly ILocalizationService _localizationService;
    private readonly IExecutionContextService _executionContextService;
    private readonly IAsyncCommandExecutor _asyncCommandExecutor;
    private readonly IDialogService _dialogService;
    private readonly ExecutionContextShellCoordinator _executionContextCoordinator;
    private readonly ISettingsService _settingsService;
    private readonly IGitService _gitService;
    private readonly IGitOperationQueue _gitOperationQueue;
    private readonly PluginMenuHost _pluginMenuHost;
    private readonly TaskbarChangesBadge _taskbarChangesBadge;
    private readonly DispatcherQueueTimer _changesTimer;
    private readonly WindowActivationRefreshGate _activationRefreshGate = new(
        MinimumWindowInactiveDuration,
        AutomaticRefreshCooldown);
    private readonly SemaphoreSlim _pageRefreshSemaphore = new(1, 1);
    private bool _allowClose;
    private bool _isCloseInProgress;
    private bool _isRefreshingCurrentPage;
    private bool _isChangingExecutionContext;
    private bool _isSynchronizingNavigationSelection;
    private long _latestPageRefreshRequest;
    private long? _lastChangesPoll;
    private CancellationTokenSource? _changesPollCancellation;
    private CancellationTokenSource? _findCommitCancellation;
    private int _changedFileCount;
    private string? _changesWarning;
    private bool _isClosed;

    public MainWindowViewModel ViewModel { get; }

    public RepositoryViewModel RepositoryViewModel { get; }

    public BranchesViewModel BranchesViewModel { get; }
    public ChangesViewModel ChangesViewModel { get; }
    public SynchronizationViewModel SynchronizationViewModel { get; }

    public MainWindow(
        MainWindowViewModel viewModel,
        ILocalizationService localizationService,
        IAsyncCommandExecutor asyncCommandExecutor,
        IDialogService dialogService,
        IExecutionContextService executionContextService,
        ISettingsService settingsService,
        IGitService gitService,
        IGitOperationQueue gitOperationQueue,
        IMessenger messenger,
        IEnumerable<IMainMenuContribution> menuContributions,
        IAsyncCommandExceptionHandler exceptionHandler)
    {
        ViewModel = viewModel;
        _localizationService = localizationService;
        _executionContextService = executionContextService;
        _asyncCommandExecutor = asyncCommandExecutor;
        _dialogService = dialogService;
        _settingsService = settingsService;
        _gitService = gitService;
        _gitOperationQueue = gitOperationQueue;
        RepositoryViewModel = App.GetService<RepositoryViewModel>();
        BranchesViewModel = App.GetService<BranchesViewModel>();
        ChangesViewModel = App.GetService<ChangesViewModel>();
        SynchronizationViewModel = App.GetService<SynchronizationViewModel>();
        InitializeComponent();
        SetNavigationItemLabel(RepositoryNavigationItem, RepositoryNavigationLabel.Text);
        SetNavigationItemLabel(ChangesNavigationItem, ChangesNavigationLabel.Text);
        SetNavigationItemLabel(HistoryNavigationItem, HistoryNavigationLabel.Text);
        SetNavigationItemLabel(BranchesNavigationItem, BranchesNavigationLabel.Text);
        SynchronizationViewModel.InitializeDispatcherQueue(DispatcherQueue);
        SynchronizationViewModel.PropertyChanged += SynchronizationViewModel_PropertyChanged;
        UpdateSynchronizationNavigationDescription();
        _pluginMenuHost = new PluginMenuHost(
            ShellNavigation, menuContributions, asyncCommandExecutor, exceptionHandler);
        Closed += MainWindow_Closed;
        _executionContextCoordinator = new ExecutionContextShellCoordinator(
            executionContextService, DispatchExecutionContextAction, asyncCommandExecutor,
            ResetRepositoryForExecutionContext, () => RefreshCurrentPageAsync(),
            messenger, localizationService);
        _executionContextService.CurrentChanged += ExecutionContextService_CurrentChanged;
        ConfigureTitleBar();
        _taskbarChangesBadge = new(WinRT.Interop.WindowNative.GetWindowHandle(this),
            count => string.Format(_localizationService.GetString("TaskbarChangedFilesDescription"), count));
        ChangesViewModel.StatusRefreshed += ChangesViewModel_StatusRefreshed;
        _changesTimer = DispatcherQueue.CreateTimer();
        _changesTimer.Interval = TimeSpan.FromSeconds(1);
        _changesTimer.Tick += ChangesTimer_Tick;
        _gitOperationQueue.WorkingTreeMayHaveChanged += GitOperationQueue_WorkingTreeMayHaveChanged;
        _changesTimer.Start();
        UpdateExecutionContextChrome(_executionContextService.Current);
        AppWindow.Closing += AppWindow_Closing;
        SizeChanged += MainWindow_SizeChanged;
        UpdateRecentRepositoriesMaxHeight(Bounds.Height);
        RootLayout.ActualThemeChanged += RootLayout_ActualThemeChanged;
        ShellNavigation.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, OnPaneOpenChanged);
        UpdateNavigationPaneVisibility();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.NavigationRequested += ViewModel_NavigationRequested;
        ViewModel.OpeningSynchronizationRequested += ViewModel_OpeningSynchronizationRequested;
        Activated += MainWindow_Activated;
        NavigateToTopLevelPage(typeof(RepositoryPage));
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _changesTimer.Stop();
        _changesTimer.Tick -= ChangesTimer_Tick;
        _gitOperationQueue.WorkingTreeMayHaveChanged -= GitOperationQueue_WorkingTreeMayHaveChanged;
        _changesPollCancellation?.Cancel();
        _findCommitCancellation?.Cancel();
        _taskbarChangesBadge.Dispose();
        ChangesViewModel.StatusRefreshed -= ChangesViewModel_StatusRefreshed;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.NavigationRequested -= ViewModel_NavigationRequested;
        ViewModel.OpeningSynchronizationRequested -= ViewModel_OpeningSynchronizationRequested;
        SynchronizationViewModel.PropertyChanged -= SynchronizationViewModel_PropertyChanged;
        _executionContextService.CurrentChanged -= ExecutionContextService_CurrentChanged;
        _executionContextCoordinator.Dispose();
        _pluginMenuHost.Dispose();
    }

    private void ExecutionContextService_CurrentChanged(
        object? sender,
        ExecutionContextChangedEventArgs args)
    {
        DispatchExecutionContextAction(() =>
        {
            if (_executionContextService.Current.Id == args.Current.Id)
            {
                UpdateExecutionContextChrome(args.Current);
            }
        });
    }

    private void UpdateExecutionContextChrome(AppExecutionContext context)
    {
        (string titleBarText, string windowTitle) = ResolveExecutionContextTitles(
            context,
            ViewModel.AppName,
            ViewModel.CurrentRepository?.Name);
        ExecutionHostTitleTextBlock.Text = titleBarText;
        Title = _changedFileCount == 0 ? windowTitle : $"{windowTitle} · {_changedFileCount}";
    }

    private async void ChangesTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        _taskbarChangesBadge.Refresh();
        if (_settingsService.Current.CheckForChangesInBackground)
        {
            await PollChangesAsync();
        }
    }

    private void GitOperationQueue_WorkingTreeMayHaveChanged(object? sender, EventArgs args)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed) { return; }
            _lastChangesPoll = null;
            _changesPollCancellation?.Cancel();
            _ = PollChangesAsync();
            if (SynchronizationViewModel.Snapshot is not null)
            {
                _ = _asyncCommandExecutor.ExecuteAsync(SynchronizationViewModel.RefreshNavigationCountsAsync);
            }
        });
    }

    private void ChangesViewModel_StatusRefreshed(object? sender, GitStatusSnapshot snapshot)
    {
        if (_isClosed) { return; }

        // A pending background read must not overwrite the freshly loaded page status.
        _changesPollCancellation?.Cancel();
        _lastChangesPoll = Stopwatch.GetTimestamp();
        SetChangedFileCount(snapshot.ChangedFileCount, _executionContextService.Current, ViewModel.CurrentRepository);
        SetChangesWarning(snapshot.ConflictedChanges.Count > 0
            ? "GitOperationConflictsTitle"
            : ChangesViewModel.OperationState.Kind == GitOperationKind.None
                ? null : "ChangesNavigationOperationPending");
    }

    private async Task PollChangesAsync()
    {
        do
        {
            if (_isClosed || _changesPollCancellation is not null || ViewModel.CurrentRepository is not { } repository
                || (_lastChangesPoll is long lastPoll && Stopwatch.GetElapsedTime(lastPoll)
                    < TimeSpan.FromSeconds(_settingsService.Current.ChangesPollIntervalSeconds)))
            {
                return;
            }

            AppExecutionContext context = _executionContextService.Current;
            using CancellationTokenSource cancellation = new(TimeSpan.FromMinutes(1));
            _changesPollCancellation = cancellation;
            _lastChangesPoll = Stopwatch.GetTimestamp();
            try
            {
                (int count, bool hasConflicts) =
                    await _gitService.Status.GetWorkingTreeSummaryAsync(repository, cancellation.Token);
                if (IsCurrentPoll())
                {
                    SetChangedFileCount(count, context, repository);
                    if (hasConflicts)
                    {
                        SetChangesWarning("GitOperationConflictsTitle");
                    }
                    else
                    {
                        GitOperationState operation = await _gitService.Status.GetOperationStateAsync(
                            repository, cancellation.Token);
                        if (IsCurrentPoll())
                        {
                            SetChangesWarning(operation.Kind == GitOperationKind.None
                                ? null : "ChangesNavigationOperationPending");
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Debug.WriteLine(exception);
            }
            finally
            {
                _changesPollCancellation = null;
            }

            bool IsCurrentPoll() => !cancellation.IsCancellationRequested
                && ReferenceEquals(ViewModel.CurrentRepository, repository)
                && _executionContextService.Current == context;
        }
        while (_lastChangesPoll is null);
    }

    private void SetChangedFileCount(int count, AppExecutionContext context, RepositoryInfo? repository)
    {
        if (_changedFileCount == count)
        {
            return;
        }

        _changedFileCount = count;
        UpdateChangesNavigationIndicators();
        UpdateChangesNavigationName();
        UpdateExecutionContextChrome(context);
        string? worktree = repository is null || count == 0 ? null
            : context.IsLocal ? $"local\0{Path.TrimEndingDirectorySeparator(repository.Path).ToUpperInvariant()}"
            : $"{context.ProviderId}\0{context.ConnectionProfileId ?? context.Id.ToString()}\0{repository.Path.TrimEnd('/')}";
        _taskbarChangesBadge.Publish(worktree, count);
        _taskbarChangesBadge.Refresh();
    }

    private void SetChangesWarning(string? resourceKey)
    {
        string? warning = resourceKey is null ? null : _localizationService.GetString(resourceKey);
        if (_changesWarning == warning) { return; }

        _changesWarning = warning;
        UpdateChangesNavigationIndicators();
        ToolTipService.SetToolTip(ChangesNavigationItem, warning ?? ChangesNavigationLabel.Text);
        UpdateChangesNavigationName();
    }

    private void UpdateChangesNavigationIndicators()
    {
        bool isPaneOpen = ShellNavigation.IsPaneOpen;
        bool hasWarning = _changesWarning is not null;
        bool hasChanges = _changedFileCount > 0;
        ChangesNavigationIndicators.Visibility = isPaneOpen && (hasWarning || hasChanges)
            ? Visibility.Visible : Visibility.Collapsed;
        ChangesNavigationWarning.Visibility = hasWarning ? Visibility.Visible : Visibility.Collapsed;
        ChangesNavigationCount.Visibility = hasChanges ? Visibility.Visible : Visibility.Collapsed;
        ChangesNavigationCount.Value = _changedFileCount;

        ChangesNavigationItem.Icon = !isPaneOpen && hasWarning
            ? (IconElement)RootLayout.Resources["CompactChangesWarningIcon"]
            : ChangesNavigationIcon;
        if (!isPaneOpen && hasChanges)
        {
            ChangesNavigationItem.InfoBadge ??= new InfoBadge();
            ChangesNavigationItem.InfoBadge.Value = _changedFileCount;
        }
        else
        {
            ChangesNavigationItem.InfoBadge = null;
        }
    }

    private void UpdateChangesNavigationName()
    {
        string name = ChangesNavigationLabel.Text;
        if (_changesWarning is not null) { name += $" · {_changesWarning}"; }
        if (_changedFileCount > 0) { name += $" · {_changedFileCount}"; }
        AutomationProperties.SetName(ChangesNavigationItem, name);
    }

    private static void SetNavigationItemLabel(NavigationViewItem item, string label)
    {
        AutomationProperties.SetName(item, label);
        ToolTipService.SetToolTip(item, label);
    }

    private void SynchronizationViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SynchronizationViewModel.QuickSynchronizationDescription))
        {
            UpdateSynchronizationNavigationDescription();
        }
    }

    private void UpdateSynchronizationNavigationDescription()
    {
        string counts = SynchronizationViewModel.QuickSynchronizationDescription;
        string buttonLabel = _localizationService.GetString("QuickSynchronizeButtonLabel");
        string navigationLabel = SynchronizationNavigationLabel.Text;
        if (counts.Length > 0)
        {
            buttonLabel += $"\n{counts}";
            navigationLabel += $"\n{counts}";
        }
        AutomationProperties.SetName(QuickSynchronizeButton, buttonLabel);
        ToolTipService.SetToolTip(QuickSynchronizeButton, buttonLabel);
        SetNavigationItemLabel(SynchronizationNavigationItem, navigationLabel);
    }

    internal static (string TitleBarText, string WindowTitle) ResolveExecutionContextTitles(
        AppExecutionContext context,
        string appName,
        string? repositoryName)
    {
        return context.IsLocal
            ? (string.Empty, string.IsNullOrWhiteSpace(repositoryName) ? appName : repositoryName)
            : (context.DisplayMachineName, context.DisplayMachineName);
    }

    private void DispatchExecutionContextAction(Action action)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            action();
        }
        else
        {
            _ = DispatcherQueue.TryEnqueue(() => action());
        }
    }

    private void ResetRepositoryForExecutionContext()
    {
        _isChangingExecutionContext = true;
        try
        {
            RepositoryViewModel.CloseForExecutionContextChange();
            ViewModel.RefreshRecentRepositoriesForExecutionContext();
            if (!_executionContextService.Current.IsLocal)
            {
                ViewModel.OpenLastRecentRepositoryIfEnabled();
            }
        }
        finally
        {
            _isChangingExecutionContext = false;
        }
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        bool isActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_activationRefreshGate.OnActivationChanged(isActive, _settingsService.Current.RefreshOnWindowActivation))
        {
            _ = _asyncCommandExecutor.ExecuteAsync(
                RefreshCurrentPageAfterWindowActivationAsync);
        }
    }

    private void MainWindow_SizeChanged(object sender, WindowSizeChangedEventArgs e)
    {
        UpdateRecentRepositoriesMaxHeight(e.Size.Height);
    }

    private void UpdateRecentRepositoriesMaxHeight(double windowHeight)
    {
        RecentRepositoriesList.MaxHeight = windowHeight switch
        {
            < ShortWindowHeight => OneRecentRepositoryHeight,
            < TallWindowHeight => TwoRecentRepositoriesHeight,
            _ => ThreeRecentRepositoriesHeight
        };
    }

    private Task RefreshCurrentPageAfterWindowActivationAsync()
    {
        if (!_settingsService.Current.RefreshOnWindowActivation
            || ViewModel.CurrentRepository is null)
        {
            return Task.CompletedTask;
        }

        return RefreshCurrentPageAsync(refreshRepositoryIdentity: true);
    }

    private void AppWindow_Closing(
        AppWindow sender,
        AppWindowClosingEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }

        if (_isCloseInProgress)
        {
            args.Cancel = true;
            return;
        }

        AppSettings settings = _settingsService.Current;
        bool pushAll = settings.PushAllOnApplicationClose;
        RepositoryInfo? repository = ViewModel.CurrentRepository;
        bool shouldCheckPush = settings.PushOnApplicationClose && repository is not null
            && (pushAll || (!repository.IsDetachedHead && !string.IsNullOrWhiteSpace(repository.CurrentBranch)));
        bool confirmClose = ContentFrame.CurrentSourcePageType == typeof(CommitRangePage);
        if (!shouldCheckPush && !confirmClose)
        {
            return;
        }

        args.Cancel = true;
        _isCloseInProgress = true;
        _ = _asyncCommandExecutor.ExecuteAsync(async () =>
        {
            try
            {
                bool close = shouldCheckPush
                    ? await SynchronizationViewModel.ConfirmPushAndCloseAsync(
                        repository!, pushAll, () => ConfirmPushBeforeCloseAsync(repository!, pushAll),
                        confirmClose ? ConfirmCloseAsync : null)
                    : await ConfirmCloseAsync();

                if (close && (!shouldCheckPush || ViewModel.CurrentRepository == repository))
                {
                    _allowClose = true;
                    Close();
                }
            }
            finally
            {
                _isCloseInProgress = false;
            }
        });
    }

    private async Task<bool?> ConfirmPushBeforeCloseAsync(RepositoryInfo repository, bool pushAll)
    {
        ContentDialog dialog = new()
        {
            Style = (Style)Application.Current.Resources["ApplicationContentDialogStyle"],
            XamlRoot = RootLayout.XamlRoot,
            RequestedTheme = RootLayout.ActualTheme,
            Title = _localizationService.GetString("PushBeforeCloseDialogTitle"),
            Content = pushAll
                ? string.Format(_localizationService.GetString("PushAllBeforeCloseDialogMessage"), repository.Name)
                : string.Format(_localizationService.GetString("PushBranchBeforeCloseDialogMessage"),
                    repository.Name, repository.CurrentBranch),
            PrimaryButtonText = _localizationService.GetString("CloseApplicationYesButton"),
            SecondaryButtonText = _localizationService.GetString("CloseApplicationNoButton"),
            CloseButtonText = _localizationService.GetString("ConfirmationDialogCancelButton"),
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => true,
            ContentDialogResult.Secondary => false,
            _ => null
        };
    }

    private async Task<bool> ConfirmCloseAsync()
    {
        ContentDialog dialog = new()
        {
            Style = (Style)Application.Current.Resources["ApplicationContentDialogStyle"],
            XamlRoot = RootLayout.XamlRoot,
            RequestedTheme = RootLayout.ActualTheme,
            Title = _localizationService.GetString("CloseApplicationConfirmation"),
            PrimaryButtonText = _localizationService.GetString("CloseApplicationYesButton"),
            CloseButtonText = _localizationService.GetString("CloseApplicationNoButton"),
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void ViewModel_OpeningSynchronizationRequested(object? sender, (RepositoryInfo Repository, bool Pull) request)
    {
        _ = _asyncCommandExecutor.ExecuteAsync(
            () => SynchronizationViewModel.RefreshOnRepositoryOpenAsync(request.Repository, request.Pull));
    }

    private void ViewModel_NavigationRequested(object? sender, NavigationRequestedEventArgs e)
    {
        if (e.Target == AppNavigationTarget.CommitRange)
        {
            ContentFrame.Navigate(typeof(CommitRangePage), e.Parameter);
            UpdateBackNavigationState();
            return;
        }

        Type pageType = GetPageType(e.Target);
        bool refreshCurrentPage = (e.Target == AppNavigationTarget.Changes && ContentFrame.Content is ChangesPage)
            || (e.Target == AppNavigationTarget.Branches && ContentFrame.Content is BranchesPage && e.Parameter is GitCommitReference);
        NavigationViewItem? navigationItem = ShellNavigation.MenuItems
            .OfType<NavigationViewItem>()
            .Where(item => item.Tag is not PluginMenuItem)
            .FirstOrDefault(item => GetPageType(item.Tag) == pageType);
        if (navigationItem is not null)
        {
            _isSynchronizingNavigationSelection = true;
            try { ShellNavigation.SelectedItem = navigationItem; }
            finally { _isSynchronizingNavigationSelection = false; }
        }

        NavigateToTopLevelPage(pageType, e.Parameter);
        if (refreshCurrentPage)
        {
            _ = _asyncCommandExecutor.ExecuteAsync(
                () => RefreshCurrentPageAsync());
        }
    }

    private void OnPaneOpenChanged(DependencyObject sender, DependencyProperty dp)
    {
        UpdateNavigationPaneVisibility();
    }

    private void UpdateNavigationPaneVisibility()
    {
        bool isPaneOpen = ShellNavigation.IsPaneOpen;
        PaneFooterContent.Visibility = isPaneOpen ? Visibility.Visible : Visibility.Collapsed;
        Visibility actionVisibility = isPaneOpen && ViewModel.ShowNavigationQuickActions
            ? Visibility.Visible
            : Visibility.Collapsed;
        OpenRepositoryFolderButton.Visibility = actionVisibility;
        QuickCommitButton.Visibility = actionVisibility;
        FindCommitButton.Visibility = actionVisibility;
        BranchQuickActions.Visibility = actionVisibility;
        QuickSynchronizeButton.Visibility = actionVisibility;
        UpdateChangesNavigationIndicators();
    }

    private void FindCommitMenuItem_Click(object sender, RoutedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && ViewModel.CurrentRepository is not null)
            {
                FindCommitFlyout.ShowAt(HistoryNavigationItem);
            }
        });
    }

    private void FindCommitFlyout_Opened(object sender, object e) =>
        FindCommitQuery.Focus(FocusState.Programmatic);

    private void FindCommitFlyout_Closed(object sender, object e)
    {
        FindCommitQuery.Text = "";
        ResetFindCommitResults();
    }

    private void FindCommitQuery_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) { ResetFindCommitResults(); }
    }

    private void ResetFindCommitResults()
    {
        _findCommitCancellation?.Cancel();
        FindCommitResults.ItemsSource = null;
        SetFindCommitStatus("");
    }

    private void SetFindCommitStatus(string text)
    {
        FindCommitStatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        FindCommitStatusText.Text = text;
    }

    private async void FindCommitQuery_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e)
    {
        ResetFindCommitResults();
        if (ViewModel.CurrentRepository is not { } repository || string.IsNullOrWhiteSpace(e.QueryText)) { return; }

        AppExecutionContext context = _executionContextService.Current;
        using CancellationTokenSource cancellation = new();
        _findCommitCancellation = cancellation;
        SetFindCommitStatus(_localizationService.GetString("FindCommitProgress"));
        try
        {
            IReadOnlyList<GitCommit> commits = await _gitService.History.FindCommitsAsync(
                repository, e.QueryText, cancellation.Token);
            if (cancellation.IsCancellationRequested || !ReferenceEquals(repository, ViewModel.CurrentRepository)
                || _executionContextService.Current != context)
            {
                return;
            }

            FindCommitResults.ItemsSource = commits;
            FindCommitResults.SelectedIndex = commits.Count > 0 ? 0 : -1;
            SetFindCommitStatus(commits.Count == 0 ? _localizationService.GetString("FindCommitNoResults") : "");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is GitCommandException or IOException or Win32Exception)
        {
            Debug.WriteLine(exception);
            if (!cancellation.IsCancellationRequested)
            {
                SetFindCommitStatus(_localizationService.GetString("FindCommitFailed"));
            }
        }
        finally
        {
            if (ReferenceEquals(_findCommitCancellation, cancellation)) { _findCommitCancellation = null; }
        }
    }

    private void FindCommitResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        bool hasSelection = FindCommitResults.SelectedItem is GitCommit;
        CopyFoundCommitHashButton.IsEnabled = hasSelection;
        OpenFoundCommitButton.IsEnabled = hasSelection;
    }

    private void CopyFoundCommitHashButton_Click(object sender, RoutedEventArgs e)
    {
        if (FindCommitResults.SelectedItem is GitCommit commit)
        {
            App.GetService<IClipboardService>().SetText(commit.Hash);
            SetFindCommitStatus(_localizationService.GetString("FindCommitHashCopied"));
        }
    }

    private void OpenFoundCommitButton_Click(object sender, RoutedEventArgs e)
    {
        if (FindCommitResults.SelectedItem is not GitCommit commit) { return; }

        FindCommitFlyout.Hide();
        NavigateToTopLevelPage(typeof(HistoryPage));
        ContentFrame.Navigate(typeof(CommitRangePage),
            new CommitDiffNavigationArgs(commit.Title, commit.ShortHash, commit, ShowCommitDetails: true));
    }

    private async void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ShowNavigationQuickActions))
        {
            UpdateNavigationPaneVisibility();
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.CurrentRepository))
        {
            _changesPollCancellation?.Cancel();
            _lastChangesPoll = null;
            SetChangedFileCount(0, _executionContextService.Current, null);
            SetChangesWarning(null);
            FindCommitFlyout.Hide();
        }

        if (e.PropertyName is nameof(MainWindowViewModel.CurrentRepository)
            or nameof(MainWindowViewModel.CurrentRepositoryDisplayName))
        {
            UpdateExecutionContextChrome(_executionContextService.Current);
        }

        if (_isChangingExecutionContext)
        {
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.CurrentRepository))
        {
            RepositoryInfo? repository = ViewModel.CurrentRepository;
            await ViewModel.RefreshRemotesAsync();
            if (repository is not null && ReferenceEquals(ViewModel.CurrentRepository, repository)
                && !_settingsService.Current.FetchOnRepositoryOpen && ContentFrame.Content is not SynchronizationPage)
            {
                _ = _asyncCommandExecutor.ExecuteAsync(SynchronizationViewModel.RefreshNavigationCountsAsync);
            }
            if (ContentFrame.Content is not SynchronizationPage || ViewModel.CurrentRepository is null
                || !_settingsService.Current.FetchOnRepositoryOpen)
            {
                await RefreshCurrentPageAsync();
            }
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.CurrentBranch)
            && ContentFrame.Content is not BranchesPage
            && !_isRefreshingCurrentPage)
        {
            await RefreshCurrentPageAsync();
        }
    }

    private void RepositoryPaneHeaderButton_Click(object sender, RoutedEventArgs e)
    {
        WorktreeViewItem[] worktrees = RepositoryViewModel.Worktrees.ToArray();
        RepositoryInfo[] repositories = RepositoryViewModel.FoundRepositories.ToArray();
        if (worktrees.Length == 0 && repositories.Length == 0)
        {
            return;
        }

        MenuFlyout flyout = CreateScrollablePaneHeaderMenu();

        foreach (WorktreeViewItem worktree in worktrees)
        {
            MenuFlyoutItem item = new()
            {
                Text = $"{worktree.Name} — {worktree.ReferenceText}",
                Tag = worktree,
                IsEnabled = worktree.CanOpen,
                Icon = worktree.Worktree.IsCurrent ? new SymbolIcon(Symbol.Accept) : null
            };
            ToolTipService.SetToolTip(
                item,
                string.Format(_localizationService.GetString("WorktreeMenuItemToolTip"), worktree.Path));
            item.Click += WorktreeMenuFlyoutItem_Click;
            flyout.Items.Add(item);
        }

        if (worktrees.Length > 0)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        foreach (RepositoryInfo repository in repositories)
        {
            MenuFlyoutItem item = new()
            {
                Text = repository.Name,
                Tag = repository
            };
            ToolTipService.SetToolTip(
                item,
                string.Format(_localizationService.GetString("RepositoryMenuItemToolTip"), repository.Path));
            item.Click += FoundRepositoryMenuFlyoutItem_Click;
            flyout.Items.Add(item);
        }

        flyout.ShowAt(RepositoryPaneHeaderButton);
    }

    private static MenuFlyout CreateScrollablePaneHeaderMenu()
    {
        return new MenuFlyout
        {
            MenuFlyoutPresenterStyle = new Style(typeof(MenuFlyoutPresenter))
            {
                Setters =
                {
                    new Setter(FrameworkElement.MaxHeightProperty, PaneHeaderMenuMaxHeight)
                }
            }
        };
    }

    private async void RemotePaneHeaderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentRepository is null)
        {
            return;
        }

        await ViewModel.RefreshRemotesAsync();
        if (ViewModel.Remotes.Count == 0)
        {
            return;
        }

        MenuFlyout flyout = new();
        foreach (GitRemote remote in ViewModel.Remotes)
        {
            bool isSelected = string.Equals(remote.Name, ViewModel.SelectedRemoteName, StringComparison.Ordinal);
            MenuFlyoutItem item = new()
            {
                Text = remote.Name,
                Tag = remote,
                IsEnabled = !isSelected,
                Icon = isSelected ? new SymbolIcon(Symbol.Accept) : null
            };
            ToolTipService.SetToolTip(item, remote.DisplayUrl);
            item.Click += RemoteMenuFlyoutItem_Click;
            flyout.Items.Add(item);
        }

        flyout.ShowAt(RemotePaneHeaderButton);
    }

    private void WorktreeMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: WorktreeViewItem worktree }
            && worktree.OpenCommand.CanExecute(null))
        {
            worktree.OpenCommand.TryExecute();
        }
    }

    private async void RemoteMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: GitRemote remote }
            || string.Equals(remote.Name, ViewModel.SelectedRemoteName, StringComparison.Ordinal))
        {
            return;
        }

        ViewModel.SelectRemote(remote.Name);
        if (ContentFrame.Content is not SynchronizationPage)
        {
            _ = _asyncCommandExecutor.ExecuteAsync(SynchronizationViewModel.RefreshNavigationCountsAsync);
        }
        await RefreshCurrentPageFromSelectedRemoteAsync();
    }

    private async void BranchPaneHeaderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentRepository is null)
        {
            return;
        }

        GitBranch[] branches = BranchesViewModel.Branches.ToArray();
        if (branches.Length == 0)
        {
            await BranchesViewModel.RefreshBranchesLocalAsync();
            branches = BranchesViewModel.Branches.ToArray();
        }

        if (branches.Length == 0)
        {
            return;
        }

        MenuFlyout flyout = CreateScrollablePaneHeaderMenu();
        foreach (GitBranch branch in branches)
        {
            MenuFlyoutItem item = new()
            {
                Text = branch.Name,
                Tag = branch,
                IsEnabled = !branch.IsCurrent,
                Icon = branch.IsCurrent ? new SymbolIcon(Symbol.Accept) : null
            };
            item.Click += LocalBranchMenuFlyoutItem_Click;
            flyout.Items.Add(item);
        }

        flyout.ShowAt(BranchPaneHeaderButton);
    }

    private void FoundRepositoryMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: RepositoryInfo repository }
            && RepositoryViewModel.OpenFoundRepositoryCommand.CanExecute(repository))
        {
            RepositoryViewModel.OpenFoundRepositoryCommand.TryExecute(repository);
        }
    }

    private void LocalBranchMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: GitBranch branch }
            && BranchesViewModel.CheckoutContextBranchCommand.CanExecute(branch))
        {
            BranchesViewModel.CheckoutContextBranchCommand.TryExecute(branch);
        }
    }

    private async Task RefreshCurrentPageAsync(bool refreshRepositoryIdentity = false)
    {
        object? requestedPage = ContentFrame.Content;
        long requestId = Interlocked.Increment(ref _latestPageRefreshRequest);
        await _pageRefreshSemaphore.WaitAsync();
        try
        {
            if (requestId != Volatile.Read(ref _latestPageRefreshRequest)
                || !ReferenceEquals(requestedPage, ContentFrame.Content)
                || requestedPage is not IPageRefreshTarget refreshTarget)
            {
                return;
            }

            _isRefreshingCurrentPage = true;
            if (refreshRepositoryIdentity
                && requestedPage is not RepositoryPage)
            {
                await RepositoryViewModel.RefreshCurrentRepositoryIdentityAsync();
            }

            if (requestId != Volatile.Read(ref _latestPageRefreshRequest)
                || !ReferenceEquals(requestedPage, ContentFrame.Content)) { return; }
            await refreshTarget.RefreshAsync();
        }
        finally
        {
            _isRefreshingCurrentPage = false;
            _pageRefreshSemaphore.Release();
        }
    }

    private Task RefreshCurrentPageFromSelectedRemoteAsync()
    {
        return ContentFrame.Content is IRemoteSelectionRefreshPage refreshPage
            ? refreshPage.RefreshSelectedRemoteAsync()
            : Task.CompletedTask;
    }

    private void ConfigureTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        UpdateTitleBarButtonColors();

        // Установка иконки в заголовке окна
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            IntPtr hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WindowId wndId = Win32Interop.GetWindowIdFromWindow(hWnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(wndId);

            appWindow.SetIcon(@"Assets\AppIcon.ico");
        }
    }

    private void RootLayout_ActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateTitleBarButtonColors();
    }

    private void UpdateTitleBarButtonColors()
    {
        var foreground = ThemeResourceResolver.GetColor("TitleBarButtonForegroundBrush");
        var inactiveForeground = ThemeResourceResolver.GetColor("TitleBarButtonInactiveForegroundBrush");
        var hoverBackground = ThemeResourceResolver.GetColor("TitleBarButtonHoverBackgroundBrush");
        var pressedBackground = ThemeResourceResolver.GetColor("TitleBarButtonPressedBackgroundBrush");

        AppWindow.TitleBar.ButtonForegroundColor = foreground;
        AppWindow.TitleBar.ButtonHoverForegroundColor = foreground;
        AppWindow.TitleBar.ButtonPressedForegroundColor = foreground;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = inactiveForeground;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = hoverBackground;
        AppWindow.TitleBar.ButtonPressedBackgroundColor = pressedBackground;
    }

    private void ShellNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isSynchronizingNavigationSelection)
        {
            return;
        }

        if (args.IsSettingsSelected)
        {
            NavigateToTopLevelPage(typeof(SettingsPage));
            return;
        }

        if (args.SelectedItemContainer is not NavigationViewItem selectedItem)
        {
            return;
        }

        if (selectedItem.Tag is PluginMenuItem)
        {
            return;
        }

        NavigateToTopLevelPage(GetPageType(selectedItem.Tag));
    }

    private void ShellNavigation_ItemInvoked(
        NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        if (_pluginMenuHost.TryInvoke(args.InvokedItemContainer))
        {
            return;
        }

        if (args.InvokedItemContainer is NavigationViewItem navigationItem
            && string.Equals(navigationItem.Tag as string, "About", StringComparison.Ordinal))
        {
            _ = _asyncCommandExecutor.ExecuteAsync(_dialogService.ShowAboutAsync);
        }
    }

    private static Type GetPageType(object? navigationTag)
    {
        return navigationTag switch
        {
            "Repository" => typeof(RepositoryPage),
            "Changes" => typeof(ChangesPage),
            "History" => typeof(HistoryPage),
            "Branches" => typeof(BranchesPage),
            "Synchronization" => typeof(SynchronizationPage),
            _ => typeof(RepositoryPage)
        };
    }

    private static Type GetPageType(AppNavigationTarget navigationTarget)
    {
        return navigationTarget switch
        {
            AppNavigationTarget.Changes => typeof(ChangesPage),
            AppNavigationTarget.History => typeof(HistoryPage),
            AppNavigationTarget.Branches => typeof(BranchesPage),
            AppNavigationTarget.Synchronization => typeof(SynchronizationPage),
            AppNavigationTarget.Settings => typeof(SettingsPage),
            _ => typeof(RepositoryPage)
        };
    }

    private void NavigateToTopLevelPage(Type pageType, object? parameter = null)
    {
        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType, parameter);
        }
        else if (ContentFrame.Content is BranchesPage branchesPage && parameter is GitCommitReference reference)
        {
            branchesPage.RequestReferenceSelection(reference);
        }

        UpdateBackNavigationState();
    }

    private void ShellNavigation_BackRequested(
        NavigationView sender,
        NavigationViewBackRequestedEventArgs args)
    {
        NavigateBack();
    }

    private void BackKeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ContentFrame.CanGoBack)
        {
            return;
        }

        NavigateBack();
        args.Handled = true;
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        Type? selectedTopLevelPageType = NavigationSelectionResolver.ResolveTopLevelPage(
            e.SourcePageType,
            ContentFrame.BackStack.Select(entry => entry.SourcePageType),
            TopLevelPageTypes);
        NavigationViewItem? navigationItem = selectedTopLevelPageType == typeof(SettingsPage)
            ? ShellNavigation.SettingsItem as NavigationViewItem
            : ShellNavigation.MenuItems
                .OfType<NavigationViewItem>()
                .Where(item => item.Tag is not PluginMenuItem)
                .FirstOrDefault(item => GetPageType(item.Tag) == selectedTopLevelPageType);
        if (navigationItem is not null
            && !ReferenceEquals(ShellNavigation.SelectedItem, navigationItem))
        {
            _isSynchronizingNavigationSelection = true;
            try
            {
                ShellNavigation.SelectedItem = navigationItem;
            }
            finally
            {
                _isSynchronizingNavigationSelection = false;
            }
        }

        UpdateBackNavigationState();
        // Returning to cached history preserves loaded pages, selection, and the diff.
        if (e.NavigationMode == NavigationMode.Back && ContentFrame.Content is HistoryPage) { return; }
        if (e.NavigationMode == NavigationMode.New && e.SourcePageType == typeof(SynchronizationPage)
            && e.Parameter is RepositoryInfo repository && ViewModel.CurrentRepository == repository)
        {
            return;
        }
        _ = _asyncCommandExecutor.ExecuteAsync(
            () => RefreshCurrentPageAsync(refreshRepositoryIdentity: true));
    }

    private void NavigateBack()
    {
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
        }
    }

    private void UpdateBackNavigationState()
    {
        ShellNavigation.IsBackEnabled = ContentFrame.CanGoBack;
    }

}
