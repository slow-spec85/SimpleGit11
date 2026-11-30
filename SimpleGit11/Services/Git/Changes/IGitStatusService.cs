using System.Threading;
using System.Threading.Tasks;
using SimpleGit11.Models;

namespace SimpleGit11.Services;

public interface IGitStatusService
{
    Task<GitStatusSnapshot> GetStatusAsync(RepositoryInfo repository);
    Task<(int ChangedFileCount, bool HasConflicts)> GetWorkingTreeSummaryAsync(
        RepositoryInfo repository, CancellationToken cancellationToken);

    Task<GitOperationState> GetOperationStateAsync(
        RepositoryInfo repository, CancellationToken cancellationToken = default);
}
