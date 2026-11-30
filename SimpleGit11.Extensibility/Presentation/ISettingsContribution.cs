using Microsoft.UI.Xaml;

namespace SimpleGit11.Extensibility.Presentation;

public interface ISettingsContribution
{
    string Id { get; }
    string Label { get; }
    FrameworkElement CreateContent();
}
