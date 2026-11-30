using Microsoft.UI.Xaml.Controls;
using SimpleGit11.Models;

namespace SimpleGit11.Extensibility.Presentation;

public interface IMessageEditorContribution
{
    IDisposable Attach(StackPanel beforeMessage, StackPanel headerActions,
        Func<MessageEditorRequest> readRequest, Func<string> readMessage, Action<string> writeMessage);

    IDisposable Attach(StackPanel beforeMessage, StackPanel headerActions, TextBox messageEditor,
        Func<MessageEditorRequest> readRequest, Func<string> readMessage, Action<string> writeMessage) =>
        Attach(beforeMessage, headerActions, readRequest, readMessage, writeMessage);
}
