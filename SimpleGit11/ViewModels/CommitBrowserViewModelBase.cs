using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimpleGit11.Extensions;
using SimpleGit11.Messages;
using SimpleGit11.Models;
using SimpleGit11.Presentation.Commits;
using SimpleGit11.Services;
using SimpleGit11.Services.Git;

namespace SimpleGit11.ViewModels;

public abstract partial class CommitBrowserViewModelBase : CommitDetailsViewModel
{
    protected const int CommitPageSize = 300;
    private readonly List<GitCommit> _allCommits = [];
    private IReadOnlySet<string>? _matchingCommitHashes;
    private string _exactFilePathSearchText = "";
    private bool _isCommitGraphVisible = true;
    private CommitBrowserRowViewItem? _selectedCommitRow;

    protected CommitBrowserViewModelBase(
        MainWindowViewModel mainWindowViewModel,
        IGitService gitService,
        ILocalizationService localizationService,
        IClipboardService clipboardService,
        IAsyncCommandExecutor asyncCommandExecutor,
        ISettingsService settingsService,
        IMessenger messenger,
        string noCommitSelectedMessageKey,
        string selectCommitFileMessageKey,
        string openRepositoryMessageKey)
        : base(
            mainWindowViewModel,
            gitService,
            localizationService,
            clipboardService,
            asyncCommandExecutor,
            settingsService,
            messenger,
            noCommitSelectedMessageKey,
            selectCommitFileMessageKey,
            openRepositoryMessageKey)
    {
        SearchText = "";
        FilterFromTime = TimeSpan.Zero;
        FilterToTime = new TimeSpan(23, 59, 0);
        DiffSearch.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(DiffSearchViewModel.IsBusy) or nameof(DiffSearchViewModel.SearchHistory))
            {
                OnPropertyChanged(nameof(IsLoadRemainingHistoryVisible));
            }
        };
    }

    public ObservableCollection<GitCommit> Commits { get; } = [];

    public virtual bool IsCommitHistoryAvailable => true;

    public virtual bool IsCommitDetailsAvailable => IsCommitHistoryAvailable;

    [ObservableProperty]
    public partial bool IsCommitListVisible { get; set; } = true;

    [ObservableProperty]
    public partial bool IsFileListVisible { get; set; } = true;

    [ObservableProperty]
    public partial bool IsDiffVisible { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommitDetailsBlockVisibility))]
    public partial bool IsCommitDetailsBlockVisible { get; set; }

    public Visibility CommitDetailsBlockVisibility => IsCommitDetailsAvailable && IsCommitDetailsBlockVisible
        ? Visibility.Visible
        : Visibility.Collapsed;

    [RelayCommand]
    private void OnOpenReference(GitCommitReference? reference)
    {
        if (reference is not null && _mainWindowViewModel.CurrentRepository is not null)
        {
            _mainWindowViewModel.RequestNavigation(AppNavigationTarget.Branches, reference);
        }
    }

    public ObservableCollection<CommitBrowserRowViewItem> CommitRows { get; } = [];

    public ObservableCollection<GitCommit> SelectedCommits { get; } = [];

    [ObservableProperty]
    public partial bool IsUpdatingCommitRows { get; private set; }

    public ObservableCollection<CommitParentViewItem> ParentCommits { get; } = [];

    public CommitBrowserRowViewItem? SelectedCommitRow
    {
        get => _selectedCommitRow;
        set
        {
            if (value is { IsSelectable: false }) { return; }
            if (SetProperty(ref _selectedCommitRow, value))
            {
                SelectedCommit = value?.Commit;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCommitFilterApplied))]
    public partial string SearchText { get; set; }

    partial void OnSearchTextChanged(string value)
    {
        if (!string.IsNullOrEmpty(_exactFilePathSearchText)
            && !string.Equals(_exactFilePathSearchText, value, StringComparison.Ordinal))
        {
            _exactFilePathSearchText = "";
        }

        ApplyFilters();
        RefreshChangedFilesFilter();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCommitFilterApplied))]
    public partial bool IsMainlineOnly { get; set; }

    partial void OnIsMainlineOnlyChanged(bool value)
    {
        ApplyFilters();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCommitFilterApplied))]
    public partial bool IsTagsOnly { get; set; }

    partial void OnIsTagsOnlyChanged(bool value)
    {
        ApplyFilters();
    }

    public bool IsCommitGraphVisible
    {
        get => _isCommitGraphVisible;
        set
        {
            if (SetProperty(ref _isCommitGraphVisible, value))
            {
                UpdateCommitRowGraphs();
                OnPropertyChanged(nameof(CommitGraphToggleText));
            }
        }
    }

    public string CommitGraphToggleText => IsCommitGraphVisible
        ? _localizationService.GetString("HideCommitGraphMenuFlyoutItemText")
        : _localizationService.GetString("ShowCommitGraphMenuFlyoutItemText");

    [RelayCommand(CanExecute = nameof(CanToggleCommitGraph))]
    private void OnToggleCommitGraph()
    {
        IsCommitGraphVisible = !IsCommitGraphVisible;
    }

    private bool CanToggleCommitGraph() => !IsHistoryEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCommitFilterApplied))]
    [NotifyPropertyChangedFor(nameof(IsFilterFromTimeEnabled))]
    public partial DateTimeOffset? FilterFromDate { get; set; }

    partial void OnFilterFromDateChanged(DateTimeOffset? value)
    {
        ApplyFilters();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterFromTimeText))]
    public partial TimeSpan FilterFromTime { get; set; }

    partial void OnFilterFromTimeChanged(TimeSpan value)
    {
        ApplyFilters();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCommitFilterApplied))]
    [NotifyPropertyChangedFor(nameof(IsFilterToTimeEnabled))]
    public partial DateTimeOffset? FilterToDate { get; set; }

    partial void OnFilterToDateChanged(DateTimeOffset? value)
    {
        ApplyFilters();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterToTimeText))]
    public partial TimeSpan FilterToTime { get; set; }

    partial void OnFilterToTimeChanged(TimeSpan value)
    {
        ApplyFilters();
    }

    public bool IsFilterFromTimeEnabled => FilterFromDate.HasValue;

    public bool IsFilterToTimeEnabled => FilterToDate.HasValue;

    public string FilterFromTimeText => FilterFromTime.ToString(@"hh\:mm");

    public string FilterToTimeText => FilterToTime.ToString(@"hh\:mm");

    public bool IsCommitFilterApplied => CreateFilterCriteria().IsApplied;

    [RelayCommand]
    private void OnClearFilterFromDate()
    {
        FilterFromDate = null;
        FilterFromTime = TimeSpan.Zero;
    }

    [RelayCommand]
    private void OnClearFilterToDate()
    {
        FilterToDate = null;
        FilterToTime = new TimeSpan(23, 59, 0);
    }

    [RelayCommand]
    private void OnResetCommitFilters()
    {
        ClearCommitFilters();
    }

    public bool HasParentCommits => ParentCommits.Count > 0;

    public virtual string CommitsTitle => PluralizationService.FormatCommitCount(
        Commits.Count,
        _localizationService);

    public string LoadRemainingCommitsButtonText => _localizationService.GetString("LoadRemainingCommitsButtonText");

    public bool IsLoadRemainingHistoryVisible => HasRemainingHistory
        && !IsHistoryEditing
        && _matchingCommitHashes is null
        && !(DiffSearch.SearchHistory && DiffSearch.IsBusy);

    protected virtual bool HasRemainingHistory => false;

    protected static async Task<IReadOnlyList<GitCommit>> LoadRemainingCommitPagesAsync(
        Func<int, int, Task<GitCommitPage>> loadPageAsync,
        int offset,
        CancellationToken cancellationToken)
    {
        List<GitCommit> commits = [];
        GitCommitPage page;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            page = await loadPageAsync(offset, CommitPageSize);
            commits.AddRange(page.Commits);
            offset += page.Commits.Count;
        }
        while (page.HasMore && page.Commits.Count > 0);

        return commits;
    }

    protected IReadOnlyList<GitCommit> AllCommits => _allCommits;

    protected virtual bool ShowsCommitGraph => false;

    public virtual bool IsCommitSearchEnabled => true;
    public virtual ListViewSelectionMode CommitSelectionMode => ListViewSelectionMode.Single;

    public virtual bool IsHistoryEditing => false;
    public virtual bool IsCommitContentUnavailable => false;
    public bool IsCommitContentAvailable => !IsCommitContentUnavailable;
    public override string SelectedCommitMessage => SelectedCommitRow?.DisplayMessage ?? base.SelectedCommitMessage;

    protected bool HasUnfilteredCommits => _allCommits.Count > 0;

    protected virtual bool CanEditCommitMessage()
    {
        return false;
    }

    protected virtual Task EditCommitMessageCoreAsync()
    {
        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanEditCommitMessage), FlowExceptionsToTaskScheduler = true)]
    private Task OnEditCommitMessageAsync()
    {
        return _asyncCommandExecutor.ExecuteAsync(EditCommitMessageCoreAsync);
    }

    protected void ReplaceCommits(IEnumerable<GitCommit> commits)
    {
        IReadOnlyList<GitCommit> snapshot = CollectionSynchronization.ReuseItems(
            _allCommits, commits, commit => commit.Hash, (previous, current) => previous.HasSameSnapshot(current));
        if (!ReferenceEquals(snapshot, _allCommits))
        {
            _allCommits.Clear();
            _allCommits.AddRange(snapshot);
        }
        ApplyFilters();
    }

    protected void ClearCommits()
    {
        _allCommits.Clear();
        Commits.Clear();
        CommitRows.Clear();
        SetSelectedCommits([]);
        SelectedCommit = null;
        SelectedCommitRow = null;
        RefreshParentCommits();
        OnPropertyChanged(nameof(CommitsTitle));
        OnCommitFilterChanged();
    }

    protected void AppendCommits(IEnumerable<GitCommit> commits)
    {
        HashSet<string> existingHashes = _allCommits
            .Select(commit => commit.Hash)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (GitCommit commit in commits)
        {
            if (!existingHashes.Add(commit.Hash))
            {
                continue;
            }

            _allCommits.Add(commit);
        }

        ApplyFilters();
    }

    protected override async Task<GitCommit> ResolveSearchCommitAsync(
        GitCommit commit, CancellationToken cancellationToken)
    {
        GitCommit? loaded = FindLoadedCommit(commit.Hash);
        if (loaded is not null) { return loaded; }

        await LoadRemainingSearchCommitsAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return FindLoadedCommit(commit.Hash) ?? commit;
    }

    protected override void SelectSearchCommit(GitCommit commit) => SelectSingleCommit(commit);

    protected override void ApplyCommitSearchFilter()
    {
        IReadOnlySet<string>? hashes = DiffSearch.MatchingCommitHashes;
        if (ReferenceEquals(_matchingCommitHashes, hashes)) { return; }
        _matchingCommitHashes = hashes;
        OnPropertyChanged(nameof(IsLoadRemainingHistoryVisible));
        if (!IsHistoryEditing) { ApplyFilters(); }
    }

    private GitCommit? FindLoadedCommit(string hash) =>
        _allCommits.FirstOrDefault(commit => commit.Hash == hash);

    protected virtual void OnCommitFilterChanged()
    {
    }

    protected virtual void OnBrowserSelectedCommitChanged()
    {
    }

    protected virtual void OnCommitSelectionChanged()
    {
    }

    public void SetSelectedCommits(IEnumerable<GitCommit> commits)
    {
        SelectedCommits.SynchronizeWith(commits, commit => commit.Hash);

        OnCommitSelectionChanged();
    }

    private void SelectSingleCommit(GitCommit? commit)
    {
        CommitBrowserRowViewItem? previousRow = SelectedCommitRow;
        // The view restores the selection when SelectedCommitRow changes.
        SetSelectedCommits(commit is null ? [] : [commit]);
        SelectedCommit = commit;
        if (ReferenceEquals(previousRow, SelectedCommitRow))
        {
            OnPropertyChanged(nameof(SelectedCommitRow));
        }
    }

    protected sealed override void OnSelectedCommitChanged()
    {
        SynchronizeSelectedCommitRow();
        RefreshParentCommits();
        OnBrowserSelectedCommitChanged();
    }

    protected override bool ShouldIncludeChangedFile(GitChangedFile file)
    {
        return !IsExactFilePathSearch
            || string.Equals(file.Path, _exactFilePathSearchText, StringComparison.Ordinal);
    }

    private void ApplyFilters()
    {
        string? selectedHash = SelectedCommit?.Hash;
        HashSet<string> selectedHashes = SelectedCommits.Select(commit => commit.Hash)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<GitCommit> filteredCommits = CommitBrowserFilter.Apply(
            _allCommits,
            CreateFilterCriteria());
        if (_matchingCommitHashes is not null)
        {
            filteredCommits = filteredCommits.Where(commit => _matchingCommitHashes.Contains(commit.Hash)).ToArray();
        }

        IsUpdatingCommitRows = true;
        try
        {
            Commits.SynchronizeWith(filteredCommits, commit => commit.Hash);
            DiffSearch.SetVisibleCommits(filteredCommits);

            RebuildCommitRows(filteredCommits);

            GitCommit? selectedCommit = Commits.FirstOrDefault(commit =>
                string.Equals(commit.Hash, selectedHash, StringComparison.OrdinalIgnoreCase))
                ?? Commits.FirstOrDefault();
            if (_matchingCommitHashes is not null
                && !string.Equals(selectedCommit?.Hash, selectedHash, StringComparison.OrdinalIgnoreCase))
            {
                SelectSingleCommit(selectedCommit);
            }
            else
            {
                SelectedCommit = selectedCommit;
                SynchronizeSelectedCommitRow();
                SetSelectedCommits(Commits.Where(commit => selectedHashes.Contains(commit.Hash)));
            }
            OnPropertyChanged(nameof(CommitsTitle));
            OnCommitFilterChanged();
        }
        finally { IsUpdatingCommitRows = false; }
    }

    private void RebuildCommitRows(IReadOnlyList<GitCommit> filteredCommits)
    {
        if (CommitRows.Count == filteredCommits.Count
            && CommitRows.Select(row => row.Commit).SequenceEqual(filteredCommits)) { return; }

        bool showGraph = ShowsCommitGraph && IsCommitGraphVisible;
        CommitGraphLayout? layout = showGraph
            ? CommitGraphLayoutBuilder.Build(_allCommits,
                filteredCommits.Select(commit => commit.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase), IsMainlineOnly)
            : null;
        Dictionary<string, CommitBrowserRowViewItem> existing = CommitRows
            .Where(row => !row.HasEditIndicator).ToDictionary(row => row.Commit.Hash);
        List<CommitBrowserRowViewItem> rows = [];
        foreach (GitCommit commit in filteredCommits)
        {
            CommitGraphRow graph = layout is not null && layout.Rows.TryGetValue(commit.Hash, out CommitGraphRow? found)
                ? found : CommitGraphRow.Empty;
            string description = showGraph ? GetAccessibleGraphDescription(commit, graph) : "";
            if (existing.TryGetValue(commit.Hash, out CommitBrowserRowViewItem? row)
                && ReferenceEquals(row.Commit, commit))
            {
                row.UpdateGraph(graph, showGraph, description);
            }
            else { row = new CommitBrowserRowViewItem(commit, graph, showGraph, description); }
            rows.Add(row);
        }
        CommitRows.SynchronizeWith(rows, row => row.Commit.Hash);
    }

    private void UpdateCommitRowGraphs()
    {
        if (!ShowsCommitGraph || !IsCommitGraphVisible)
        {
            foreach (CommitBrowserRowViewItem row in CommitRows)
            {
                row.UpdateGraph(CommitGraphRow.Empty, false, "");
            }

            return;
        }

        HashSet<string> visibleHashes = Commits
            .Select(commit => commit.Hash)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        CommitGraphLayout layout = CommitGraphLayoutBuilder.Build(
            _allCommits,
            visibleHashes,
            IsMainlineOnly);

        foreach (CommitBrowserRowViewItem row in CommitRows)
        {
            CommitGraphRow graph = layout.Rows.TryGetValue(row.Commit.Hash, out CommitGraphRow? graphRow)
                ? graphRow
                : CommitGraphRow.Empty;
            row.UpdateGraph(graph, true, GetAccessibleGraphDescription(row.Commit, graph));
        }
    }

    private string GetAccessibleGraphDescription(GitCommit commit, CommitGraphRow graph)
    {
        bool hasCollapsedConnection = graph.Segments.Any(segment => segment.IsCollapsed);
        if (commit.IsMerge && hasCollapsedConnection)
        {
            return string.Format(
                _localizationService.GetString("CommitGraphMergeFilteredDescription"),
                commit.ParentCount);
        }

        if (commit.IsMerge)
        {
            return string.Format(
                _localizationService.GetString("CommitGraphMergeDescription"),
                commit.ParentCount);
        }

        return hasCollapsedConnection
            ? _localizationService.GetString("CommitGraphFilteredDescription")
            : "";
    }

    private void SynchronizeSelectedCommitRow()
    {
        CommitBrowserRowViewItem? row = SelectedCommit is null
            ? null
            : CommitRows.FirstOrDefault(item => string.Equals(
                item.Commit.Hash,
                SelectedCommit.Hash,
                StringComparison.OrdinalIgnoreCase));
        SetProperty(ref _selectedCommitRow, row, nameof(SelectedCommitRow));
        OnPropertyChanged(nameof(SelectedCommitMessage));
    }

    private CommitFilterCriteria CreateFilterCriteria() => new(
        IsMainlineOnly,
        FilterFromDate,
        FilterFromTime,
        FilterToDate,
        FilterToTime,
        SearchText,
        _exactFilePathSearchText,
        IsTagsOnly);

    [RelayCommand(CanExecute = nameof(CanFilterByChangedFile))]
    private void OnFilterByChangedFile(GitChangedFile? changedFile)
    {
        if (!IsCommitSearchEnabled) { return; }
        if (changedFile is null)
        {
            return;
        }

        string filePath = changedFile.Path;
        _exactFilePathSearchText = filePath;
        if (string.Equals(SearchText, filePath, StringComparison.Ordinal))
        {
            ApplyFilters();
            RefreshChangedFilesFilter();
            return;
        }

        SearchText = filePath;
    }

    private bool IsExactFilePathSearch => !string.IsNullOrEmpty(_exactFilePathSearchText)
        && string.Equals(_exactFilePathSearchText, SearchText, StringComparison.Ordinal);

    private bool CanFilterByChangedFile(GitChangedFile? changedFile) => IsCommitSearchEnabled && changedFile is not null;

    [RelayCommand(CanExecute = nameof(CanNavigateToParentCommit))]
    private void OnNavigateToParentCommit(CommitParentViewItem? parent)
    {
        if (IsHistoryEditing) { return; }
        if (parent is null)
        {
            return;
        }

        GitCommit? parentCommit = _allCommits.FirstOrDefault(commit =>
            string.Equals(commit.Hash, parent.Hash, StringComparison.OrdinalIgnoreCase));
        if (parentCommit is null)
        {
            ShowNotification(
                AppNotificationSeverity.Informational,
                string.Format(_localizationService.GetString("ParentCommitNotLoaded"), parent.Hash));
            return;
        }

        ClearCommitFilters();

        GitCommit? selectedParent = Commits.FirstOrDefault(commit =>
            string.Equals(commit.Hash, parent.Hash, StringComparison.OrdinalIgnoreCase));
        SelectSingleCommit(selectedParent);
    }

    private bool CanNavigateToParentCommit(CommitParentViewItem? parent) => !IsHistoryEditing && parent is not null;

    private void ClearCommitFilters()
    {
        IsMainlineOnly = false;
        IsTagsOnly = false;
        FilterFromDate = null;
        FilterFromTime = TimeSpan.Zero;
        FilterToDate = null;
        FilterToTime = new TimeSpan(23, 59, 0);
        SearchText = "";
    }

    private void RefreshParentCommits()
    {
        ParentCommits.Clear();
        if (SelectedCommit is not null)
        {
            for (int index = 0; index < SelectedCommit.ParentHashes.Count; index++)
            {
                string parentHash = SelectedCommit.ParentHashes[index];
                GitCommit? parentCommit = _allCommits.FirstOrDefault(commit =>
                    string.Equals(commit.Hash, parentHash, StringComparison.OrdinalIgnoreCase));
                string relationshipKey = index == 0
                    ? "CommitParentMainline"
                    : "CommitParentMergedHistory";

                ParentCommits.Add(new CommitParentViewItem(
                    parentHash,
                    _localizationService.GetString(relationshipKey),
                    parentCommit,
                    _localizationService.GetString("CommitParentUnavailable"),
                    _localizationService.GetString("CommitParentTooltipTitle"),
                    index > 0));
            }
        }

        OnPropertyChanged(nameof(HasParentCommits));
    }
}
