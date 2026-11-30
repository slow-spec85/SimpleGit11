using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SimpleGit11.Services;

// Owns authentication and inference transport, independently of Git and the UI.
public interface IAiMessageProvider
{
    string Id { get; }
    string DisplayName { get; }
    string ConnectButtonText { get; }
    string Account { get; }
    bool IsSignedIn => !string.IsNullOrWhiteSpace(Account);
    Task ConnectAsync(CancellationToken cancellationToken);
    Task DisconnectAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken);
    Task<string> GenerateAsync(string model, string instructions, string input, int maximumCharacters, CancellationToken cancellationToken);
}
