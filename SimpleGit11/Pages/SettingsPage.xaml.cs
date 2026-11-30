using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimpleGit11.Presentation.Navigation;
using SimpleGit11.ViewModels;
using System;
using System.Collections.Generic;
using SimpleGit11.Extensibility.Presentation;
using System.Threading.Tasks;

namespace SimpleGit11.Pages;

public sealed partial class SettingsPage : Page, IPageRefreshTarget
{
    private StackPanel _selectedSection;

    public SettingsViewModel ViewModel { get; }

    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        InitializeComponent();
        _selectedSection = AppearanceSettingsSection;
        SettingsNavigation.SelectedItem = AppearanceSettingsTab;
        foreach (ISettingsContribution contribution in App.GetService<IEnumerable<ISettingsContribution>>())
        {
            StackPanel section = new() { Visibility = Visibility.Collapsed };
            section.Children.Add(contribution.CreateContent());
            SettingsContentPanel.Children.Add(section);
            SettingsNavigation.MenuItems.Add(new NavigationViewItem
            {
                Content = contribution.Label,
                Tag = section
            });
        }
    }

    private void SettingsScrollViewer_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        double availableWidth = args.NewSize.Width;
        double contentWidth = Math.Min(availableWidth, PageContentGrid.MaxWidth);
        double sideMargin = (availableWidth - contentWidth) / 2;
        PageContentGrid.Width = contentWidth;
        PageContentGrid.Margin = new Thickness(sideMargin, 0, sideMargin, 0);
    }

    private void SettingsNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        StackPanel? section = (args.SelectedItem as NavigationViewItem)?.Tag as StackPanel
            ?? ((args.SelectedItem as NavigationViewItem)?.Name switch
        {
            nameof(AppearanceSettingsTab) => AppearanceSettingsSection,
            nameof(ApplicationSettingsTab) => ApplicationSettingsSection,
            nameof(GitGlobalSettingsTab) => GitGlobalSettingsSection,
            nameof(GitLocalSettingsTab) => GitLocalSettingsSection,
            nameof(SshSettingsTab) => SshSettingsSection,
            _ => null
        });
        if (section is null || section == _selectedSection)
        {
            return;
        }

        _selectedSection.Visibility = Visibility.Collapsed;
        _selectedSection = section;
        section.Visibility = Visibility.Visible;
    }

    public Task RefreshAsync()
    {
        return ViewModel.RefreshSettingsAsync();
    }
}
