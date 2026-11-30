using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SimpleGit11.Models;

namespace SimpleGit11.Services;

public interface IGitRemoteService
{
    Task<IReadOnlyList<GitRemote>> GetRemotesAsync(
        RepositoryInfo repository,
        CancellationToken cancellationToken = default);

    Task<GitCurrentBranchRemoteStatus> GetCurrentBranchRemoteStatusAsync(
        RepositoryInfo repository,
        GitRemote? defaultRemote,
        CancellationToken cancellationToken = default);

    Task<GitCommitPage> GetCommitsPageAsync(
        RepositoryInfo repository,
        string revisionRange,
        int skip,
        int count);

    Task<GitCommitPage> GetComparisonCommitsPageAsync(
        RepositoryInfo repository,
        string leftRevision,
        string rightRevision,
        string leftLabel,
        string rightLabel,
        int skip,
        int count);

    Task<GitCommitPage> GetOutgoingCommitsPageAsync(
        RepositoryInfo repository,
        GitRemote remote,
        BranchSynchronizationItem branch,
        int skip,
        int count);

    Task<GitCommitPage> GetIncomingCommitsPageAsync(
        RepositoryInfo repository,
        BranchSynchronizationItem branch,
        int skip,
        int count);

    Task<SynchronizationSnapshot> GetSynchronizationSnapshotAsync(
        RepositoryInfo repository,
        GitRemote remote,
        CancellationToken cancellationToken = default);

    Task<SynchronizationSnapshot> GetLocalSynchronizationSnapshotAsync(
        RepositoryInfo repository,
        GitRemote remote,
        SynchronizationSnapshot? knownSnapshot = null,
        CancellationToken cancellationToken = default);

    Task<SynchronizationSnapshot> GetConfiguredSynchronizationSnapshotAsync(
        RepositoryInfo repository,
        GitRemote defaultRemote,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? fetchedTagReferences = null);

    Task<SynchronizationSnapshot> GetLocalConfiguredSynchronizationSnapshotAsync(
        RepositoryInfo repository,
        GitRemote defaultRemote,
        SynchronizationSnapshot? knownSnapshot = null,
        CancellationToken cancellationToken = default);

    Task<DateTimeOffset?> GetLastFetchTimeAsync(
        RepositoryInfo repository,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> FetchAsync(
        RepositoryInfo repository,
        GitRemote remote,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> FetchBranchesAsync(
        RepositoryInfo repository,
        GitRemote remote,
        CancellationToken cancellationToken = default);

    Task<(GitRemoteOperationResult Result, IReadOnlyDictionary<string, string>? TagReferences)> FetchSynchronizationRemotesAsync(
        RepositoryInfo repository,
        GitRemote defaultRemote,
        CancellationToken cancellationToken = default,
        bool captureTagReferences = false);

    Task<GitRemoteOperationResult> PullAsync(
        RepositoryInfo repository,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> PullAsync(
        RepositoryInfo repository,
        string remoteName,
        string branchName,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> PushBranchAsync(
        RepositoryInfo repository,
        string remoteName,
        string branchName,
        bool forceWithLease,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> PushTagAsync(
        RepositoryInfo repository,
        GitRemote remote,
        string tagName,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> PushAsync(
        RepositoryInfo repository,
        GitPushRequest request,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> AddRemoteAsync(
        RepositoryInfo repository,
        string name,
        string url,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> CheckAccessAsync(
        RepositoryInfo repository,
        string url,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> SetRemoteUrlAsync(
        RepositoryInfo repository,
        GitRemote remote,
        string url,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> RenameRemoteAsync(
        RepositoryInfo repository,
        GitRemote remote,
        string newName);


    Task<GitRemoteOperationResult> RemoveRemoteAsync(
        RepositoryInfo repository,
        GitRemote remote,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> DeleteBranchAsync(
        RepositoryInfo repository,
        GitRemote remote,
        string branchName,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> FetchTagAsync(
        RepositoryInfo repository,
        GitRemote remote,
        string tagName,
        bool force,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GitTag>> GetRemoteTagsAsync(
        RepositoryInfo repository,
        GitRemote remote,
        CancellationToken cancellationToken = default);

    Task<GitRemoteOperationResult> DeleteTagAsync(
        RepositoryInfo repository,
        GitRemote remote,
        string tagName,
        CancellationToken cancellationToken = default);
}
