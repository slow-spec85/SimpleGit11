using CommunityToolkit.WinUI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using SimpleGit11.Extensibility.Presentation;
using SimpleGit11.Models;
using SimpleGit11.Plugin.Ai.Services;
using SimpleGit11.Plugin.Ai.ViewModels;

namespace SimpleGit11.Plugin.Ai.Presentation;

internal sealed class AiSettingsContribution(IServiceProvider services, AiLocalizationService strings,
    IPluginDialogHost dialogs) : ISettingsContribution
{
    public string Id => "simplegit11.ai";
    public string Label => strings.GetString("AiSettingsTab.Content");
    public FrameworkElement CreateContent() => new AiSettingsView(
        services.GetRequiredService<AiSettingsViewModel>(), strings, dialogs);
}

internal sealed partial class AiSettingsView : StackPanel
{
    public AiSettingsView(AiSettingsViewModel model, AiLocalizationService strings, IPluginDialogHost dialogs)
    {
        Spacing = 12;
        bool synchronizing = false;
        ToggleSwitch enabled = new() { IsOn = model.Enabled };
        AutomationProperties.SetAutomationId(enabled, "AiEnabledToggle");
        ComboBox provider = new()
        {
            ItemsSource = model.ProviderNames,
            SelectedIndex = model.SelectedProviderIndex, Width = 180
        };
        TextBlock account = new() { TextWrapping = TextWrapping.Wrap };
        TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        Button connect = new() { Command = model.ConnectCommand };
        Button cancel = new() { Content = strings.GetString("AiCancel.Content"), Command = model.ConnectCancelCommand };
        Button disconnect = new() { Content = strings.GetString("AiDisconnect.Content"), Command = model.DisconnectCommand };
        AutomationProperties.SetAutomationId(connect, "AiConnectButton");
        AutomationProperties.SetAutomationId(cancel, "AiCancelConnectButton");
        AutomationProperties.SetAutomationId(disconnect, "AiDisconnectButton");
        string automatic = strings.GetString("AiAutomaticModel");
        string[] modelChoices = [];
        ComboBox models = new()
        {
            IsEditable = true,
            Width = 180
        };
        AutomationProperties.SetAutomationId(models, "AiModelComboBox");
        string refreshLabel = strings.GetString("AiRefreshModels.Content");
        FontIcon refreshIcon = new() { Glyph = "\uE72C", FontSize = 14 };
        ProgressRing refreshProgress = new()
        {
            Width = 14,
            Height = 14,
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetAutomationId(refreshProgress, "AiRefreshModelsProgress");
        Grid refreshContent = new() { Width = 14, Height = 14 };
        refreshContent.Children.Add(refreshIcon);
        refreshContent.Children.Add(refreshProgress);
        Button refresh = new()
        {
            MinHeight = 32,
            Content = refreshContent
        };
        AutomationProperties.SetAutomationId(refresh, "AiRefreshModelsButton");
        AutomationProperties.SetName(refresh, refreshLabel);
        ToolTipService.SetToolTip(refresh, refreshLabel);
        refresh.Click += async (_, _) =>
        {
            if (model.IsBusy || !model.RefreshModelsCommand.CanExecute(null))
            {
                return;
            }

            refreshIcon.Opacity = 0;
            refreshProgress.Visibility = Visibility.Visible;
            refreshProgress.IsActive = true;
            try
            {
                await model.RefreshModelsCommand.ExecuteAsync(null);
            }
            finally
            {
                refreshProgress.IsActive = false;
                refreshProgress.Visibility = Visibility.Collapsed;
                refreshIcon.Opacity = 1;
            }
        };
        enabled.Toggled += (_, _) => { if (!synchronizing) { model.Enabled = enabled.IsOn; } };
        provider.SelectionChanged += (_, _) => { if (!synchronizing) { model.SelectedProviderIndex = provider.SelectedIndex; } };
        models.SelectionChanged += (_, _) =>
        {
            if (!synchronizing && models.SelectedIndex >= 0 && models.SelectedIndex < modelChoices.Length)
            {
                model.Model = modelChoices[models.SelectedIndex];
            }
        };
        models.TextSubmitted += (_, args) =>
        {
            if (synchronizing) { return; }
            string value = args.Text.Trim();
            model.Model = value == automatic ? "" : value;
            Synchronize();
            models.Text = string.IsNullOrEmpty(model.Model) ? automatic : model.Model;
            args.Handled = true;
        };
        SettingsCard enabledCard = CreateCard("AiEnabled.Header", enabled);
        Children.Add(enabledCard);

        TextBlock connectionTitle = CreateText("AiConnectionLabel.Text");
        AutomationProperties.SetAutomationId(connectionTitle, "AiProviderConnectionHeader");
        AutomationProperties.SetLabeledBy(provider, connectionTitle);
        SettingsExpander connection = new()
        {
            Header = connectionTitle,
            Description = CreateText("AiProvider.Description"),
            Content = provider
        };
        StackPanel connectionDetails = new() { Spacing = 4 };
        connectionDetails.Children.Add(account);
        connectionDetails.Children.Add(status);
        Grid connectionActions = new();
        connectionActions.Children.Add(connect);
        connectionActions.Children.Add(cancel);
        connectionActions.Children.Add(disconnect);
        connection.Items.Add(new SettingsCard
        {
            Header = CreateText("AiAccount.Header"),
            Description = connectionDetails,
            Content = connectionActions
        });
        Children.Add(connection);

        StackPanel modelControls = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        modelControls.Children.Add(models);
        modelControls.Children.Add(refresh);
        SettingsCard modelCard = CreateCard("AiModel.Header", modelControls);
        AutomationProperties.SetLabeledBy(models, (UIElement)modelCard.Header);
        Children.Add(modelCard);

        TextBlock limitsTitle = CreateText("AiLimitsSection.Text");
        AutomationProperties.SetAutomationId(limitsTitle, "AiLimitsHeader");
        SettingsExpander limits = new()
        {
            Header = limitsTitle,
            Description = CreateText("AiLimitsSection.Description")
        };
        AddNumber("AiInputLimit.Header", model.MaximumInputCharacters, 1000, 500000, value => model.MaximumInputCharacters = value);
        AddNumber("AiMessageLimit.Header", model.MaximumMessageCharacters, 72, 20000, value => model.MaximumMessageCharacters = value);
        AddNumber("AiTimeout.Header", model.TimeoutSeconds, 10, 600, value => model.TimeoutSeconds = value);
        Children.Add(limits);
        AddSection("AiRulesSection.Text");
        AddRules("AiCommitRules.Header", model.Commit);
        AddRules("AiTagRules.Header", model.Tag);
        AddRules("AiCombineRules.Header", model.Combine);
        AddRules("AiAmendRules.Header", model.Amend);
        Loaded += (_, _) => { model.PropertyChanged += OnChanged; Synchronize(); };
        Unloaded += (_, _) => { model.PropertyChanged -= OnChanged; model.ConnectCommand.Cancel(); };
        Synchronize();

        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => Synchronize();

        void AddSection(string resource) => Children.Add(new TextBlock
        {
            Text = strings.GetString(resource),
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(2, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        TextBlock CreateText(string resource) => new() { Text = strings.GetString(resource), TextWrapping = TextWrapping.Wrap };

        SettingsCard CreateCard(string resource, FrameworkElement control)
        {
            TextBlock label = CreateText(resource);
            AutomationProperties.SetLabeledBy(control, label);
            return new SettingsCard
            {
                Header = label,
                Description = CreateText(resource.Replace(".Header", ".Description", StringComparison.Ordinal)),
                Content = control
            };
        }

        void Synchronize()
        {
            synchronizing = true;
            try
            {
                enabled.IsOn = model.Enabled;
                provider.SelectedIndex = model.SelectedProviderIndex;
                provider.IsEnabled = model.CanSelectProvider;
                account.Text = !model.IsSignedIn ? strings.GetString("AiAccountSignedOut")
                    : string.IsNullOrWhiteSpace(model.Account) ? strings.GetString("AiAccountSignedIn") : model.Account;
                status.Text = model.Status;
                status.Visibility = string.IsNullOrWhiteSpace(model.Status) ? Visibility.Collapsed : Visibility.Visible;
                string[] choices = model.GetModelChoices();
                if (!modelChoices.SequenceEqual(choices))
                {
                    modelChoices = choices;
                    models.ItemsSource = new[] { automatic }.Concat(modelChoices.Skip(1)).ToArray();
                }
                models.SelectedIndex = Math.Max(0, Array.IndexOf(modelChoices, model.Model));
                connect.Content = model.ConnectButtonText;
                connect.Visibility = model.ShowConnect ? Visibility.Visible : Visibility.Collapsed;
                cancel.Visibility = model.IsConnecting ? Visibility.Visible : Visibility.Collapsed;
                disconnect.Visibility = model.ShowDisconnect ? Visibility.Visible : Visibility.Collapsed;
                connect.IsEnabled = model.Available && !model.IsBusy;
                disconnect.IsEnabled = model.Available && !model.IsBusy;
                refresh.IsEnabled = model.Available;
            }
            finally { synchronizing = false; }
        }

        void AddNumber(string resource, double value, double minimum, double maximum, Action<double> update)
        {
            NumberBox number = new()
            {
                Minimum = minimum, Maximum = maximum, Value = value, Width = 120,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
            };
            number.ValueChanged += (_, args) => update(args.NewValue);
            limits.Items.Add(CreateCard(resource, number));
        }

        void AddRules(string resource, AiRuleViewModel rules)
        {
            const double ruleControlWidth = 200;
            ComboBox language = new()
            {
                ItemsSource = rules.Languages, SelectedIndex = rules.Language, Width = ruleControlWidth
            };
            TextBox otherLanguage = new()
            {
                Text = rules.OtherLanguage, Width = ruleControlWidth
            };
            ComboBox format = new()
            {
                ItemsSource = rules.Formats, SelectedIndex = rules.Format, Width = ruleControlWidth
            };
            Button requirements = new() { Content = strings.GetString("AiRequirementsButton.Content"), Width = ruleControlWidth };
            SettingsCard otherLanguageCard = CreateCard("AiOtherLanguage.Header", otherLanguage);
            otherLanguageCard.Visibility = rules.IsOtherLanguage ? Visibility.Visible : Visibility.Collapsed;
            language.SelectionChanged += (_, _) =>
            {
                rules.Language = language.SelectedIndex;
                otherLanguageCard.Visibility = rules.IsOtherLanguage ? Visibility.Visible : Visibility.Collapsed;
            };
            otherLanguage.TextChanged += (_, _) => rules.OtherLanguage = otherLanguage.Text;
            format.SelectionChanged += (_, _) => rules.Format = format.SelectedIndex;
            requirements.Click += async (_, _) =>
            {
                TextBox input = new()
                {
                    Header = strings.GetString("AiRequirements"), Text = rules.AdditionalRequirements,
                    AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 420, MinHeight = 180, MaxHeight = 300
                };
                ContentDialog dialog = new()
                {
                    Title = strings.GetString("AiRequirements"), Content = input,
                    PrimaryButtonText = strings.GetString("AiSave"), CloseButtonText = strings.GetString("AiCancel.Content")
                };
                if (await dialogs.ShowAsync(dialog) == ContentDialogResult.Primary)
                { rules.AdditionalRequirements = input.Text; }
            };
            SettingsExpander expander = new()
            {
                Header = CreateText(resource),
                Description = CreateText(resource.Replace(".Header", ".Description", StringComparison.Ordinal))
            };
            expander.Items.Add(CreateCard("AiLanguage.Header", language));
            expander.Items.Add(otherLanguageCard);
            expander.Items.Add(CreateCard("AiFormat.Header", format));
            expander.Items.Add(CreateCard("AiRequirementsCard.Header", requirements));
            Children.Add(expander);
        }
    }
}
