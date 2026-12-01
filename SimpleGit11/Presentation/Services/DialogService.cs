using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using SimpleGit11.Dialogs;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;
using SimpleGit11.ViewModels;
using SimpleGit11.Extensibility.Presentation;

namespace SimpleGit11.Presentation.Services;

public sealed class DialogService : IDialogService, IPluginDialogHost
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILocalizationService _localizationService;
    private readonly IClipboardService _clipboardService;
    private bool _isAboutDialogActive;
    private Window? _window;

    public DialogService(
        IServiceProvider serviceProvider,
        ILocalizationService localizationService,
        IClipboardService clipboardService)
    {
        _serviceProvider = serviceProvider;
        _localizationService = localizationService;
        _clipboardService = clipboardService;
    }

    public void RegisterWindow(Window window)
    {
        _window = window;
    }

    public async Task ShowAboutAsync()
    {
        EnsureWindowRegistered();
        if (_isAboutDialogActive)
        {
            return;
        }

        _isAboutDialogActive = true;
        try
        {
            using AboutDialogViewModel viewModel = _serviceProvider.GetRequiredService<AboutDialogViewModel>();
            AboutDialog dialog = new(viewModel);
            ContentDialogResult result = await ShowAsync(dialog);
            if (result == ContentDialogResult.Primary && await viewModel.InstallUpdateAsync())
            {
                Application.Current.Exit();
            }
        }
        finally
        {
            _isAboutDialogActive = false;
        }
    }

    public async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        EnsureWindowRegistered();
        dialog.XamlRoot = _window!.Content.XamlRoot;
        ApplyTheme(dialog);
        return await dialog.ShowAsync();
    }

    public async Task<bool> ConfirmAsync(string title, string message, string primaryButtonText)
    {
        EnsureWindowRegistered();

        TextBlock content = new()
        {
            Text = message,
            TextWrapping = TextWrapping.WrapWholeWords
        };

        ContentDialog dialog = new()
        {
            Title = title,
            Content = content,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = _localizationService.GetString("ConfirmationDialogCancelButton"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public async Task ShowMessageAsync(string title, string message, string closeButtonText)
    {
        EnsureWindowRegistered();
        ContentDialog dialog = new()
        {
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.WrapWholeWords
            },
            CloseButtonText = closeButtonText,
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);
        await dialog.ShowAsync();
    }

    public async Task<SshIdentityCreationRequest?> ShowCreateSshIdentityAsync(string machineName)
    {
        EnsureWindowRegistered();
        TextBox hostTextBox = new()
        {
            Header = _localizationService.GetString("SshIdentityHostLabel"),
            PlaceholderText = _localizationService.GetString("SshIdentityHostPlaceholder")
        };
        AutomationProperties.SetAutomationId(hostTextBox, "SshIdentityHost");
        PasswordBox passphraseBox = new()
        {
            Header = _localizationService.GetString("SshIdentityPassphraseLabel")
        };
        AutomationProperties.SetAutomationId(passphraseBox, "SshIdentityPassphrase");
        PasswordBox confirmationBox = new()
        {
            Header = _localizationService.GetString("SshIdentityPassphraseConfirmationLabel")
        };
        AutomationProperties.SetAutomationId(confirmationBox, "SshIdentityPassphraseConfirmation");
        TextBlock validationText = new()
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.WrapWholeWords,
            Visibility = Visibility.Collapsed
        };
        StackPanel content = new()
        {
            MaxWidth = 480,
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = string.Format(
                        _localizationService.GetString("SshIdentityCreateDialogDescription"),
                        machineName),
                    TextWrapping = TextWrapping.WrapWholeWords
                },
                hostTextBox,
                passphraseBox,
                confirmationBox,
                validationText
            }
        };
        ContentDialog dialog = new()
        {
            Title = _localizationService.GetString("SshIdentityCreateDialogTitle"),
            Content = content,
            PrimaryButtonText = _localizationService.GetString("SshIdentityCreateButton"),
            CloseButtonText = _localizationService.GetString("ConfirmationDialogCancelButton"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = _window!.Content.XamlRoot
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string host = hostTextBox.Text.Trim();
            string hostForValidation = host.Length >= 2 && host[0] == '[' && host[^1] == ']'
                ? host[1..^1]
                : host;
            string message = string.IsNullOrWhiteSpace(host)
                ? _localizationService.GetString("SshIdentityHostRequired")
                : Uri.CheckHostName(hostForValidation) == UriHostNameType.Unknown
                    ? _localizationService.GetString("SshIdentityHostInvalid")
                : !string.Equals(passphraseBox.Password, confirmationBox.Password, StringComparison.Ordinal)
                        ? _localizationService.GetString("SshIdentityPassphraseMismatch")
                        : "";
            validationText.Text = message;
            validationText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            args.Cancel = !string.IsNullOrEmpty(message);
        };
        ApplyTheme(dialog);
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? new SshIdentityCreationRequest(
                hostTextBox.Text.Trim(),
                passphraseBox.Password,
                confirmationBox.Password)
            : null;
    }

    public async Task ShowSshPublicKeyAsync(string publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        EnsureWindowRegistered();

        TextBox keyTextBox = new()
        {
            Header = _localizationService.GetString("SshPublicKeyTextBoxHeader"),
            Text = publicKey,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 112,
            MinWidth = 420
        };
        AutomationProperties.SetAutomationId(keyTextBox, "SshPublicKeyTextBox");
        Button copyButton = new()
        {
            Content = _localizationService.GetString("SshPublicKeyCopyButton"),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        AutomationProperties.SetAutomationId(copyButton, "SshPublicKeyCopyButton");
        copyButton.Click += (_, _) => _clipboardService.SetText(publicKey);

        ContentDialog dialog = new()
        {
            Title = _localizationService.GetString("SshPublicKeyDialogTitle"),
            Content = new StackPanel
            {
                Spacing = 12,
                Children = { keyTextBox, copyButton }
            },
            CloseButtonText = _localizationService.GetString("SshPublicKeyCloseButton"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);
        await dialog.ShowAsync();
    }

    public Task<int?> ShowCherryPickMainlineDialogAsync(GitCommit commit) => ShowParentDialogAsync(commit, "CherryPickMainline");

    public Task<int?> ShowHistoryParentDialogAsync(GitCommit commit) => ShowParentDialogAsync(commit, "HistoryEditParent");

    private async Task<int?> ShowParentDialogAsync(GitCommit commit, string prefix)
    {
        EnsureWindowRegistered();
        RadioButtons parentOptions = new()
        {
            Header = _localizationService.GetString(prefix + "DialogHeader"),
            SelectedIndex = 0
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(parentOptions, prefix + "Options");
        for (int index = 0; index < commit.ParentHashes.Count; index++)
        {
            string parentHash = commit.ParentHashes[index];
            string shortHash = parentHash.Length > 8 ? parentHash[..8] : parentHash;
            string relationship = _localizationService.GetString(index == 0
                ? "CommitParentMainline"
                : "CommitParentMergedHistory");
            parentOptions.Items.Add(string.Format(
                _localizationService.GetString("CherryPickMainlineParentOption"),
                index + 1,
                shortHash,
                relationship));
        }

        StackPanel content = new() { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = string.Format(
                _localizationService.GetString(prefix + "DialogMessage"),
                commit.ShortHash,
                commit.Title),
            TextWrapping = TextWrapping.WrapWholeWords
        });
        content.Children.Add(parentOptions);

        ContentDialog dialog = new()
        {
            Title = _localizationService.GetString(prefix + "DialogTitle"),
            Content = content,
            PrimaryButtonText = _localizationService.GetString(prefix + "DialogPrimaryButton"),
            CloseButtonText = _localizationService.GetString("ConfirmationDialogCancelButton"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? parentOptions.SelectedIndex + 1
            : null;
    }

    public async Task<bool> ConfirmCherryPickAsync(
        string branchName,
        IReadOnlyList<GitCommit> commits,
        GitCherryPickOptions options)
    {
        EnsureWindowRegistered();
        string messageKey = commits.Count == 1
            ? "CherryPickConfirmationDialogSingleMessage"
            : "CherryPickConfirmationDialogMultipleMessage";
        StackPanel content = new() { MinWidth = 440, Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = string.Format(
                _localizationService.GetString(messageKey),
                commits.Count,
                branchName),
            TextWrapping = TextWrapping.WrapWholeWords
        });
        content.Children.Add(new ListView
        {
            MaxHeight = 280,
            ItemsSource = commits
                .Select(commit => $"{commit.ShortHash}  {commit.Title}")
                .ToArray(),
            SelectionMode = ListViewSelectionMode.None
        });
        string optionMessageKey = options switch
        {
            { NoCommit: true } => "CherryPickNoCommitConfirmationNotice",
            { AppendSourceReference: true } => "CherryPickSourceConfirmationNotice",
            { AddSignOff: true } => "CherryPickSignOffConfirmationNotice",
            _ => ""
        };
        if (!string.IsNullOrEmpty(optionMessageKey))
        {
            content.Children.Add(new TextBlock
            {
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                    "TextFillColorSecondaryBrush"],
                Text = _localizationService.GetString(optionMessageKey),
                TextWrapping = TextWrapping.WrapWholeWords
            });
        }

        if (options.MainlineParentNumber is int mainlineParentNumber)
        {
            content.Children.Add(new TextBlock
            {
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                    "TextFillColorSecondaryBrush"],
                Text = string.Format(
                    _localizationService.GetString("CherryPickMainlineConfirmationNotice"),
                    mainlineParentNumber),
                TextWrapping = TextWrapping.WrapWholeWords
            });
        }

        ContentDialog dialog = new()
        {
            Title = _localizationService.GetString("CherryPickConfirmationDialogTitle"),
            Content = content,
            PrimaryButtonText = _localizationService.GetString("CherryPickConfirmationDialogPrimaryButton"),
            CloseButtonText = _localizationService.GetString("ConfirmationDialogCancelButton"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public async Task<TagConflictResolution> ShowTagConflictDialogAsync(
        string tagName,
        string localHash,
        string remoteHash,
        string remoteName)
    {
        EnsureWindowRegistered();
        TextBlock content = new()
        {
            Text = string.Format(
                _localizationService.GetString("RemoteTagConflictDialogMessage"),
                tagName,
                localHash,
                remoteName,
                remoteHash),
            TextWrapping = TextWrapping.WrapWholeWords
        };
        ContentDialog dialog = new()
        {
            Title = _localizationService.GetString("RemoteTagConflictDialogTitle"),
            Content = content,
            PrimaryButtonText = _localizationService.GetString("RemoteTagConflictReplaceButton"),
            SecondaryButtonText = _localizationService.GetString("RemoteTagConflictTemporaryButton"),
            CloseButtonText = _localizationService.GetString("ConfirmationDialogCancelButton"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => TagConflictResolution.ReplaceLocal,
            ContentDialogResult.Secondary => TagConflictResolution.OpenRemoteTemporarily,
            _ => TagConflictResolution.Cancel
        };
    }

    public async Task<string?> ShowTextInputAsync(TextInputDialogRequest request)
    {
        EnsureWindowRegistered();

        TextInputDialogViewModel viewModel = new(request, CreateValidationMessages());
        TextInputDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        string text = request.IsMultiline ? viewModel.Text : viewModel.Text.Trim();
        return !request.AllowEmpty && string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public async Task<CommitDialogResult?> ShowCommitDialogAsync(CommitDialogRequest request)
    {
        EnsureWindowRegistered();

        CommitDialogViewModel viewModel = ActivatorUtilities.CreateInstance<CommitDialogViewModel>(
            _serviceProvider,
            request);
        CommitDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary
            ? new CommitDialogResult(viewModel.Message, viewModel.IsAmendOperation)
            : null;
    }

    public async Task<BranchCreationRequest?> ShowCreateBranchDialogAsync(RepositoryInfo repository)
    {
        EnsureWindowRegistered();

        IReadOnlyList<OrphanBranchContentOption> orphanContentOptions =
        [
            new(
                OrphanBranchContentMode.Empty,
                _localizationService.GetString("BranchCreateOrphanEmptyContent")),
            new(
                OrphanBranchContentMode.StartPointSnapshot,
                _localizationService.GetString("BranchCreateOrphanSnapshotContent"))
        ];
        GitRevisionSelectorViewModel revisionSelector = CreateRevisionSelector(
            repository,
            [
                GitRevisionKind.Head,
                GitRevisionKind.Branch,
                GitRevisionKind.Tag,
                GitRevisionKind.Commit
            ],
            GitRevisionKind.Head,
            "HEAD");
        BranchCreateDialogViewModel viewModel = new(
            revisionSelector,
            orphanContentOptions,
            CreateValidationMessages());
        BranchCreateDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary
            ? viewModel.CreateRequest()
            : null;
    }

    public async Task<TagCreationRequest?> ShowCreateTagDialogAsync(IReadOnlyList<GitCommit> commits)
    {
        EnsureWindowRegistered();

        TagCreateDialogViewModel viewModel = ActivatorUtilities.CreateInstance<TagCreateDialogViewModel>(
            _serviceProvider, commits, CreateValidationMessages());
        TagCreateDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary || viewModel.SelectedCommit is null)
        {
            return null;
        }

        return new TagCreationRequest(
            viewModel.TagName.Trim(),
            viewModel.SelectedCommit.Hash,
            viewModel.IsAnnotated,
            viewModel.Message.Trim());
    }

    public async Task<string?> ShowRenameBranchDialogAsync(GitBranch branch)
    {
        string? branchName = await ShowTextInputAsync(new TextInputDialogRequest(
            _localizationService.GetString("BranchNameDialogTitle"),
            _localizationService.GetString("BranchNameDialogTextBoxHeader"),
            branch.Name,
            _localizationService.GetString("BranchNameDialogPrimaryButton"),
            _localizationService.GetString("BranchNameDialogCloseButton"),
            _localizationService.GetString("BranchNameDialogTextBoxPlaceholder")));

        return string.IsNullOrWhiteSpace(branchName) || branchName == branch.Name
            ? null
            : branchName;
    }

    public async Task<string?> ShowBranchDescriptionDialogAsync(GitBranch branch)
    {
        EnsureWindowRegistered();
        TextInputDialogViewModel viewModel = new(
            new TextInputDialogRequest(
                _localizationService.GetString("BranchDescriptionDialogTitle"),
                _localizationService.GetString("BranchDescriptionDialogTextBoxHeader"),
                branch.ConfigDescription,
                _localizationService.GetString("BranchDescriptionDialogPrimaryButton"),
                _localizationService.GetString("BranchDescriptionDialogCloseButton"),
                _localizationService.GetString("BranchDescriptionDialogPlaceholder"),
                isMultiline: true,
                allowEmpty: true),
            CreateValidationMessages());
        TextInputDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary
            ? viewModel.Text.Trim()
            : null;
    }

    public async Task<WorktreeCreationRequest?> ShowCreateWorktreeDialogAsync(
        RepositoryInfo repository,
        string path,
        string startPoint,
        string newBranchName = "",
        WorktreeCreationMode creationMode = WorktreeCreationMode.ExistingBranch,
        bool canUseExistingBranch = true,
        GitRevisionKind startPointKind = GitRevisionKind.Branch)
    {
        EnsureWindowRegistered();
        WorktreeCreationMode effectiveMode = !canUseExistingBranch
            && creationMode == WorktreeCreationMode.ExistingBranch
                ? WorktreeCreationMode.NewBranch
                : creationMode;
        IReadOnlyList<GitRevisionKind> availableKinds = effectiveMode == WorktreeCreationMode.ExistingBranch
            ? [GitRevisionKind.Branch]
            : [
                GitRevisionKind.Head,
                GitRevisionKind.Branch,
                GitRevisionKind.Tag,
                GitRevisionKind.Commit
            ];
        GitRevisionSelectorViewModel revisionSelector = CreateRevisionSelector(
            repository,
            availableKinds,
            startPointKind,
            startPoint,
            includeRemoteBranches: effectiveMode != WorktreeCreationMode.ExistingBranch);
        WorktreeCreateDialogViewModel viewModel = new(
            revisionSelector,
            path,
            newBranchName,
            creationMode,
            canUseExistingBranch,
            CreateValidationMessages());
        WorktreeCreateDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary
            ? viewModel.CreateRequest()
            : null;
    }

    public async Task<SubmoduleAddRequest?> ShowAddSubmoduleDialogAsync(string defaultPath)
    {
        EnsureWindowRegistered();
        SubmoduleAddDialogViewModel viewModel = new(defaultPath);
        SubmoduleAddDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary
            ? viewModel.CreateRequest()
            : null;
    }

    public async Task<GitUrlRewrite?> ShowGitUrlRewriteDialogAsync(GitUrlRewrite? rewrite = null)
    {
        EnsureWindowRegistered();
        GitUrlRewriteDialogViewModel viewModel = new(rewrite);
        GitUrlRewriteDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary
            ? viewModel.CreateRewrite()
            : null;
    }

    public async Task<GitArchiveDialogResult?> ShowArchiveDialogAsync(RepositoryInfo repository)
    {
        EnsureWindowRegistered();
        GitRevisionSelectorViewModel revisionSelector = CreateRevisionSelector(
            repository,
            [
                GitRevisionKind.Head,
                GitRevisionKind.Branch,
                GitRevisionKind.Tag,
                GitRevisionKind.Commit
            ],
            GitRevisionKind.Head,
            "HEAD");
        ArchiveDialogViewModel viewModel = new(revisionSelector);
        ArchiveDialog dialog = new(viewModel)
        {
            XamlRoot = _window!.Content.XamlRoot
        };
        ApplyTheme(dialog);

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary
            && viewModel.RevisionSelector.ResolvedRevision is not null
                ? viewModel.CreateResult()
                : null;
    }

    public async Task<string?> ShowSelectRevisionAsync(RepositoryInfo repository, string initialValue, GitRevisionKind selectedKind)
    {
        EnsureWindowRegistered();
        using GitRevisionSelectorViewModel viewModel = CreateRevisionSelector(repository,
            [GitRevisionKind.Head, GitRevisionKind.Branch, GitRevisionKind.Tag, GitRevisionKind.Commit], selectedKind, initialValue);
        RevisionSelectDialog dialog = new(viewModel) { XamlRoot = _window!.Content.XamlRoot };
        ApplyTheme(dialog);
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? viewModel.StartPoint.Trim() : null;
    }

    private GitRevisionSelectorViewModel CreateRevisionSelector(
        RepositoryInfo repository,
        IReadOnlyList<GitRevisionKind> availableKinds,
        GitRevisionKind selectedKind,
        string initialValue,
        bool includeRemoteBranches = true)
    {
        return new GitRevisionSelectorViewModel(
            repository,
            _serviceProvider.GetRequiredService<IGitService>(),
            _localizationService,
            availableKinds,
            selectedKind,
            initialValue,
            includeRemoteBranches);
    }

    private DialogValidationMessages CreateValidationMessages()
    {
        return new DialogValidationMessages(
            _localizationService.GetString("ValidationRequiredField"),
            _localizationService.GetString("ValidationSelectionRequired"));
    }

    private static void AddSshIdentityDetail(StackPanel content, string label, string value)
    {
        content.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"]
        });
        content.Children.Add(new TextBlock
        {
            Text = value,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.WrapWholeWords
        });
    }

    private void EnsureWindowRegistered()
    {
        if (_window?.Content?.XamlRoot is null)
        {
            throw new InvalidOperationException("The main window must be registered before showing dialogs.");
        }
    }

    private void ApplyTheme(ContentDialog dialog)
    {
        dialog.Style = (Style)Application.Current.Resources["ApplicationContentDialogStyle"];

        if (_window?.Content is FrameworkElement rootElement)
        {
            dialog.RequestedTheme = rootElement.ActualTheme;
        }
    }
}
