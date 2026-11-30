using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Services.Git.Execution;
using SimpleGit11.Tests.TestInfrastructure;

namespace SimpleGit11.Tests.Services;

[TestClass]
public sealed class GitSynchronizationTagLoadingTests
{
    [TestMethod]
    public async Task Snapshot_UsesRemoteTagNamesAndRetainsThemAcrossLocalRefreshes()
    {
        await using TemporaryGitRepository origin = await TemporaryGitRepository.CreateAsync();
        await using TemporaryGitRepository local = await TemporaryGitRepository.CreateAsync();
        origin.WriteFile("tracked.txt", "origin");
        await origin.CommitAllAsync();
        await origin.RunGitAsync("tag", "published");
        await origin.RunGitAsync("tag", "-a", "remote-only", "-m", "remote-only");
        local.WriteFile("tracked.txt", "local");
        await local.CommitAllAsync();
        await local.RunGitAsync("tag", "local-only");
        await local.RunGitAsync("remote", "add", "origin", origin.Repository.Path);
        await local.RunGitAsync("fetch", "--no-tags", "origin", "refs/tags/published:refs/tags/published");

        RecordingRunner runner = new();
        GitRemoteService service = new(new GitTagService(runner), new GitConfigService(runner), runner);
        GitRemote remote = new("origin", origin.Repository.Path, origin.Repository.Path);
        SynchronizationSnapshot snapshot = await service.GetConfiguredSynchronizationSnapshotAsync(local.Repository, remote);
        Assert.AreEqual(1, snapshot.IncomingTagCount);
        Assert.AreEqual("local-only", snapshot.TagsToPush.Single().Name);

        snapshot = await service.GetLocalConfiguredSynchronizationSnapshotAsync(local.Repository, remote, snapshot);
        Assert.AreEqual(1, snapshot.IncomingTagCount);
        await local.RunGitAsync("fetch", "--no-tags", "origin", "refs/tags/remote-only:refs/tags/remote-only");
        snapshot = await service.GetLocalConfiguredSynchronizationSnapshotAsync(local.Repository, remote, snapshot);
        Assert.AreEqual(0, snapshot.IncomingTagCount);
        Assert.AreEqual("local-only", snapshot.TagsToPush.Single().Name);
        Assert.AreEqual(1, runner.RemoteTagRequests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StartupFetch_ReusesActiveRemoteTagsUnlessRefspecFiltersThem(bool excludeTag)
    {
        await using TemporaryGitRepository origin = await TemporaryGitRepository.CreateAsync();
        await using TemporaryGitRepository local = await TemporaryGitRepository.CreateAsync();
        origin.WriteFile("tracked.txt", "origin");
        await origin.CommitAllAsync();
        await origin.RunGitAsync("tag", "published");
        await origin.RunGitAsync("tag", "-a", "annotated", "-m", "annotated");
        string target = (await origin.RunGitAsync("rev-parse", "HEAD")).Trim();
        string annotation = (await origin.RunGitAsync("rev-parse", "refs/tags/annotated")).Trim();

        local.WriteFile("tracked.txt", "local");
        await local.CommitAllAsync();
        await local.RunGitAsync("tag", "local-only");
        await local.RunGitAsync("remote", "add", "origin", origin.Repository.Path);
        await local.RunGitAsync("fetch", "--tags", "origin");
        await local.RunGitAsync("remote", "add", "backup", ".");
        await local.RunGitAsync("config", "remote.pushDefault", "backup");
        await origin.RunGitAsync("tag", "new");
        if (excludeTag)
        {
            await local.RunGitAsync("config", "--add", "remote.origin.fetch", "^refs/tags/published");
        }

        RecordingRunner runner = new();
        GitRemoteService service = new(new GitTagService(runner), new GitConfigService(runner), runner);
        GitRemote remote = new("origin", origin.Repository.Path, origin.Repository.Path);
        (_, IReadOnlyDictionary<string, string>? tags) = await service.FetchSynchronizationRemotesAsync(
            local.Repository, remote, captureTagReferences: true);
        SynchronizationSnapshot snapshot = await service.GetConfiguredSynchronizationSnapshotAsync(
            local.Repository, remote, fetchedTagReferences: tags);

        if (excludeTag)
        {
            Assert.IsNull(tags);
        }
        else
        {
            Assert.IsNotNull(tags);
            Assert.HasCount(3, tags);
            Assert.AreEqual(annotation, tags["annotated"]);
            Assert.AreEqual(target, tags["published"]);
            Assert.AreEqual(target, tags["new"]);
        }

        Assert.HasCount(2, runner.Fetches);
        Assert.AreEqual("backup", runner.Fetches[1]);
        Assert.AreEqual(excludeTag ? 1 : 0, runner.RemoteTagRequests);
        Assert.IsTrue(snapshot.Tags.Single(tag => tag.Name == "local-only").NeedsPublishing);
        Assert.IsTrue(snapshot.Tags.Single(tag => tag.Name == "published").IsPublishedToRemote);
        Assert.IsTrue(snapshot.Tags.Single(tag => tag.Name == "new").IsPublishedToRemote);
        TagSynchronizationItem annotated = snapshot.Tags.Single(tag => tag.Name == "annotated");
        Assert.AreEqual(annotation, annotated.RemoteReferenceObjectHash);
        Assert.AreEqual(target, annotated.RemoteObjectHash);
        Assert.IsFalse(annotated.HasConflict);
    }

    [TestMethod]
    public async Task Snapshot_ReadsBranchesAndBothTagListsConcurrentlyAndPreservesTagStates()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        ConcurrentReadRunner runner = new(timeout.Token);
        SynchronizationSnapshot snapshot = await ReadSnapshotAsync(runner, timeout.Token);

        Assert.AreEqual(3, runner.StartedReads);
        Assert.AreEqual(1, runner.RemoteRequests);
        Assert.HasCount(3, snapshot.Tags);
        Assert.IsFalse(snapshot.Tags.Single(tag => tag.Name == "published").NeedsSynchronization);
        Assert.IsTrue(snapshot.Tags.Single(tag => tag.Name == "conflicting").HasConflict);
        Assert.IsTrue(snapshot.Tags.Single(tag => tag.Name == "new").NeedsPublishing);
    }

    [TestMethod]
    public async Task Snapshot_RemoteFailureIsPropagatedInsteadOfShowingTagsAsUnpublished()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        ConcurrentReadRunner runner = new(timeout.Token) { FailRemote = true };
        await Assert.ThrowsAsync<GitCommandException>(() => ReadSnapshotAsync(runner, timeout.Token));
        Assert.AreEqual(3, runner.StartedReads);
    }

