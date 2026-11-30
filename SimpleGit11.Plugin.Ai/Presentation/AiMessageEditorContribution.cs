using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SimpleGit11.Extensibility.Presentation;
using SimpleGit11.Models;
using SimpleGit11.Plugin.Ai.Services;
using SimpleGit11.Plugin.Ai.ViewModels;
using Microsoft.UI;

namespace SimpleGit11.Plugin.Ai.Presentation;

internal sealed class AiMessageEditorContribution(AiMessageService service, AiLocalizationService strings)
    : IMessageEditorContribution
{
    public IDisposable Attach(StackPanel beforeMessage, StackPanel headerActions,
        Func<MessageEditorRequest> readRequest, Func<string> readMessage, Action<string> writeMessage) =>
        AttachEditor(beforeMessage, headerActions, null, readRequest, readMessage, writeMessage);

    public IDisposable Attach(StackPanel beforeMessage, StackPanel headerActions, TextBox messageEditor,
        Func<MessageEditorRequest> readRequest, Func<string> readMessage, Action<string> writeMessage) =>
        AttachEditor(beforeMessage, headerActions, messageEditor, readRequest, readMessage, writeMessage);

    private IDisposable AttachEditor(StackPanel beforeMessage, StackPanel headerActions, TextBox? messageEditor,
        Func<MessageEditorRequest> readRequest, Func<string> readMessage, Action<string> writeMessage)
    {
        if (!service.Enabled) { return new EditorSession(() => { }); }
        AiGenerationViewModel model = new(true, readMessage, writeMessage, async (context, existingMessage, token) =>
        {
            MessageEditorRequest request = readRequest();
            string message = await service.GenerateAsync(request.RepositoryPath, request.Operation,
                request.Revisions, context, string.IsNullOrWhiteSpace(request.Subject)
                    ? existingMessage : request.Subject + "\n" + existingMessage, token);
            MessageEditorRequest current = readRequest();
            if (request.RepositoryPath != current.RepositoryPath || request.Operation != current.Operation
                || request.Subject != current.Subject || !request.Revisions.SequenceEqual(current.Revisions))
            { throw new OperationCanceledException(); }
            return message;
        }, strings.GetString("AiGenerationFailed"), useMessageAsContext: messageEditor is not null);
        ProgressRing progress = new() { Width = 20, Height = 20, Visibility = Visibility.Collapsed };
        Button cancel = new() { Content = strings.GetString("AiCancel.Content"), Command = model.GenerateCancelCommand };
        StackPanel busy = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
        busy.Children.Add(progress);
        busy.Children.Add(cancel);
        InfoBar error = new() { Severity = InfoBarSeverity.Error, IsClosable = false };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        StackPanel content = new() { Spacing = 8 };
        string? originalPlaceholder = messageEditor?.PlaceholderText;
        string? placeholder = null;
        if (messageEditor is not null)
        {
            placeholder = strings.GetString(readRequest().Operation == MessageEditorOperation.Tag
                ? "AiTagMessagePlaceholder"
                : "AiCommitMessagePlaceholder");
            messageEditor.PlaceholderText = placeholder;
        }
        else
        {
            TextBox context = new()
            {
                Header = strings.GetString("AiContext.Header"), AcceptsReturn = true,
                MaxHeight = 96, TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetAutomationId(context, "AiContext");
            context.TextChanged += (_, _) => model.Context = context.Text;
            content.Children.Add(context);
        }
        content.Children.Add(busy);
        content.Children.Add(error);
        Button generate = new()
        {
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
            Command = model.GenerateCommand,
            Content = new PathIcon
            {
                Width = 16, Height = 16,
                Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry),
                    "M 8,0 L 10,6 L 16,8 L 10,10 L 8,16 L 6,10 L 0,8 L 6,6 Z M 19,0 L 20,3 L 23,4 L 20,5 L 19,8 L 18,5 L 15,4 L 18,3 Z")
            }
        };
        AutomationProperties.SetAutomationId(generate, "AiGenerate");
        string label = strings.GetString("AiGenerate.AutomationProperties.Name");
        AutomationProperties.SetName(generate, label);
        ToolTipService.SetToolTip(generate, strings.GetString("AiGenerate.ToolTipService.ToolTip"));
        model.PropertyChanged += OnChanged;
        beforeMessage.Children.Add(content);
        OnChanged(null, EventArgs.Empty);
        headerActions.Children.Add(generate);
        return new EditorSession(() =>
        {
            model.GenerateCommand.Cancel();
            model.PropertyChanged -= OnChanged;
            beforeMessage.Children.Remove(content);
            if (beforeMessage.Children.Count == 0) { beforeMessage.Visibility = Visibility.Collapsed; }
            headerActions.Children.Remove(generate);
            if (messageEditor is not null && messageEditor.PlaceholderText == placeholder)
            { messageEditor.PlaceholderText = originalPlaceholder ?? ""; }
        });

        void OnChanged(object? sender, EventArgs args)
        {
            error.Message = model.Error;
            error.IsOpen = !string.IsNullOrEmpty(model.Error);
            busy.Visibility = model.IsBusy ? Visibility.Visible : Visibility.Collapsed;
            progress.IsActive = model.IsBusy;
            content.Visibility = messageEditor is null || model.IsBusy || error.IsOpen
                ? Visibility.Visible : Visibility.Collapsed;
            beforeMessage.Visibility = beforeMessage.Children.Any(child => child.Visibility == Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private sealed class EditorSession(Action cleanup) : IDisposable
    {
        private Action? _cleanup = cleanup;
        public void Dispose() => Interlocked.Exchange(ref _cleanup, null)?.Invoke();
    }
}
