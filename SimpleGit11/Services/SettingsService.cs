using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using SimpleGit11.Models;
using SimpleGit11.Services.Execution;

namespace SimpleGit11.Services;

public sealed class SettingsService : ISettingsService
{
    private const int MinimumEditorFontSize = 8;
    private const int MaximumEditorFontSize = 32;
    private const int MinimumEditorLineSpacing = 0;
    private const int MaximumEditorLineSpacing = 16;
    private const int MinimumRecentRepositoriesCount = 1;
    private const int MaximumRecentRepositoriesCount = 50;
    private const string ThemeModeKey = "ThemeMode";
    private const string LanguageKey = "Language";
    private const string IgnoreWhitespaceInDiffKey = "IgnoreWhitespaceInDiff";
    private const string EditorFontFamilyKey = "EditorFontFamily";
    private const string EditorFontSizeKey = "EditorFontSize";
    private const string EditorLineSpacingKey = "EditorLineSpacing";
    private readonly ILocalSettingsStore _localSettingsStore;
    private readonly IExecutionContextService _executionContextService;
    private readonly ConcurrentDictionary<string, string> _sessionDefaultRemotes = new();

    public SettingsService(ILocalSettingsStore localSettingsStore, IExecutionContextService executionContextService)
    {
        _localSettingsStore = localSettingsStore;
        _executionContextService = executionContextService;
        Current = new AppSettings
        {
            ThemeMode = LoadEnum(ThemeModeKey, AppThemeMode.System),
            Language = LoadEnum(LanguageKey, AppLanguage.System),
            FetchOnRepositoryOpen = LoadBool(nameof(AppSettings.FetchOnRepositoryOpen), false),
            PullOnRepositoryOpen = LoadBool(nameof(AppSettings.PullOnRepositoryOpen), false),
            PushOnApplicationClose = LoadBool(nameof(AppSettings.PushOnApplicationClose), false),
            PushAllOnApplicationClose = LoadBool(nameof(AppSettings.PushAllOnApplicationClose), false),
            RefreshOnWindowActivation = LoadBool(nameof(AppSettings.RefreshOnWindowActivation), false),
            CheckForChangesInBackground = LoadBool(nameof(AppSettings.CheckForChangesInBackground), true),
            ChangesPollIntervalSeconds = LoadInt(nameof(AppSettings.ChangesPollIntervalSeconds),
                AppSettings.DefaultChangesPollIntervalSeconds, AppSettings.MinimumChangesPollIntervalSeconds,
                AppSettings.MaximumChangesPollIntervalSeconds),
            ShowFileFolders = LoadBool(nameof(AppSettings.ShowFileFolders), false),
            ShowNavigationQuickActions = LoadBool(nameof(AppSettings.ShowNavigationQuickActions), true),
            RecentRepositoriesCount = LoadInt(nameof(AppSettings.RecentRepositoriesCount),
                AppSettings.DefaultRecentRepositoriesCount, MinimumRecentRepositoriesCount, MaximumRecentRepositoriesCount),
            OpenLastRepositoryOnStartup = LoadBool(nameof(AppSettings.OpenLastRepositoryOnStartup), false),
            IgnoreWhitespaceInDiff = LoadBool(IgnoreWhitespaceInDiffKey, false),
            EditorFontFamily = LoadString(
                EditorFontFamilyKey,
                AppSettings.DefaultEditorFontFamily),
            EditorFontSize = LoadInt(
                EditorFontSizeKey,
                AppSettings.DefaultEditorFontSize,
                MinimumEditorFontSize,
                MaximumEditorFontSize),
            EditorLineSpacing = LoadInt(
                EditorLineSpacingKey,
                AppSettings.DefaultEditorLineSpacing,
                MinimumEditorLineSpacing,
                MaximumEditorLineSpacing)
        };
    }

    public event EventHandler? EditorAppearanceChanged;

    public AppSettings Current { get; }

    public void SetThemeMode(AppThemeMode themeMode)
    {
        Current.ThemeMode = themeMode;
        SaveEnum(ThemeModeKey, themeMode);
    }

    public void SetLanguage(AppLanguage language)
    {
        Current.Language = language;
        SaveEnum(LanguageKey, language);
    }

    public void SetIgnoreWhitespaceInDiff(bool ignoreWhitespace)
    {
        Current.IgnoreWhitespaceInDiff = ignoreWhitespace;
        _localSettingsStore.SetString(IgnoreWhitespaceInDiffKey, ignoreWhitespace.ToString());
    }

    public string? GetDefaultRemoteName(RepositoryInfo repository)
    {
        string key = GetDefaultRemoteKey(repository, out bool persist);
        string? remoteName = persist
            ? _localSettingsStore.GetString(key)
            : _sessionDefaultRemotes.GetValueOrDefault(key);
        return string.IsNullOrWhiteSpace(remoteName) ? null : remoteName;
    }

    public void SetDefaultRemoteName(RepositoryInfo repository, string? remoteName)
    {
        string key = GetDefaultRemoteKey(repository, out bool persist);
        if (persist)
        {
            _localSettingsStore.SetString(key, remoteName ?? "");
        }
        else if (remoteName is not null)
        {
            _sessionDefaultRemotes[key] = remoteName;
        }
        else
        {
            _sessionDefaultRemotes.TryRemove(key, out _);
        }
    }

