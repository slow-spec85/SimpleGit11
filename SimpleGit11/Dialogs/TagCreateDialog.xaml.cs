using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using SimpleGit11.Extensibility.Presentation;
using SimpleGit11.ViewModels;

namespace SimpleGit11.Dialogs;

public sealed partial class TagCreateDialog : ContentDialog
{
    public TagCreateDialog(TagCreateDialogViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        List<IDisposable> extensions = [];
        foreach (IMessageEditorContribution contribution in App.GetService<IEnumerable<IMessageEditorContribution>>())
        {
            extensions.Add(contribution.Attach(BeforeMessageExtensions, MessageHeaderActions, TagCreateMessageTextBox,
                ViewModel.CreateEditorRequest, () => ViewModel.Message, value => ViewModel.Message = value));
        }
        Closed += (_, _) => extensions.ForEach(extension => extension.Dispose());
    }

    public TagCreateDialogViewModel ViewModel { get; }
}