    [TestMethod]
    public async Task Snapshot_CancelsPendingRemoteTagRequest()
    {
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
        ConcurrentReadRunner runner = new(cancellation.Token) { WaitForCancellation = true };
        Task<SynchronizationSnapshot> task = ReadSnapshotAsync(runner, cancellation.Token);
        await runner.AllReadsStarted.Task.WaitAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => task);
    }

    private static Task<SynchronizationSnapshot> ReadSnapshotAsync(ConcurrentReadRunner runner, CancellationToken token)
    {
        GitRemoteService service = new(new GitTagService(runner), new GitConfigService(runner), runner);
        return service.GetConfiguredSynchronizationSnapshotAsync(
            new RepositoryInfo("C:/repo", "repo", "main"), new GitRemote("origin", ".", "."), token);
    }

    private sealed class RecordingRunner : IGitCommandRunner
    {
        private readonly GitCommandRunner _runner = new();
        public List<string> Fetches { get; } = [];
        public int RemoteTagRequests { get; private set; }

        public Task<GitCommandResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments,
            GitCommandOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (arguments[0] == "fetch")
            {
                Fetches.Add(arguments[^1]);
            }
            else if (arguments[0] == "ls-remote")
            {
                RemoteTagRequests++;
            }

            return _runner.RunAsync(workingDirectory, arguments, options, cancellationToken);
        }
    }

    private sealed class ConcurrentReadRunner(CancellationToken lifetimeToken) : IGitCommandRunner
    {
        private int _startedReads;
        private int _remoteRequests;
        public int StartedReads => _startedReads;
        public int RemoteRequests => _remoteRequests;
        public bool FailRemote { get; init; }
        public bool WaitForCancellation { get; init; }
        public TaskCompletionSource AllReadsStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<GitCommandResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments,
            GitCommandOptions? options = null, CancellationToken cancellationToken = default)
        {
            bool localBranches = arguments[0] == "for-each-ref"
                && arguments.Contains("refs/heads") && !arguments.Contains("refs/remotes");
            bool localTags = arguments[0] == "for-each-ref" && arguments.Contains("refs/tags");
            bool remoteTags = arguments[0] == "ls-remote";
            if (localBranches || localTags || remoteTags)
            {
                if (Interlocked.Increment(ref _startedReads) == 3)
                {
                    AllReadsStarted.TrySetResult();
                }
                // None of the independent reads can finish until all three have been started.
                await AllReadsStarted.Task.WaitAsync(lifetimeToken);
            }

            string output = "";
            if (remoteTags)
            {
                Interlocked.Increment(ref _remoteRequests);
                if (WaitForCancellation)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                if (FailRemote)
                {
                    throw new GitCommandException("Remote unavailable", 128);
                }
                output = "a\trefs/tags/published\nb\trefs/tags/conflicting\n";
            }
            else if (localTags)
            {
                output = string.Join('\n', new[] { "published", "conflicting", "new" }
                    .Select(name => string.Join('\x1f', name, "a", "", "commit", "", "")));
            }

            return new GitCommandResult(0, output, "");
        }
    }
}
