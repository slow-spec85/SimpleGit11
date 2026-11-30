using System;
using SimpleGit11.Models;

namespace SimpleGit11.Services;

public interface ISettingsService
{
    event EventHandler? EditorAppearanceChanged;

    AppSettings Current { get; }

    void SetThemeMode(AppThemeMode themeMode);

    void SetLanguage(AppLanguage language);

    string? GetDefaultRemoteName(RepositoryInfo repository);

    void SetDefaultRemoteName(RepositoryInfo repository, string? remoteName);

    void SetFetchOnRepositoryOpen(bool fetch);

    void SetPullOnRepositoryOpen(bool pull);

    void SetPushOnApplicationClose(bool push);

    void SetPushAllOnApplicationClose(bool pushAll);

    void SetRefreshOnWindowActivation(bool enabled);
    void SetCheckForChangesInBackground(bool enabled);
    void SetChangesPollIntervalSeconds(int seconds);

    void SetShowFileFolders(bool enabled);
    void SetShowNavigationQuickActions(bool enabled);

    void SetRecentRepositoriesCount(int count);

    void SetOpenLastRepositoryOnStartup(bool open);

    void SetIgnoreWhitespaceInDiff(bool ignoreWhitespace);

    void SetEditorFont(string fontFamily, int fontSize);

    void SetEditorLineSpacing(int lineSpacing);
}
