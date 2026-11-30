using SimpleGit11.Extensions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using SimpleGit11.Messages;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;
using SimpleGit11.Services.Execution;

namespace SimpleGit11.ViewModels;

public sealed partial class SettingsViewModel : AppNotificationViewModelBase, IRecipient<RepositoryChangedMessage>
{
    private readonly IAsyncCommandExecutor _asyncCommandExecutor;
    private readonly MainWindowViewModel _mainWindowViewModel;
    private readonly IThemeService _themeService;
    private readonly ILocalizationService _localizationService;
    private readonly IGitService _gitService;
    private readonly ISettingsService _settingsService;
    private readonly IMessenger _messenger;
    private readonly IDialogService _dialogService;
    private readonly IExecutionContextService _executionContextService;
    private readonly IOpenSshService _openSshService;
    private readonly IClipboardService _clipboardService;
    private readonly ICredentialManagerLauncher _credentialManagerLauncher;
    private GitPullSettings? _savedGlobalPullSettings;
    private GitPullSettings? _savedRepositoryPullSettings;
    private string? _unmanagedRepositorySshCommand;
    private bool _isInitializing = true;
    private readonly Dictionary<string, string> _loadedGitValues = [];
    private Guid? _loadedContext;
    private RepositoryInfo? _loadedRepository;
    private RepositoryInfo? _defaultRemoteOptionsRepository;
    private ConfigOption? _selectedDefaultRemote;
    public SettingsViewModel(
        MainWindowViewModel mainWindowViewModel,
        IThemeService themeService,
        ILocalizationService localizationService,
        ISettingsService settingsService,
        IGitService gitService,
        IDialogService dialogService,
        IExecutionContextService executionContextService,
        IMessenger messenger,
        IAsyncCommandExecutor asyncCommandExecutor,
        IOpenSshService openSshService,
        IClipboardService clipboardService,
        ICredentialManagerLauncher credentialManagerLauncher)
        : base(messenger)
    {
        _mainWindowViewModel = mainWindowViewModel;
        _themeService = themeService;
        _localizationService = localizationService;
        _settingsService = settingsService;
        _messenger = messenger;
        _gitService = gitService;
        _dialogService = dialogService;
        _executionContextService = executionContextService;
        _openSshService = openSshService;
        _clipboardService = clipboardService;
        _credentialManagerLauncher = credentialManagerLauncher;
        _asyncCommandExecutor = asyncCommandExecutor
            ?? throw new ArgumentNullException(nameof(asyncCommandExecutor));
        ThemeOptions =
        [
            new(AppThemeMode.System, _localizationService.GetString("ThemeNameSystem")),
            new(AppThemeMode.Light, _localizationService.GetString("ThemeNameLight")),
            new(AppThemeMode.Dark, _localizationService.GetString("ThemeNameDark"))
        ];
        SelectedTheme = ThemeOptions.First(option => option.Value == _themeService.CurrentTheme);
        LanguageOptions =
        [
            new(AppLanguage.System, _localizationService.GetString("LanguageSystem")),
            new(AppLanguage.English, _localizationService.GetString("LanguageEnglish")),
            new(AppLanguage.Russian, _localizationService.GetString("LanguageRussian"))
        ];
        SelectedLanguage = LanguageOptions.First(option => option.Value == _localizationService.CurrentLanguage);
        EditorFontFamilyOptions =
        [
            "Consolas",
            "Cascadia Mono",
            "Courier New"
        ];
        SelectedEditorFontFamily = EditorFontFamilyOptions.Contains(
            _settingsService.Current.EditorFontFamily,
            StringComparer.Ordinal)
                ? _settingsService.Current.EditorFontFamily
                : AppSettings.DefaultEditorFontFamily;
        EditorFontSize = _settingsService.Current.EditorFontSize;
        EditorLineSpacing = _settingsService.Current.EditorLineSpacing;
        RecentRepositoriesCount = _settingsService.Current.RecentRepositoriesCount;
        OpenLastRepositoryOnStartup = _settingsService.Current.OpenLastRepositoryOnStartup;
        FetchOnRepositoryOpen = _settingsService.Current.FetchOnRepositoryOpen;
        PullOnRepositoryOpen = _settingsService.Current.PullOnRepositoryOpen;
        PushOnApplicationClose = _settingsService.Current.PushOnApplicationClose;
        PushAllOnApplicationClose = _settingsService.Current.PushAllOnApplicationClose;
        RefreshOnWindowActivation = _settingsService.Current.RefreshOnWindowActivation;
        CheckForChangesInBackground = _settingsService.Current.CheckForChangesInBackground;
        ChangesPollIntervalSeconds = _settingsService.Current.ChangesPollIntervalSeconds;
        ShowFileFolders = _settingsService.Current.ShowFileFolders;
        ShowNavigationQuickActions = _settingsService.Current.ShowNavigationQuickActions;
        RepositoryUserName = "";
        GlobalRepositoryUserName = "";
        RepositoryEmail = "";
        GlobalRepositoryEmail = "";
        InitialBranchName = "";
        GlobalPushDefaultRemote = "";
        SshCommand = "";
        RepositorySshKeyPath = "";
        RepositoryPushDefaultRemote = "";
        RepositorySettingsStatus = "";
        GlobalUrlRewrites = [];
        SshIdentities = [];
        FileModeOptions =
        [
            new(null, _localizationService.GetString("FileModeNotSetOption")),
            new("true", _localizationService.GetString("FileModeTrueOption")),
            new("false", _localizationService.GetString("FileModeFalseOption"))
        ];
        SelectedGlobalFileMode = FileModeOptions[0];
        SelectedRepositoryFileMode = FileModeOptions[0];
        GlobalPullRebaseOptions = CreatePullRebaseOptions();
        GlobalPullFastForwardOptions = CreatePullFastForwardOptions();
        RepositoryPullRebaseOptions = CreatePullRebaseOptions();
        RepositoryPullFastForwardOptions = CreatePullFastForwardOptions();
        SelectedGlobalPullRebase = GlobalPullRebaseOptions[0];
        SelectedGlobalPullFastForward = GlobalPullFastForwardOptions[0];
        SelectedRepositoryPullRebase = RepositoryPullRebaseOptions[0];
        SelectedRepositoryPullFastForward = RepositoryPullFastForwardOptions[0];
        UpdateDefaultRemoteOptions(_mainWindowViewModel.CurrentRepository);
        _messenger.Register<RepositoryChangedMessage>(this);
        _isInitializing = false;

    }

