using Microsoft.VisualStudio.TestTools.UnitTesting;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Tests.TestInfrastructure;

namespace SimpleGit11.Tests.Services;

[TestClass]
public sealed class GitHistoryServiceTests
{
    [TestMethod]
    public async Task FindCommitsAsync_FindsLiteralMessageAndShaOnAnotherBranch()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        await repository.RunGitAsync("commit", "--allow-empty", "-m", "initial");
        await repository.RunGitAsync("switch", "-c", "feature");
        await repository.RunGitAsync("commit", "--allow-empty", "-m", "Fix [API]", "-m", "Second paragraph");
        string hash = await repository.RunGitAsync("rev-parse", "HEAD");
        await repository.RunGitAsync("switch", "main");
        await repository.RunGitAsync("commit", "--allow-empty", "-m", "Unrelated API change");
        GitHistoryService service = new();

        foreach (string query in new[] { " [api] ", "second paragraph", hash[..9], hash })
        {
            IReadOnlyList<GitCommit> commits = await service.FindCommitsAsync(
                repository.Repository, query, CancellationToken.None);
            Assert.AreEqual(hash, commits.Single().Hash);
        }

        Assert.IsEmpty(await service.FindCommitsAsync(repository.Repository, "--all", CancellationToken.None));
    }

    [TestMethod]
    public async Task FindCommitsAsync_ReturnsNoResultsWhenRepositoryHasNoCommits()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        GitHistoryService service = new();

        Assert.IsEmpty(await service.FindCommitsAsync(repository.Repository, "missing", CancellationToken.None));
    }

    [TestMethod]
    public async Task GetRemainingCommitsAsync_ReadsAllRemainingWithOneMetadataSnapshot()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        for (int index = 1; index <= 7; index++)
        {
            repository.WriteFile($"file-{index}.txt", index.ToString());
            await repository.CommitAllAsync($"commit {index}");
        }
        CountingRunner runner = new();
        GitHistoryService service = new(runner);

        IReadOnlyList<GitCommit> commits = await service.GetRemainingCommitsAsync(repository.Repository, 2);

        CollectionAssert.AreEqual(new[] { "commit 5", "commit 4", "commit 3", "commit 2", "commit 1" },
            commits.Select(commit => commit.Title).ToArray());
        Assert.IsTrue(commits[0].ChangedFilePaths.Contains("file-5.txt"));
        Assert.AreEqual(4, runner.Commands.Count);
        Assert.AreEqual(1, runner.Commands.Count(command => command[0] == "for-each-ref"));
        Assert.AreEqual(1, runner.Commands.Count(command => command[0] == "rev-list"));
        Assert.IsFalse(runner.Commands.SelectMany(command => command).Any(argument => argument.StartsWith("--max-count=")));
    }

    private sealed class CountingRunner : SimpleGit11.Services.Git.Execution.IGitCommandRunner
    {
        private readonly SimpleGit11.Services.Git.Execution.GitCommandRunner _runner = new();
        public System.Collections.Concurrent.ConcurrentQueue<string[]> Commands { get; } = new();
        public Task<SimpleGit11.Services.Git.Execution.GitCommandResult> RunAsync(string workingDirectory,
            IReadOnlyList<string> arguments, SimpleGit11.Services.Git.Execution.GitCommandOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Commands.Enqueue(arguments.ToArray());
            return _runner.RunAsync(workingDirectory, arguments, options, cancellationToken);
        }
    }

    [TestMethod]
    public async Task GetCommitsPageAsync_ReturnsConsecutivePagesAndHasMoreState()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        for (int index = 1; index <= 5; index++)
        {
            repository.WriteFile($"file-{index}.txt", index.ToString());
            await repository.CommitAllAsync($"commit {index}");
        }

        GitHistoryService service = new();

        GitCommitPage firstPage = await service.GetCommitsPageAsync(repository.Repository, 0, 2);
        GitCommitPage secondPage = await service.GetCommitsPageAsync(repository.Repository, 2, 2);
        GitCommitPage lastPage = await service.GetCommitsPageAsync(repository.Repository, 4, 2);

        Assert.HasCount(2, firstPage.Commits);
        Assert.AreEqual("commit 5", firstPage.Commits[0].Title);
        Assert.AreEqual("commit 4", firstPage.Commits[1].Title);
        Assert.IsTrue(firstPage.Commits[0].ChangedFilePaths.Contains("file-5.txt"));
        Assert.IsFalse(firstPage.Commits[0].IsSynchronized);
        Assert.IsTrue(firstPage.Commits[0].NeedsSynchronization);
        Assert.IsTrue(firstPage.HasMore);

        Assert.HasCount(2, secondPage.Commits);
        Assert.AreEqual("commit 3", secondPage.Commits[0].Title);
        Assert.AreEqual("commit 2", secondPage.Commits[1].Title);
        Assert.IsTrue(secondPage.HasMore);

        Assert.HasCount(1, lastPage.Commits);
        Assert.AreEqual("commit 1", lastPage.Commits[0].Title);
        Assert.IsFalse(lastPage.HasMore);
    }

    [TestMethod]
    public async Task GetLastCommitAsync_ReturnsDistinctCommitterIdentity()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        await repository.RunGitAsync(
            "-c",
            "user.name=Committer Name",
            "-c",
            "user.email=committer@example.invalid",
            "commit",
            "--allow-empty",
            "--author=Author Name <author@example.invalid>",
            "-m",
            "distinct identities");
        GitHistoryService service = new();

        GitCommit commit = await service.GetLastCommitAsync(repository.Repository);

        Assert.AreEqual("Author Name", commit.AuthorName);
        Assert.AreEqual("author@example.invalid", commit.AuthorEmail);
        Assert.AreEqual("Committer Name", commit.CommitterName);
        Assert.AreEqual("committer@example.invalid", commit.CommitterEmail);
        Assert.IsTrue(commit.HasDistinctCommitter);
    }

    [TestMethod]
    public async Task GetCommitsPageAsync_MergedDeletedBranch_PreservesTopologyAcrossPages()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        repository.WriteFile("root.txt", "root");
        await repository.CommitAllAsync("root");
        await repository.RunGitAsync("checkout", "-b", "feature");
        repository.WriteFile("feature.txt", "feature");
        await repository.CommitAllAsync("feature");
        await repository.RunGitAsync("checkout", "main");
        repository.WriteFile("main.txt", "main");
        await repository.CommitAllAsync("main");
        await repository.RunGitAsync("merge", "--no-ff", "feature", "-m", "merge feature");
        await repository.RunGitAsync("branch", "-d", "feature");
        GitHistoryService service = new();

        GitCommitPage firstPage = await service.GetCommitsPageAsync(repository.Repository, 0, 2);
        GitCommitPage secondPage = await service.GetCommitsPageAsync(repository.Repository, 2, 2);
        IReadOnlyList<GitCommit> commits = [.. firstPage.Commits, .. secondPage.Commits];

        Assert.HasCount(4, commits);
        Assert.HasCount(4, commits.Select(commit => commit.Hash).Distinct().ToArray());
        GitCommit merge = commits[0];
        Assert.AreEqual("merge feature", merge.Title);
        Assert.AreEqual(2, merge.ParentCount);
        Assert.IsTrue(merge.References.Any(reference => reference.Name == "main"));
        Assert.IsFalse(commits.SelectMany(commit => commit.References).Any(reference => reference.Name == "feature"));
        Assert.IsTrue(firstPage.HasMore);
        Assert.IsFalse(secondPage.HasMore);
    }

    [TestMethod]
    public async Task GetChangedFilesAsync_SubmoduleChange_IsMarkedAsSubmodule()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        repository.WriteFile("target.txt", "old");
        await repository.CommitAllAsync("old target");
        string oldTargetCommit = await repository.RunGitAsync("rev-parse", "HEAD");
        repository.WriteFile("target.txt", "new");
        await repository.CommitAllAsync("new target");
        string newTargetCommit = await repository.RunGitAsync("rev-parse", "HEAD");
        await repository.RunGitAsync(
            "update-index",
            "--add",
            "--cacheinfo",
            $"160000,{oldTargetCommit},External/Library");
        await repository.RunGitAsync("commit", "-m", "add submodule");
        await repository.RunGitAsync(
            "update-index",
            "--cacheinfo",
            $"160000,{newTargetCommit},External/Library");
        await repository.RunGitAsync("commit", "-m", "update submodule");
        GitHistoryService service = new();
        GitCommit commit = await service.GetLastCommitAsync(repository.Repository);

        IReadOnlyList<GitChangedFile> files = await service.GetChangedFilesAsync(
            repository.Repository,
            commit);

        Assert.HasCount(1, files);
        GitChangedFile file = files[0];
        Assert.AreEqual("External/Library", file.Path);
        Assert.AreEqual("Modified", file.Status);
        Assert.IsTrue(file.IsSubmodule);
        Assert.IsFalse(file.CanShowFileContent);
    }
}