    private string GetDefaultRemoteKey(RepositoryInfo repository, out bool persist)
    {
        ExecutionContext context = _executionContextService.Current;
        persist = context.IsLocal || !string.IsNullOrWhiteSpace(context.ConnectionProfileId);

        IRepositoryPathService paths = context.Runtime.Paths;
        string path = paths.Normalize(string.IsNullOrWhiteSpace(repository.CommonGitDirectory)
            ? repository.Path
            : repository.CommonGitDirectory);
        path = paths.Style == RepositoryPathStyle.Windows ? path.TrimEnd('\\', '/').ToUpperInvariant() : path.TrimEnd('/');
        string?[] identity =
        [
            context.IsLocal ? null : context.ProviderId,
            persist ? context.ConnectionProfileId : context.Id.ToString(),
            path
        ];
        return $"RepositoryDefaultRemote:{JsonSerializer.Serialize(identity)}";
    }

    public void SetFetchOnRepositoryOpen(bool fetch)
    {
        Current.FetchOnRepositoryOpen = fetch;
        _localSettingsStore.SetString(nameof(AppSettings.FetchOnRepositoryOpen), fetch.ToString());
    }

    public void SetPullOnRepositoryOpen(bool pull)
    {
        Current.PullOnRepositoryOpen = pull;
        _localSettingsStore.SetString(nameof(AppSettings.PullOnRepositoryOpen), pull.ToString());
    }

    public void SetPushOnApplicationClose(bool push)
    {
        Current.PushOnApplicationClose = push;
        _localSettingsStore.SetString(nameof(AppSettings.PushOnApplicationClose), push.ToString());
    }

    public void SetPushAllOnApplicationClose(bool pushAll)
    {
        Current.PushAllOnApplicationClose = pushAll;
        _localSettingsStore.SetString(nameof(AppSettings.PushAllOnApplicationClose), pushAll.ToString());
    }

    public void SetRefreshOnWindowActivation(bool enabled)
    {
        Current.RefreshOnWindowActivation = enabled;
        _localSettingsStore.SetString(nameof(AppSettings.RefreshOnWindowActivation), enabled.ToString());
    }

    public void SetRecentRepositoriesCount(int count)
    {
        Current.RecentRepositoriesCount = Math.Clamp(count, MinimumRecentRepositoriesCount, MaximumRecentRepositoriesCount);
        _localSettingsStore.SetString(nameof(AppSettings.RecentRepositoriesCount), Current.RecentRepositoriesCount.ToString());
    }

    public void SetCheckForChangesInBackground(bool enabled)
    {
        Current.CheckForChangesInBackground = enabled;
        _localSettingsStore.SetString(nameof(AppSettings.CheckForChangesInBackground), enabled.ToString());
    }

    public void SetChangesPollIntervalSeconds(int seconds)
    {
        Current.ChangesPollIntervalSeconds = Math.Clamp(
            seconds, AppSettings.MinimumChangesPollIntervalSeconds, AppSettings.MaximumChangesPollIntervalSeconds);
        _localSettingsStore.SetString(nameof(AppSettings.ChangesPollIntervalSeconds),
            Current.ChangesPollIntervalSeconds.ToString());
    }

    public void SetShowFileFolders(bool enabled)
    {
        Current.ShowFileFolders = enabled;
        _localSettingsStore.SetString(nameof(AppSettings.ShowFileFolders), enabled.ToString());
    }

    public void SetShowNavigationQuickActions(bool enabled)
    {
        Current.ShowNavigationQuickActions = enabled;
        _localSettingsStore.SetString(nameof(AppSettings.ShowNavigationQuickActions), enabled.ToString());
    }

    public void SetOpenLastRepositoryOnStartup(bool open)
    {
        Current.OpenLastRepositoryOnStartup = open;
        _localSettingsStore.SetString(nameof(AppSettings.OpenLastRepositoryOnStartup), open.ToString());
    }

    public void SetEditorFont(string fontFamily, int fontSize)
    {
        string normalizedFamily = string.IsNullOrWhiteSpace(fontFamily)
            ? AppSettings.DefaultEditorFontFamily
            : fontFamily.Trim();
        int normalizedSize = Math.Clamp(fontSize, MinimumEditorFontSize, MaximumEditorFontSize);
        if (string.Equals(Current.EditorFontFamily, normalizedFamily, StringComparison.Ordinal)
            && Current.EditorFontSize == normalizedSize)
        {
            return;
        }

        Current.EditorFontFamily = normalizedFamily;
        Current.EditorFontSize = normalizedSize;
        _localSettingsStore.SetString(EditorFontFamilyKey, normalizedFamily);
        _localSettingsStore.SetString(EditorFontSizeKey, normalizedSize.ToString());
        EditorAppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetEditorLineSpacing(int lineSpacing)
    {
        int normalizedSpacing = Math.Clamp(
            lineSpacing,
            MinimumEditorLineSpacing,
            MaximumEditorLineSpacing);
        if (Current.EditorLineSpacing == normalizedSpacing)
        {
            return;
        }

        Current.EditorLineSpacing = normalizedSpacing;
        _localSettingsStore.SetString(EditorLineSpacingKey, normalizedSpacing.ToString());
        EditorAppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private T LoadEnum<T>(string key, T fallback)
        where T : struct, Enum
    {
        string? value = _localSettingsStore.GetString(key);
        return Enum.TryParse(value, out T result) ? result : fallback;
    }

    private void SaveEnum<T>(string key, T value)
        where T : struct, Enum
    {
        _localSettingsStore.SetString(key, value.ToString());
    }

    private bool LoadBool(string key, bool fallback)
    {
        return bool.TryParse(_localSettingsStore.GetString(key), out bool value)
            ? value
            : fallback;
    }

    private string LoadString(string key, string fallback)
    {
        string? value = _localSettingsStore.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private int LoadInt(string key, int fallback, int minimum, int maximum)
    {
        return int.TryParse(_localSettingsStore.GetString(key), out int value)
            ? Math.Clamp(value, minimum, maximum)
            : fallback;
    }
}