    public ObservableCollection<DisplayOption<AppThemeMode>> ThemeOptions { get; }

    [ObservableProperty]
    public partial IReadOnlyList<ConfigOption> DefaultRemoteOptions { get; private set; } = [];

    public ConfigOption? SelectedDefaultRemote
    {
        get => _selectedDefaultRemote;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedDefaultRemote)
                || _defaultRemoteOptionsRepository is not { } repository
                || _mainWindowViewModel.CurrentRepository != repository
                || !DefaultRemoteOptions.Any(option => ReferenceEquals(option, value)))
            {
                return;
            }

            _settingsService.SetDefaultRemoteName(repository, value.Value);
            SetProperty(ref _selectedDefaultRemote, value);
        }
    }

    public void Receive(RepositoryChangedMessage message)
    {
        UpdateDefaultRemoteOptions(message.Repository);
        OnPropertyChanged(nameof(RepositorySettingsTitle));
    }

    private void UpdateDefaultRemoteOptions(RepositoryInfo? repository)
    {
        _defaultRemoteOptionsRepository = null;
        ConfigOption none = new(null, _localizationService.GetString("DefaultRemoteNoneOption"));
        IReadOnlyList<GitRemote> remotes = repository is null ? [] : _mainWindowViewModel.Remotes;
        string? storedName = repository is null || remotes.Count == 0
            ? null
            : _settingsService.GetDefaultRemoteName(repository);
        DefaultRemoteOptions = [none, .. remotes.Select(remote => new ConfigOption(remote.Name, remote.Name))];
        _selectedDefaultRemote = DefaultRemoteOptions.FirstOrDefault(option => option.Value == storedName) ?? none;
        OnPropertyChanged(nameof(SelectedDefaultRemote));
        _defaultRemoteOptionsRepository = repository;
    }

    [ObservableProperty]
    public partial bool FetchOnRepositoryOpen { get; set; }

    [ObservableProperty]
    public partial bool PullOnRepositoryOpen { get; set; }

    [ObservableProperty]
    public partial bool PushOnApplicationClose { get; set; }

    [ObservableProperty]
    public partial bool PushAllOnApplicationClose { get; set; }

    [ObservableProperty]
    public partial bool RefreshOnWindowActivation { get; set; }

    [ObservableProperty]
    public partial bool CheckForChangesInBackground { get; set; }

    [ObservableProperty]
    public partial double ChangesPollIntervalSeconds { get; set; }

    public int MinimumChangesPollIntervalSeconds => AppSettings.MinimumChangesPollIntervalSeconds;

    public int MaximumChangesPollIntervalSeconds => AppSettings.MaximumChangesPollIntervalSeconds;

    partial void OnCheckForChangesInBackgroundChanged(bool value)
    {
        if (!_isInitializing)
        {
            _settingsService.SetCheckForChangesInBackground(value);
        }
    }

    partial void OnChangesPollIntervalSecondsChanged(double value)
    {
        if (!_isInitializing && double.IsFinite(value))
        {
            int seconds = (int)Math.Round(Math.Clamp(
                value, MinimumChangesPollIntervalSeconds, MaximumChangesPollIntervalSeconds));
            if (value != seconds)
            {
                ChangesPollIntervalSeconds = seconds;
                return;
            }

            _settingsService.SetChangesPollIntervalSeconds(seconds);
        }
    }

    [ObservableProperty]
    public partial bool ShowFileFolders { get; set; }

    partial void OnShowFileFoldersChanged(bool oldValue, bool newValue)
    {
        if (_isInitializing) { return; }
        _settingsService.SetShowFileFolders(newValue);
        _messenger.Send(new PropertyChangedMessage<bool>(this, nameof(AppSettings.ShowFileFolders), oldValue, newValue));
    }

    [ObservableProperty]
    public partial bool ShowNavigationQuickActions { get; set; }

    partial void OnShowNavigationQuickActionsChanged(bool oldValue, bool newValue)
    {
        if (_isInitializing) { return; }
        _settingsService.SetShowNavigationQuickActions(newValue);
        _messenger.Send(new PropertyChangedMessage<bool>(
            this, nameof(AppSettings.ShowNavigationQuickActions), oldValue, newValue));
    }

    [ObservableProperty]
    public partial double RecentRepositoriesCount { get; set; }

    [ObservableProperty]
    public partial bool OpenLastRepositoryOnStartup { get; set; }

    partial void OnRecentRepositoriesCountChanged(double value)
    {
        if (!_isInitializing && !double.IsNaN(value))
        {
            _settingsService.SetRecentRepositoriesCount((int)value);
            _mainWindowViewModel.RefreshRecentRepositoriesForExecutionContext();
        }
    }

    partial void OnOpenLastRepositoryOnStartupChanged(bool value)
    {
        if (!_isInitializing)
        {
            _settingsService.SetOpenLastRepositoryOnStartup(value);
        }
    }

    partial void OnFetchOnRepositoryOpenChanged(bool value)
    {
        if (!_isInitializing)
        {
            _settingsService.SetFetchOnRepositoryOpen(value);
        }
    }

    partial void OnPullOnRepositoryOpenChanged(bool value)
    {
        if (!_isInitializing)
        {
            _settingsService.SetPullOnRepositoryOpen(value);
        }
    }

    partial void OnPushOnApplicationCloseChanged(bool value)
    {
        if (!_isInitializing)
        {
            _settingsService.SetPushOnApplicationClose(value);
        }
    }

    partial void OnPushAllOnApplicationCloseChanged(bool value)
    {
        if (!_isInitializing)
        {
            _settingsService.SetPushAllOnApplicationClose(value);
        }
    }

    partial void OnRefreshOnWindowActivationChanged(bool value)
    {
        if (!_isInitializing)
        {
            _settingsService.SetRefreshOnWindowActivation(value);
        }
    }

    public ObservableCollection<DisplayOption<AppLanguage>> LanguageOptions { get; }
    public ObservableCollection<string> EditorFontFamilyOptions { get; }
    public sealed record ConfigOption(string? Value, string DisplayName);

    public IReadOnlyList<ConfigOption> FileModeOptions { get; }

    [ObservableProperty]
    public partial ConfigOption SelectedGlobalFileMode { get; set; }

    [ObservableProperty]
    public partial ConfigOption SelectedRepositoryFileMode { get; set; }

    [ObservableProperty]
    public partial bool IsGlobalFileModeLoaded { get; private set; }

    [ObservableProperty]
    public partial bool IsRepositoryFileModeLoaded { get; private set; }

    public ObservableCollection<ConfigOption> GlobalPullRebaseOptions { get; }
    public ObservableCollection<ConfigOption> GlobalPullFastForwardOptions { get; }
    public ObservableCollection<ConfigOption> RepositoryPullRebaseOptions { get; }
    public ObservableCollection<ConfigOption> RepositoryPullFastForwardOptions { get; }

    [ObservableProperty]
    public partial ConfigOption SelectedGlobalPullRebase { get; set; }

    [ObservableProperty]
    public partial ConfigOption SelectedGlobalPullFastForward { get; set; }

    [ObservableProperty]
    public partial ConfigOption SelectedRepositoryPullRebase { get; set; }

    [ObservableProperty]
    public partial ConfigOption SelectedRepositoryPullFastForward { get; set; }

    [ObservableProperty]
    public partial bool IsGlobalPullSettingsLoaded { get; private set; }

    [ObservableProperty]
    public partial bool IsRepositoryPullSettingsLoaded { get; private set; }

    public string GlobalGitSettingsTitle => string.Format(
        _localizationService.GetString("GlobalGitSettingsTitleFormat"),
        _executionContextService.Current.DisplayMachineName);

    public string RepositorySettingsTitle => _mainWindowViewModel.CurrentRepository is { } repository
        ? string.Format(_localizationService.GetString("RepositorySettingsTitleFormat"), repository.Name)
        : _localizationService.GetString("NoRepositoryOpen");

    public string SshSettingsTitle => string.Format(
        _localizationService.GetString("SshSettingsTitleFormat"),
        _executionContextService.Current.DisplayMachineName);

    [ObservableProperty]
    public partial DisplayOption<AppThemeMode> SelectedTheme { get; set; }

    [ObservableProperty]
    public partial DisplayOption<AppLanguage> SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial string SelectedEditorFontFamily { get; set; }

    [ObservableProperty]
    public partial double EditorFontSize { get; set; }

    [ObservableProperty]
    public partial double EditorLineSpacing { get; set; }

    [ObservableProperty]
    public partial bool IsLanguageRestartRequired { get; private set; }

    [ObservableProperty]
    public partial string RepositoryUserName { get; set; }

    [ObservableProperty]
    public partial string GlobalRepositoryUserName { get; set; }

    [ObservableProperty]
    public partial string RepositoryEmail { get; set; }

    [ObservableProperty]
    public partial string GlobalRepositoryEmail { get; set; }

    [ObservableProperty]
    public partial string InitialBranchName { get; set; }

    [ObservableProperty]
    public partial string GlobalPushDefaultRemote { get; set; }

    [ObservableProperty]
    public partial string SshCommand { get; set; }

    [ObservableProperty]
    public partial bool UseSshCommandOverride { get; set; }

    [ObservableProperty]
    public partial string RepositorySshKeyPath { get; set; }

    [ObservableProperty]
    public partial string RepositoryPushDefaultRemote { get; set; }

    [ObservableProperty]
    public partial bool UseCredentialHelperManager { get; set; }

    [ObservableProperty]
    public partial string RepositorySettingsStatus { get; private set; }

    [ObservableProperty]
    public partial string GlobalGitSettingsStatus { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<GitUrlRewrite> GlobalUrlRewrites { get; private set; }

    [ObservableProperty]
    public partial bool IsUrlRewriteOperationRunning { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<SshIdentityViewItem> SshIdentities { get; private set; }

    [ObservableProperty]
    public partial bool IsSshIdentityOperationRunning { get; private set; }

    [ObservableProperty]
    public partial bool IsLocalContext { get; private set; }

    partial void OnSelectedThemeChanged(DisplayOption<AppThemeMode> value)
    {
        if (!_isInitializing)
        {
            _themeService.SetTheme(value.Value);
        }
    }

    partial void OnSelectedLanguageChanged(DisplayOption<AppLanguage> value)
    {
        if (!_isInitializing)
        {
            _localizationService.SetLanguage(value.Value);
            IsLanguageRestartRequired = true;
        }
    }

    partial void OnSelectedEditorFontFamilyChanged(string value)
    {
        SaveEditorAppearance(value, EditorFontSize);
    }

    partial void OnEditorFontSizeChanged(double value)
    {
        SaveEditorAppearance(SelectedEditorFontFamily, value);
    }

    partial void OnEditorLineSpacingChanged(double value)
    {
        if (!_isInitializing && double.IsFinite(value))
        {
            _settingsService.SetEditorLineSpacing((int)Math.Round(value));
        }
    }

    private void SaveEditorAppearance(string fontFamily, double fontSize)
    {
        if (!_isInitializing)
        {
            _settingsService.SetEditorFont(fontFamily, (int)Math.Round(fontSize));
        }
    }

    partial void OnIsUrlRewriteOperationRunningChanged(bool value)
    {
        AddGlobalUrlRewriteCommand.NotifyCanExecuteChanged();
        EditGlobalUrlRewriteCommand.NotifyCanExecuteChanged();
        RemoveGlobalUrlRewriteCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsSshIdentityOperationRunningChanged(bool value)
    {
        AddSshIdentityCommand.NotifyCanExecuteChanged();
    }

    partial void OnUseCredentialHelperManagerChanged(bool value)
    {

    }

    [RelayCommand]
    private void OnOpenCredentialManager()
    {
        _credentialManagerLauncher.OpenCredentialManager();
    }

    private async Task ReadGitConfig()
    {
        ClearNotification();
        Guid contextId = _executionContextService.Current.Id;
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (_loadedContext != contextId)
        {
            _loadedGitValues.Clear();
            ResetGitConfigSelections();
            _loadedContext = contextId;
            _loadedRepository = null;
        }
        if (!ReferenceEquals(_loadedRepository, repository))
        {
            foreach (string key in _loadedGitValues.Keys.Where(key => key.StartsWith("Repository", StringComparison.Ordinal)).ToArray())
            { _loadedGitValues.Remove(key); }
            _savedRepositoryPullSettings = null;
            IsRepositoryPullSettingsLoaded = false;
            _loadedGitValues.Remove(nameof(SelectedRepositoryFileMode));
            IsRepositoryFileModeLoaded = false;
            SelectedRepositoryFileMode = FileModeOptions[0];
            _loadedRepository = repository;
        }
        try
        {
            Dictionary<string, Task<string>> values = new()
            {
                [nameof(GlobalRepositoryUserName)] = _gitService.Configuration.GetUserNameAsync(ConfigScope.Global, null),
                [nameof(GlobalRepositoryEmail)] = _gitService.Configuration.GetUserEmailAsync(ConfigScope.Global, null),
                [nameof(InitialBranchName)] = _gitService.Configuration.GetInitialBranchNameAsync(ConfigScope.Global, null),
                [nameof(GlobalPushDefaultRemote)] = _gitService.Configuration.GetPushDefaultRemoteAsync(ConfigScope.Global, null),
                [nameof(SelectedGlobalFileMode)] = _gitService.Configuration.GetFileModeAsync(ConfigScope.Global, null),
                [nameof(SshCommand)] = _gitService.Configuration.GetGlobalSshCommandAsync()
            };
            Task<bool> helperTask = _gitService.Configuration.IsGlobalCredentialHelperManagerConfiguredAsync();
            Task<IReadOnlyList<GitUrlRewrite>> rewritesTask = _gitService.Configuration.GetGlobalUrlRewritesAsync();
            Task<GitPullSettings> globalPullTask = _gitService.Configuration.GetPullSettingsAsync(ConfigScope.Global, null);
            Task<GitPullSettings>? localPullTask = repository is null ? null : _gitService.Configuration.GetPullSettingsAsync(ConfigScope.Local, repository);
            if (repository is not null)
            {
                values[nameof(SelectedRepositoryFileMode)] = _gitService.Configuration.GetFileModeAsync(ConfigScope.Local, repository);
                values[nameof(RepositoryUserName)] = _gitService.Configuration.GetUserNameAsync(ConfigScope.Local, repository);
                values[nameof(RepositoryEmail)] = _gitService.Configuration.GetUserEmailAsync(ConfigScope.Local, repository);
                values[nameof(RepositoryPushDefaultRemote)] = _gitService.Configuration.GetPushDefaultRemoteAsync(ConfigScope.Local, repository);
                values[nameof(RepositorySshKeyPath)] = _gitService.Configuration.GetRepositorySshCommandAsync(repository);
            }
            await Task.WhenAll(values.Values.Cast<Task>().Concat(new Task[] { helperTask, rewritesTask, globalPullTask })
                .Concat(localPullTask is null ? [] : new Task[] { localPullTask }));
            if (_executionContextService.Current.Id != contextId
                || !ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }

            Apply(nameof(GlobalRepositoryUserName), await values[nameof(GlobalRepositoryUserName)], GlobalRepositoryUserName, value => GlobalRepositoryUserName = value);
            Apply(nameof(GlobalRepositoryEmail), await values[nameof(GlobalRepositoryEmail)], GlobalRepositoryEmail, value => GlobalRepositoryEmail = value);
            Apply(nameof(InitialBranchName), await values[nameof(InitialBranchName)], InitialBranchName, value => InitialBranchName = value);
            Apply(nameof(GlobalPushDefaultRemote), await values[nameof(GlobalPushDefaultRemote)], GlobalPushDefaultRemote, value => GlobalPushDefaultRemote = value);
            string sshCommand = await values[nameof(SshCommand)];
            Apply(nameof(SshCommand), sshCommand, SshCommand, value => SshCommand = value);
            Apply(nameof(UseSshCommandOverride), (!string.IsNullOrWhiteSpace(sshCommand)).ToString(), UseSshCommandOverride.ToString(), value => UseSshCommandOverride = bool.Parse(value));
            Apply(nameof(UseCredentialHelperManager), (await helperTask).ToString(), UseCredentialHelperManager.ToString(), value => UseCredentialHelperManager = bool.Parse(value));
            IReadOnlyList<GitUrlRewrite> rewrites = await rewritesTask;
            if (!GlobalUrlRewrites.SequenceEqual(rewrites)) { GlobalUrlRewrites = rewrites; }
            Apply(nameof(SelectedGlobalFileMode), await values[nameof(SelectedGlobalFileMode)], SelectedGlobalFileMode.Value ?? "",
                value => SelectedGlobalFileMode = FileModeOptions.Single(option => (option.Value ?? "") == value));
            IsGlobalFileModeLoaded = true;
            ApplyPullSettings(ConfigScope.Global, await globalPullTask);
            if (repository is not null)
            {
                Apply(nameof(SelectedRepositoryFileMode), await values[nameof(SelectedRepositoryFileMode)], SelectedRepositoryFileMode.Value ?? "",
                    value => SelectedRepositoryFileMode = FileModeOptions.Single(option => (option.Value ?? "") == value));
                IsRepositoryFileModeLoaded = true;
                ApplyPullSettings(ConfigScope.Local, await localPullTask!);
                Apply(nameof(RepositoryUserName), await values[nameof(RepositoryUserName)], RepositoryUserName, value => RepositoryUserName = value);
                Apply(nameof(RepositoryEmail), await values[nameof(RepositoryEmail)], RepositoryEmail, value => RepositoryEmail = value);
                Apply(nameof(RepositoryPushDefaultRemote), await values[nameof(RepositoryPushDefaultRemote)], RepositoryPushDefaultRemote, value => RepositoryPushDefaultRemote = value);
                string command = await values[nameof(RepositorySshKeyPath)];
                string? keyPath = GetRepositorySshIdentityPath(command);
                Apply(nameof(RepositorySshKeyPath), keyPath ?? "", RepositorySshKeyPath, value =>
                {
                    RepositorySshKeyPath = value;
                    _unmanagedRepositorySshCommand = !string.IsNullOrWhiteSpace(command) && keyPath is null ? command : null;
                });
            }
            else
            {
                IsRepositoryFileModeLoaded = false;
                SelectedRepositoryFileMode = FileModeOptions[0];
                _savedRepositoryPullSettings = null;
                IsRepositoryPullSettingsLoaded = false;
                SelectedRepositoryPullRebase = RepositoryPullRebaseOptions[0];
                SelectedRepositoryPullFastForward = RepositoryPullFastForwardOptions[0];
                RepositoryUserName = "";
                RepositoryEmail = "";
                RepositoryPushDefaultRemote = "";
                RepositorySshKeyPath = "";
                _unmanagedRepositorySshCommand = null;
            }
        }
        catch (Exception exception)
        {
            if (_executionContextService.Current.Id != contextId
                || !ReferenceEquals(repository, _mainWindowViewModel.CurrentRepository)) { return; }
            ResetGitConfigSelections();
            _loadedGitValues.Remove(nameof(SelectedGlobalFileMode));
            _loadedGitValues.Remove(nameof(SelectedRepositoryFileMode));
            ShowGitConfigError(exception, "GitConfigReadFailed");
        }

        void Apply(string key, string incoming, string current, Action<string> assign)
        {
            if (!_loadedGitValues.TryGetValue(key, out string? saved) || current == saved) { assign(incoming); }
            _loadedGitValues[key] = incoming;
        }
    }

    public Task RefreshSettingsAsync()
    {
        OnPropertyChanged(nameof(GlobalGitSettingsTitle));
        OnPropertyChanged(nameof(RepositorySettingsTitle));
        OnPropertyChanged(nameof(SshSettingsTitle));
        IsLocalContext = _executionContextService.Current.IsLocal;
        return RefreshSettingsCoreAsync();
    }

    private async Task RefreshSettingsCoreAsync()
    {
        await Task.WhenAll(ReadGitConfig(), LoadSshIdentitiesAsync(), RefreshDefaultRemoteOptionsAsync());
    }

    private async Task RefreshDefaultRemoteOptionsAsync()
    {
        RepositoryInfo? repository = _mainWindowViewModel.CurrentRepository;
        if (repository is not null)
        {
            await _mainWindowViewModel.RefreshRemotesAsync();
        }

        if (_mainWindowViewModel.CurrentRepository == repository)
        {
            UpdateDefaultRemoteOptions(repository);
        }
    }

    private ObservableCollection<ConfigOption> CreatePullRebaseOptions() =>
    [
        CreatePullOption(null, "PullNotSetOption"),
        CreatePullOption("false", "PullMergeOption"),
        CreatePullOption("true", "PullRebaseOption"),
        CreatePullOption("merges", "PullRebaseMergesOption"),
        CreatePullOption("interactive", "PullRebaseInteractiveOption")
    ];

    private ObservableCollection<ConfigOption> CreatePullFastForwardOptions() =>
    [
        CreatePullOption(null, "PullNotSetOption"),
        CreatePullOption("true", "PullFastForwardOption"),
        CreatePullOption("false", "PullNoFastForwardOption"),
        CreatePullOption("only", "PullFastForwardOnlyOption")
    ];

    private ConfigOption CreatePullOption(string? value, string resourceKey) =>
        new(value, _localizationService.GetString(resourceKey));

    private ConfigOption FindPullOption(ObservableCollection<ConfigOption> options, string? value, int standardCount)
    {
        while (options.Count > standardCount)
        {
            options.RemoveAt(options.Count - 1);
        }

        ConfigOption? option = options.FirstOrDefault(item => item.Value == value);
        if (option is null)
        {
            string displayValue = value!.Length == 0 ? _localizationService.GetString("PullEmptyValue") : value;
            option = new ConfigOption(value, displayValue);
            options.Add(option);
        }

        return option;
    }

    private void ResetGitConfigSelections()
    {
        IsGlobalFileModeLoaded = false;
        IsRepositoryFileModeLoaded = false;
        SelectedGlobalFileMode = FileModeOptions[0];
        SelectedRepositoryFileMode = FileModeOptions[0];
        IsGlobalPullSettingsLoaded = false;
        IsRepositoryPullSettingsLoaded = false;
        _savedGlobalPullSettings = null;
        _savedRepositoryPullSettings = null;
        SelectedGlobalPullRebase = GlobalPullRebaseOptions[0];
        SelectedGlobalPullFastForward = GlobalPullFastForwardOptions[0];
        SelectedRepositoryPullRebase = RepositoryPullRebaseOptions[0];
        SelectedRepositoryPullFastForward = RepositoryPullFastForwardOptions[0];
    }

    private void ApplyPullSettings(ConfigScope scope, GitPullSettings settings)
    {
        if (scope == ConfigScope.Global)
        {
            string? rebase = _savedGlobalPullSettings is not null && SelectedGlobalPullRebase.Value != _savedGlobalPullSettings.Rebase
                ? SelectedGlobalPullRebase.Value : settings.Rebase;
            string? fastForward = _savedGlobalPullSettings is not null && SelectedGlobalPullFastForward.Value != _savedGlobalPullSettings.FastForward
                ? SelectedGlobalPullFastForward.Value : settings.FastForward;
            SelectedGlobalPullRebase = FindPullOption(GlobalPullRebaseOptions, rebase, 5);
            SelectedGlobalPullFastForward = FindPullOption(GlobalPullFastForwardOptions, fastForward, 4);
            _savedGlobalPullSettings = settings;
            IsGlobalPullSettingsLoaded = true;
        }
        else
        {
            string? rebase = _savedRepositoryPullSettings is not null && SelectedRepositoryPullRebase.Value != _savedRepositoryPullSettings.Rebase
                ? SelectedRepositoryPullRebase.Value : settings.Rebase;
            string? fastForward = _savedRepositoryPullSettings is not null && SelectedRepositoryPullFastForward.Value != _savedRepositoryPullSettings.FastForward
                ? SelectedRepositoryPullFastForward.Value : settings.FastForward;
            SelectedRepositoryPullRebase = FindPullOption(RepositoryPullRebaseOptions, rebase, 5);
            SelectedRepositoryPullFastForward = FindPullOption(RepositoryPullFastForwardOptions, fastForward, 4);
            _savedRepositoryPullSettings = settings;
            IsRepositoryPullSettingsLoaded = true;
        }
    }

    private async Task SaveFileModeAsync(ConfigScope scope, RepositoryInfo? repository)
    {
        bool loaded = scope == ConfigScope.Global ? IsGlobalFileModeLoaded : IsRepositoryFileModeLoaded;
        string key = scope == ConfigScope.Global ? nameof(SelectedGlobalFileMode) : nameof(SelectedRepositoryFileMode);
        string? value = scope == ConfigScope.Global ? SelectedGlobalFileMode.Value : SelectedRepositoryFileMode.Value;
        if (loaded && _loadedGitValues.TryGetValue(key, out string? saved) && (value ?? "") != saved)
        {
            await _gitService.Configuration.SetFileModeAsync(scope, repository, value);
            _loadedGitValues[key] = value ?? "";
        }
    }

    private async Task SavePullSettingsAsync(ConfigScope scope, RepositoryInfo? repository)
    {
        GitPullSettings? savedSettings = scope == ConfigScope.Global
            ? _savedGlobalPullSettings
            : _savedRepositoryPullSettings;
        if (savedSettings is null)
        {
            return;
        }

        string? rebase = scope == ConfigScope.Global ? SelectedGlobalPullRebase.Value : SelectedRepositoryPullRebase.Value;
        string? fastForward = scope == ConfigScope.Global ? SelectedGlobalPullFastForward.Value : SelectedRepositoryPullFastForward.Value;
        // Preserve absent and nonstandard values until explicitly changed by the user.
        if (rebase != savedSettings.Rebase)
        {
            await _gitService.Configuration.SetPullRebaseAsync(scope, repository, rebase);
            savedSettings = savedSettings with { Rebase = rebase };
            UpdateSavedPullSettings(scope, savedSettings);
        }

        if (fastForward != savedSettings.FastForward)
        {
            await _gitService.Configuration.SetPullFastForwardAsync(scope, repository, fastForward);
            savedSettings = savedSettings with { FastForward = fastForward };
            UpdateSavedPullSettings(scope, savedSettings);
        }
    }

    private void UpdateSavedPullSettings(ConfigScope scope, GitPullSettings settings)
    {
        if (scope == ConfigScope.Global)
        {
            _savedGlobalPullSettings = settings;
        }
        else
        {
            _savedRepositoryPullSettings = settings;
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageGlobalUrlRewrites), FlowExceptionsToTaskScheduler = true)]
    private Task OnAddGlobalUrlRewriteAsync()
    {
        return _asyncCommandExecutor.ExecuteAsync(AddGlobalUrlRewriteAsync);
    }

    [RelayCommand(CanExecute = nameof(CanEditGlobalUrlRewrite), FlowExceptionsToTaskScheduler = true)]
    private Task OnEditGlobalUrlRewriteAsync(GitUrlRewrite? rewrite)
    {
        return _asyncCommandExecutor.ExecuteAsync(() => EditGlobalUrlRewriteAsync(rewrite));
    }

    private bool CanEditGlobalUrlRewrite(GitUrlRewrite? rewrite) =>
        CanManageGlobalUrlRewrites() && rewrite is not null;

    [RelayCommand(CanExecute = nameof(CanRemoveGlobalUrlRewrite), FlowExceptionsToTaskScheduler = true)]
    private Task OnRemoveGlobalUrlRewriteAsync(GitUrlRewrite? rewrite)
    {
        return _asyncCommandExecutor.ExecuteAsync(() => RemoveGlobalUrlRewriteAsync(rewrite));
    }

    private bool CanRemoveGlobalUrlRewrite(GitUrlRewrite? rewrite) =>
        CanManageGlobalUrlRewrites() && rewrite is not null;

    private bool CanManageGlobalUrlRewrites() => !IsUrlRewriteOperationRunning;

    private async Task AddGlobalUrlRewriteAsync()
    {
        GitUrlRewrite? rewrite = await _dialogService.ShowGitUrlRewriteDialogAsync();
        if (rewrite is null || HasConflictingUrlRewrite(rewrite))
        {
            return;
        }

        await RunUrlRewriteOperationAsync(
            () => _gitService.Configuration.AddGlobalUrlRewriteAsync(rewrite),
            "GitUrlRewriteAdded");
    }

    private async Task EditGlobalUrlRewriteAsync(GitUrlRewrite? rewrite)
    {
        if (rewrite is null)
        {
            return;
        }

        GitUrlRewrite? updatedRewrite = await _dialogService.ShowGitUrlRewriteDialogAsync(rewrite);
        if (updatedRewrite is null || updatedRewrite == rewrite)
        {
            return;
        }

        if (HasConflictingUrlRewrite(updatedRewrite, rewrite))
        {
            return;
        }

        await RunUrlRewriteOperationAsync(
            () => _gitService.Configuration.UpdateGlobalUrlRewriteAsync(rewrite, updatedRewrite),
            "GitUrlRewriteUpdated");
    }

    private Task RemoveGlobalUrlRewriteAsync(GitUrlRewrite? rewrite)
    {
        return rewrite is null
            ? Task.CompletedTask
            : RunUrlRewriteOperationAsync(
                () => _gitService.Configuration.RemoveGlobalUrlRewriteAsync(rewrite),
                "GitUrlRewriteRemoved");
    }

    private bool HasConflictingUrlRewrite(
        GitUrlRewrite rewrite,
        GitUrlRewrite? ignoredRewrite = null)
    {
        bool hasConflict = GlobalUrlRewrites.Any(existing =>
            !ReferenceEquals(existing, ignoredRewrite)
            && string.Equals(
                existing.InsteadOfUrl,
                rewrite.InsteadOfUrl,
                StringComparison.Ordinal));
        if (hasConflict)
        {
            ShowNotification(
                AppNotificationSeverity.Error,
                _localizationService.GetString("GitUrlRewriteAlreadyExists"));
        }

        return hasConflict;
    }

    private async Task RunUrlRewriteOperationAsync(Func<Task> operation, string successResourceKey)
    {
        if (IsUrlRewriteOperationRunning)
        {
            return;
        }

        ClearNotification();
        IsUrlRewriteOperationRunning = true;
        try
        {
            await operation();
            GlobalUrlRewrites = await _gitService.Configuration.GetGlobalUrlRewritesAsync();
            ShowNotification(
                AppNotificationSeverity.Success,
                _localizationService.GetString(successResourceKey));
        }
        catch (Exception exception)
        {
            ShowGitConfigError(exception, "GitUrlRewriteSaveFailed");
        }
        finally
        {
            IsUrlRewriteOperationRunning = false;
        }
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private Task OnSaveRepositorySettingsAsync(string? scope)
    {
        return _asyncCommandExecutor.ExecuteAsync(() => SaveRepositorySettingsCoreAsync(scope));
    }

    [RelayCommand(CanExecute = nameof(CanManageSshIdentities), FlowExceptionsToTaskScheduler = true)]
    private Task OnAddSshIdentityAsync() =>
        _asyncCommandExecutor.ExecuteAsync(AddSshIdentityAsync);

    private bool CanManageSshIdentities() => !IsSshIdentityOperationRunning;

    private async Task AddSshIdentityAsync()
    {
        SshIdentityCreationRequest? request = await _dialogService.ShowCreateSshIdentityAsync(
            _executionContextService.Current.DisplayMachineName);
        if (request is null)
        {
            return;
        }

        IsSshIdentityOperationRunning = true;
        try
        {
            SshIdentity identity = await _openSshService.CreateIdentityAsync(
                $"ssh://git@{request.Host}/",
                request.Passphrase);
            _clipboardService.SetText(identity.PublicKey);
            await LoadSshIdentitiesAsync();
            ShowNotification(
                AppNotificationSeverity.Success,
                _localizationService.GetString(string.IsNullOrEmpty(request.Passphrase)
                    ? "SshIdentityCreatedAndCopiedWithoutAgent"
                    : "SshIdentityCreatedAndCopied"));
        }
        catch (Exception exception)
        {
            await LoadSshIdentitiesAsync();
            ShowNotification(
                AppNotificationSeverity.Error,
                _localizationService.GetString("SshIdentityCreateFailed"),
                exception.Message);
        }
        finally
        {
            IsSshIdentityOperationRunning = false;
        }
    }

    private async Task RemoveSshIdentityAsync(SshIdentityViewItem item)
    {
        bool confirmed = await _dialogService.ConfirmAsync(
            _localizationService.GetString("SshIdentityDeleteDialogTitle"),
            string.Format(
                _localizationService.GetString("SshIdentityDeleteDialogMessage"),
                item.PrivateKeyPath,
                item.Fingerprint),
            _localizationService.GetString("SshIdentityDeleteButton"));
        if (!confirmed)
        {
            return;
        }

        IsSshIdentityOperationRunning = true;
        try
        {
            IReadOnlyList<string> references = await _openSshService.GetIdentityConfigurationReferencesAsync(
                item.PrivateKeyPath);
            IReadOnlyList<string> externalReferences = references
                .Where(path => !path.EndsWith("simplegit11.conf", StringComparison.OrdinalIgnoreCase))
                .ToList();
            bool removeExternalReferences = false;
            if (externalReferences.Count > 0)
            {
                removeExternalReferences = await _dialogService.ConfirmAsync(
                    _localizationService.GetString("SshIdentityExternalReferencesTitle"),
                    string.Format(
                        _localizationService.GetString("SshIdentityExternalReferencesMessage"),
                        string.Join(Environment.NewLine, externalReferences)),
                    _localizationService.GetString("SshIdentityRemoveReferencesButton"));
                if (!removeExternalReferences)
                {
                    return;
                }
            }

            await _openSshService.DeleteIdentityAsync(item.PrivateKeyPath, removeExternalReferences);
            await LoadSshIdentitiesAsync();
            ShowNotification(AppNotificationSeverity.Success, _localizationService.GetString("SshIdentityDeleted"));
        }
        catch (Exception exception)
        {
            ShowNotification(
                AppNotificationSeverity.Error,
                _localizationService.GetString("SshIdentityDeleteFailed"),
                exception.Message);
        }
        finally
        {
            IsSshIdentityOperationRunning = false;
        }
    }

    private async Task LoadSshIdentitiesAsync()
    {
        Guid contextId = _executionContextService.Current.Id;
        IReadOnlyList<SshIdentity> identities = await _openSshService.GetIdentitiesAsync();
        if (_executionContextService.Current.Id != contextId) { return; }
        SshIdentities = CollectionSynchronization.ReuseItems(SshIdentities, identities
            .Select(identity => new SshIdentityViewItem(
                identity,
                RemoveSshIdentityAsync,
                _clipboardService.SetText,
                _dialogService.ShowSshPublicKeyAsync)), item => item.PrivateKeyPath,
            (previous, current) => previous.Identity == current.Identity);
    }

    internal static string CreateRepositorySshCommand(string privateKeyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPath);
        string normalizedPath = privateKeyPath.Replace('\\', '/').Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"ssh -i \"{normalizedPath}\" -o IdentitiesOnly=yes";
    }

    internal static string? GetRepositorySshIdentityPath(string sshCommand)
    {
        const string quotedIdentityPrefix = "ssh -i \"";
        if (!sshCommand.StartsWith(quotedIdentityPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int closingQuoteIndex = sshCommand.IndexOf('"', quotedIdentityPrefix.Length);
        return closingQuoteIndex > quotedIdentityPrefix.Length
            ? sshCommand[quotedIdentityPrefix.Length..closingQuoteIndex]
            : null;
    }

    private async Task SaveRepositorySettingsCoreAsync(string? scope)
    {
        ClearNotification();
        bool saveGlobal = scope is null or "global";
        bool saveLocal = scope is null or "local";
        if (saveGlobal) { GlobalGitSettingsStatus = ""; }
        if (saveLocal) { RepositorySettingsStatus = ""; }
        if (scope == "local" && _mainWindowViewModel.CurrentRepository is null)
        {
            RepositorySettingsStatus = _localizationService.GetString("NoRepositoryOpen");
            return;
        }

        try
        {
            if (saveGlobal)
            {
                await SaveGlobalGitSettingsAsync();
                await SaveCredentialHelperSettingsAsync();
                _loadedGitValues[nameof(GlobalRepositoryUserName)] = GlobalRepositoryUserName;
                _loadedGitValues[nameof(GlobalRepositoryEmail)] = GlobalRepositoryEmail;
                _loadedGitValues[nameof(InitialBranchName)] = InitialBranchName;
                _loadedGitValues[nameof(GlobalPushDefaultRemote)] = GlobalPushDefaultRemote;
                _loadedGitValues[nameof(SshCommand)] = SshCommand;
                _loadedGitValues[nameof(UseSshCommandOverride)] = UseSshCommandOverride.ToString();
                _loadedGitValues[nameof(UseCredentialHelperManager)] = UseCredentialHelperManager.ToString();
            }

            if (saveLocal)
            {
                await SaveCurrentRepositoryGitSettingsAsync();
                _loadedGitValues[nameof(RepositoryUserName)] = RepositoryUserName;
                _loadedGitValues[nameof(RepositoryEmail)] = RepositoryEmail;
                _loadedGitValues[nameof(RepositoryPushDefaultRemote)] = RepositoryPushDefaultRemote;
                _loadedGitValues[nameof(RepositorySshKeyPath)] = RepositorySshKeyPath;
            }

            await _mainWindowViewModel.RefreshCurrentUserAsync();
            string status = _localizationService.GetString("RepositorySettingsSaved");
            if (saveGlobal) { GlobalGitSettingsStatus = status; }
            if (saveLocal) { RepositorySettingsStatus = status; }
        }
        catch (Exception exception)
        {
            ShowGitConfigError(exception, "GitConfigSaveFailed");
        }
    }

    private void ShowGitConfigError(Exception exception, string fallbackResourceKey)
    {
        string message = exception switch
        {
            FileNotFoundException => _localizationService.GetString("GitExecutableNotFound"),
            DirectoryNotFoundException => _localizationService.GetString("RepositoryFolderNotFound"),
            _ => _localizationService.GetString(fallbackResourceKey)
        };
        string? details = exception is GitCommandException or InvalidOperationException
            ? exception.Message
            : null;

        ShowNotification(AppNotificationSeverity.Error, message, details);
    }

    private async Task SaveCredentialHelperSettingsAsync()
    {
        if (UseCredentialHelperManager)
        {
            await _gitService.Configuration.SetGlobalCredentialHelperManagerAsync();
            return;
        }

        await _gitService.Configuration.UnsetGlobalCredentialHelperAsync();
    }

    private async Task SaveGlobalGitSettingsAsync()
    {
        await SaveFileModeAsync(ConfigScope.Global, null);
        await SavePullSettingsAsync(ConfigScope.Global, null);
        if (UseSshCommandOverride && !string.IsNullOrWhiteSpace(SshCommand))
        {
            await _gitService.Configuration.SetGlobalSshCommandAsync(SshCommand);
            SshCommand = await _gitService.Configuration.GetGlobalSshCommandAsync();
        }
        else
        {
            await _gitService.Configuration.UnsetGlobalSshCommandAsync();
            UseSshCommandOverride = false;
        }

        if (string.IsNullOrWhiteSpace(InitialBranchName))
        {
            await _gitService.Configuration.UnsetInitialBranchNameAsync(ConfigScope.Global, null);
        }
        else
        {
            await _gitService.Configuration.SetInitialBranchNameAsync(ConfigScope.Global, null, InitialBranchName.Trim());
        }

        InitialBranchName = await _gitService.Configuration.GetInitialBranchNameAsync(ConfigScope.Global, null) ?? "";

        if (string.IsNullOrWhiteSpace(GlobalPushDefaultRemote))
        {
            await _gitService.Configuration.UnsetPushDefaultRemoteAsync(ConfigScope.Global, null);
        }
        else
        {
            await _gitService.Configuration.SetPushDefaultRemoteAsync(
                ConfigScope.Global,
                null,
                GlobalPushDefaultRemote.Trim());
        }

        GlobalPushDefaultRemote = await _gitService.Configuration.GetPushDefaultRemoteAsync(
            ConfigScope.Global,
            null) ?? "";

        if (string.IsNullOrWhiteSpace(GlobalRepositoryUserName))
        {
            await _gitService.Configuration.UnsetUserNameAsync(ConfigScope.Global, null);
        }
        else
        {
            await _gitService.Configuration.SetUserNameAsync(ConfigScope.Global, null, GlobalRepositoryUserName);
        }

        if (string.IsNullOrWhiteSpace(GlobalRepositoryEmail))
        {
            await _gitService.Configuration.UnsetUserEmailAsync(ConfigScope.Global, null);
        }
        else
        {
            await _gitService.Configuration.SetUserEmailAsync(ConfigScope.Global, null, GlobalRepositoryEmail);
        }
    }

    private async Task SaveCurrentRepositoryGitSettingsAsync()
    {
        RepositoryInfo? currentRepository = _mainWindowViewModel.CurrentRepository;
        if (currentRepository is not null)
        {
            await SaveFileModeAsync(ConfigScope.Local, currentRepository);
            await SavePullSettingsAsync(ConfigScope.Local, currentRepository);
            if (string.IsNullOrWhiteSpace(RepositoryPushDefaultRemote))
            {
                await _gitService.Configuration.UnsetPushDefaultRemoteAsync(
                    ConfigScope.Local,
                    currentRepository);
            }
            else
            {
                await _gitService.Configuration.SetPushDefaultRemoteAsync(
                    ConfigScope.Local,
                    currentRepository,
                    RepositoryPushDefaultRemote.Trim());
            }

            RepositoryPushDefaultRemote = await _gitService.Configuration.GetPushDefaultRemoteAsync(
                ConfigScope.Local,
                currentRepository) ?? "";

            if (!string.IsNullOrWhiteSpace(RepositorySshKeyPath))
            {
                string privateKeyPath = RepositorySshKeyPath.Trim();
                RepositoryPathStyle pathStyle = _executionContextService.Current.Runtime.Paths.Style;
                bool isAbsolutePath = pathStyle == RepositoryPathStyle.Windows
                    ? Path.IsPathFullyQualified(privateKeyPath)
                    : privateKeyPath.StartsWith("/", StringComparison.Ordinal);
                if (!isAbsolutePath)
                {
                    throw new InvalidOperationException(
                        _localizationService.GetString("RepositorySshKeyPathMustBeAbsolute"));
                }

                if (!await _executionContextService.Current.Runtime.Files.FileExistsAsync(privateKeyPath))
                {
                    throw new InvalidOperationException(string.Format(
                        _localizationService.GetString("RepositorySshKeyFileNotFound"),
                        privateKeyPath));
                }

                await _gitService.Configuration.SetRepositorySshCommandAsync(
                    currentRepository,
                    CreateRepositorySshCommand(privateKeyPath));
                RepositorySshKeyPath = privateKeyPath;
                _unmanagedRepositorySshCommand = null;
            }
            else if (_unmanagedRepositorySshCommand is null)
            {
                await _gitService.Configuration.UnsetRepositorySshCommandAsync(currentRepository);
            }

            if (string.IsNullOrWhiteSpace(RepositoryUserName))
            {
                await _gitService.Configuration.UnsetUserNameAsync(ConfigScope.Local, currentRepository);
            }
            else
            {
                await _gitService.Configuration.SetUserNameAsync(ConfigScope.Local, currentRepository, RepositoryUserName);
            }

            if (string.IsNullOrWhiteSpace(RepositoryEmail))
            {
                await _gitService.Configuration.UnsetUserEmailAsync(ConfigScope.Local, currentRepository);
            }
            else
            {
                await _gitService.Configuration.SetUserEmailAsync(ConfigScope.Local, currentRepository, RepositoryEmail);
            }
        }
    }
}
