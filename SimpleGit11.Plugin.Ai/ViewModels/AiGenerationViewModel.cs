using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SimpleGit11.Plugin.Ai.ViewModels;

// Shared state and cancellation for the message editors. Late responses never replace user edits.
public sealed partial class AiGenerationViewModel : ObservableObject
{
    private readonly Func<string> _readMessage;
    private readonly Action<string> _applyMessage;
    private readonly Func<string, string, CancellationToken, Task<string>> _generate;
    private readonly bool _useMessageAsContext;
    private readonly string _failed;

    public AiGenerationViewModel(bool enabled, Func<string> readMessage, Action<string> applyMessage,
        Func<string, string, CancellationToken, Task<string>> generate, string failed, bool useMessageAsContext = false)
    {
        Enabled = enabled;
        _readMessage = readMessage;
        _applyMessage = applyMessage;
        _generate = generate;
        _failed = failed;
        _useMessageAsContext = useMessageAsContext;
    }

    public bool Enabled { get; }
    [ObservableProperty] public partial string Context { get; set; } = "";
    [ObservableProperty] public partial string Error { get; set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; set; }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task GenerateAsync(CancellationToken cancellationToken)
    {
        if (!Enabled) { return; }
        string original = _readMessage();
        string context = Context;
        Error = "";
        IsBusy = true;
        try
        {
            string message = await _generate(_useMessageAsContext ? original : context,
                _useMessageAsContext ? "" : original, cancellationToken);
            if (!cancellationToken.IsCancellationRequested && _readMessage() == original && Context == context)
            { _applyMessage(message); }
        }
        catch (OperationCanceledException) { if (!cancellationToken.IsCancellationRequested) { Error = _failed; } }
        catch (Exception exception) { Error = _failed + " " + exception.Message; }
        finally { IsBusy = false; }
    }
}
