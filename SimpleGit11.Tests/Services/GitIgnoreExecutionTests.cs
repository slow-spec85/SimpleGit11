using System.Text;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Tests.TestInfrastructure;

namespace SimpleGit11.Tests.Services;

[TestClass]
public sealed class GitIgnoreExecutionTests
{
    [TestMethod]
    public async Task AddAsync_RemoteContext_UpdatesGitIgnoreThroughRepositoryFileSystem()
    {
        InMemoryRepositoryFileSystem files = new();
        files.Set("/repo/.gitignore", Encoding.UTF8.GetBytes("/bin/\n"));
        GitIgnoreService service = new(new TestExecutionContextService(files));
        RepositoryInfo repository = new("/repo", "repo", "main");
        GitChangedFile changedFile = new("logs/*.txt", "Untracked");

        await service.AddAsync(repository, changedFile);

        string content = Encoding.UTF8.GetString(files.Get("/repo/.gitignore"));
        Assert.AreEqual($"/bin/\n/logs/\\*.txt{Environment.NewLine}", content);
    }

    [TestMethod]
    [DataRow("/outside")]
    [DataRow("../outside")]
    [DataRow("folder\n!*.txt")]
    public async Task AddDirectoryAsync_InvalidPath_PreservesGitIgnore(string path)
    {
        InMemoryRepositoryFileSystem files = new();
        files.Set("/repo/.gitignore", Encoding.UTF8.GetBytes("/bin/\n"));
        GitIgnoreService service = new(new TestExecutionContextService(files));
        RepositoryInfo repository = new("/repo", "repo", "main");

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.AddDirectoryAsync(repository, path));

        Assert.AreEqual("/bin/\n", Encoding.UTF8.GetString(files.Get("/repo/.gitignore")));
    }
}
