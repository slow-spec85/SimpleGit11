using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SimpleGit11.Models;
using SimpleGit11.Services.Execution;
using SimpleGit11.Services.Git.Execution;

namespace SimpleGit11.Services;

public sealed class ExecutionRepositoryDiscoveryService : IExecutionRepositoryDiscoveryService
{
    private readonly IGitCommandRunner _commandRunner;
    private readonly IExecutionContextService _executionContextService;

    public ExecutionRepositoryDiscoveryService(
        IGitCommandRunner commandRunner,
        IExecutionContextService executionContextService)
    {
        _commandRunner = commandRunner;
        _executionContextService = executionContextService;
    }

    public async Task<RepositoryInfo?> TryOpenRepositoryAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        IRepositoryPathService paths = _executionContextService.Current.Runtime.Paths;
        GitCommandResult rootResult = await RunAsync(
            path,
            ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-dir", "--git-common-dir"],
            cancellationToken);
        if (IsGitUnavailable(rootResult))
        {
            throw new FileNotFoundException("Git executable was not found.", "git");
        }

        if (!rootResult.IsSuccess || string.IsNullOrWhiteSpace(rootResult.StandardOutput))
        {
            return null;
        }

        string[] identity = rootResult.StandardOutput.TrimEnd('\r', '\n').Split('\n');
        // Git older than 2.31 echoes the unsupported option before the three paths.
        bool needsLegacyPaths = identity.Length == 4 && identity[0].TrimEnd('\r') == "--path-format=absolute";
        if (needsLegacyPaths)
        {
            // Keep the prefix between paths so it is preserved when empty at the root.
            rootResult = await RunAsync(
                path,
                ["rev-parse", "--show-toplevel", "--show-prefix", "--git-dir", "--git-common-dir"],
                cancellationToken);
            identity = rootResult.StandardOutput.TrimEnd('\r', '\n').Split('\n');
        }

        if (!rootResult.IsSuccess || identity.Length != (needsLegacyPaths ? 4 : 3))
        {
            return null;
        }

        string root = paths.Normalize(identity[0].TrimEnd('\r'));
        string gitDirectory;
        string commonDirectory;
        if (needsLegacyPaths)
        {
            string workingDirectory = paths.Combine(root, identity[1].TrimEnd('\r'));
            gitDirectory = ResolveGitDirectory(paths, workingDirectory, identity[2].TrimEnd('\r'));
            commonDirectory = ResolveGitDirectory(paths, workingDirectory, identity[3].TrimEnd('\r'));
        }
        else
        {
            gitDirectory = paths.Normalize(identity[1].TrimEnd('\r'));
            commonDirectory = paths.Normalize(identity[2].TrimEnd('\r'));
        }
        Task<GitCommandResult> branchTask = RunAsync(root,
            ["symbolic-ref", "--quiet", "--short", "HEAD"], cancellationToken);
        GitCommandResult branchResult = await branchTask;
        string branch = branchResult.IsSuccess
            ? branchResult.StandardOutput.Trim()
            : string.Empty;
        if (string.IsNullOrWhiteSpace(branch))
        {
            GitCommandResult headResult = await RunAsync(
                root,
                ["rev-parse", "--short=7", "HEAD"],
                cancellationToken);
            branch = headResult.IsSuccess
                ? $"Detached at {headResult.StandardOutput.Trim()}"
                : "Detached HEAD";
        }

        bool isMainWorktree = string.Equals(
            gitDirectory,
            commonDirectory,
            StringComparisonFor(paths.Style));
        string mainWorktreePath = isMainWorktree
            ? root
            : paths.GetParent(commonDirectory) ?? root;
        return new RepositoryInfo(
            root,
            paths.GetFileName(root),
            branch,
            commonDirectory,
            mainWorktreePath,
            isMainWorktree);
    }

    private static string ResolveGitDirectory(IRepositoryPathService paths, string workingDirectory, string gitDirectory)
    {
        bool isAbsolute = paths.Style == RepositoryPathStyle.Windows
            ? Path.IsPathFullyQualified(gitDirectory)
            : gitDirectory.StartsWith('/');
        return paths.Normalize(isAbsolute ? gitDirectory : paths.Combine(workingDirectory, gitDirectory));
    }

    private Task<GitCommandResult> RunAsync(
        string workingDirectory,
        string[] arguments,
        CancellationToken cancellationToken)
    {
        return _commandRunner.RunAsync(
            workingDirectory,
            arguments,
            new GitCommandOptions(ThrowOnError: false),
            cancellationToken);
    }

    private static StringComparison StringComparisonFor(RepositoryPathStyle style)
    {
        return style == RepositoryPathStyle.Windows
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
    }

    private static bool IsGitUnavailable(GitCommandResult result)
    {
        return result.ExitCode == 127
            || result.StandardError.Contains(
                "CommandNotFoundException",
                StringComparison.OrdinalIgnoreCase);
    }
}
