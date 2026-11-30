using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SimpleGit11.Tests.Architecture;

[TestClass]
public sealed class SettingsPageXamlTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    [TestMethod]
    [DataRow("en-US")]
    [DataRow("ru-RU")]
    public void SettingsTabs_UseTopNavigationAndHaveLocalizedLabels(string language)
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement navigation = document.Descendants().Single(element => element.Name.LocalName == "NavigationView");
        Assert.AreEqual("Top", (string?)navigation.Attribute("PaneDisplayMode"));
        Assert.AreEqual("False", (string?)navigation.Attribute("IsSettingsVisible"));
        Assert.AreEqual("MoreLabel", (string?)navigation.Attribute("OverflowLabelMode"));

        XElement menu = navigation.Elements().Single(element => element.Name.LocalName == "NavigationView.MenuItems");
        string?[] tabs = menu.Elements().Select(element => (string?)element.Attribute(XamlNamespace + "Uid")).ToArray();
        CollectionAssert.AreEqual(
            new[] { "AppearanceSettingsTab", "ApplicationSettingsTab", "GitGlobalSettingsTab", "GitLocalSettingsTab", "SshSettingsTab" },
            tabs);

        XDocument resources = LoadApplicationXml("Strings", language, "Resources.resw");
        string?[] labels = tabs.Select(tab => resources.Descendants("data")
            .Single(element => (string?)element.Attribute("name") == $"{tab}.Content")
            .Element("value")?.Value).ToArray();
        string[] expectedLabels = language == "ru-RU"
            ? ["Внешний вид", "Приложение", "Git global", "Git local", "SSH"]
            : ["Appearance", "Application", "Git global", "Git local", "SSH"];
        CollectionAssert.AreEqual(expectedLabels, labels);
        foreach (string scope in new[] { "Global", "Local" })
        {
            string tooltipUid = $"Git{scope}SettingsTabTooltip";
            Assert.IsTrue(menu.Descendants().Any(element =>
                (string?)element.Attribute(XamlNamespace + "Uid") == tooltipUid));
            Assert.IsTrue(resources.Descendants("data").Any(element =>
                (string?)element.Attribute("name") == $"{tooltipUid}.Text"
                && !string.IsNullOrWhiteSpace(element.Element("value")?.Value)));
        }
    }

    [TestMethod]
    public void SettingsPage_ScrollsTheHeadingTabsAndCardsTogether()
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement scroller = document.Descendants().Single(element => element.Name.LocalName == "ScrollViewer");
        Assert.AreEqual("RootLayout", (string?)scroller.Parent!.Attribute(XamlNamespace + "Name"));
        Assert.AreEqual("Disabled", (string?)scroller.Attribute("HorizontalScrollMode"));
        Assert.AreEqual("SettingsScrollViewer_SizeChanged", (string?)scroller.Attribute("SizeChanged"));
        Assert.AreEqual("Left", (string?)scroller.Elements().Single().Attribute("HorizontalAlignment"));

        XElement title = scroller.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Uid") == "SettingsTitleTextBlock");
        XElement navigation = scroller.Descendants().Single(element => element.Name.LocalName == "NavigationView");
        Assert.IsTrue(XNode.DocumentOrderComparer.Compare(title, navigation) < 0);
        Assert.IsTrue(navigation.Descendants().Any(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "SettingsContentPanel"));
    }

    [TestMethod]
    public void GlobalUrlRewrites_AreShownWithoutAnIconBeforeTheAuthorGroup()
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement expander = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "GlobalUrlRewritesExpander");
        Assert.IsNull(expander.Element(expander.Name.Namespace + "SettingsExpander.HeaderIcon"));

        XElement userName = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "GlobalUserNameTextBox");
        XElement authorTitle = userName.Parent!.ElementsBeforeSelf().Last();
        Assert.AreEqual("GitAuthorGroup", (string?)authorTitle.Attribute(XamlNamespace + "Uid"));
        Assert.AreSame(expander, authorTitle.ElementsBeforeSelf().Last());
    }

    [TestMethod]
    public void GlobalUrlRewrites_UseFlatRuleCardsWithBothCommands()
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement expander = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "GlobalUrlRewritesExpander");
        XElement template = expander.Descendants().Single(element => element.Name.LocalName == "DataTemplate");
        Assert.AreEqual("SettingsCard", template.Elements().Single().Name.LocalName);
        Assert.IsFalse(template.Descendants().Any(element => element.Name.LocalName == "SettingsExpander"));
        foreach (string action in new[] { "Edit", "Remove" })
        {
            XElement button = template.Descendants().Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == $"{action}GlobalUrlRewriteButton");
            StringAssert.Contains(button.Attribute("Command")!.Value, $"{action}GlobalUrlRewriteCommand");
            Assert.AreEqual("{x:Bind}", (string?)button.Attribute("CommandParameter"));
        }
    }

    [TestMethod]
    [DataRow("InitialBranchNameTextBox")]
    [DataRow("GlobalPushDefaultRemoteTextBox")]
    [DataRow("GlobalUserNameTextBox")]
    [DataRow("GlobalEmailTextBox")]
    [DataRow("RepositoryPushDefaultRemoteTextBox")]
    [DataRow("RepositorySshKeyPathTextBox")]
    [DataRow("RepositoryUserNameTextBox")]
    [DataRow("RepositoryEmailTextBox")]
    public void GitTextFields_MatchThePullSelectorWidth(string fieldName)
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement selector = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "GlobalPullRebaseComboBox");
        XElement field = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == fieldName);

        Assert.AreEqual((string?)selector.Attribute("Width"), (string?)field.Attribute("Width"));
        Assert.IsNull(field.Attribute("MinWidth"));
    }

    [TestMethod]
    [DataRow("AppearanceSettingsSection", "SelectedTheme")]
    [DataRow("AppearanceSettingsSection", "SelectedLanguage")]
    [DataRow("AppearanceSettingsSection", "SelectedEditorFontFamily")]
    [DataRow("AppearanceSettingsSection", "EditorFontSize")]
    [DataRow("AppearanceSettingsSection", "EditorLineSpacing")]
    [DataRow("ApplicationSettingsSection", "RecentRepositoriesCount")]
    [DataRow("ApplicationSettingsSection", "SelectedDefaultRemote")]
    [DataRow("ApplicationSettingsSection", "FetchOnRepositoryOpen")]
    [DataRow("ApplicationSettingsSection", "PushOnApplicationClose")]
    [DataRow("GlobalGitSettingsBlock", "GlobalRepositoryUserName")]
    [DataRow("GlobalGitSettingsBlock", "GlobalUrlRewrites")]
    [DataRow("GlobalGitSettingsBlock", "SshCommand")]
    [DataRow("GlobalGitSettingsBlock", "UseSshCommandOverride")]
    [DataRow("CurrentRepositorySettingsBlock", "RepositorySshKeyPath")]
    [DataRow("CurrentRepositorySettingsBlock", "SelectedRepositoryPullRebase")]
    [DataRow("SshSettingsSection", "SshIdentities")]
    public void SettingsControls_AppearInTheExpectedSection(string sectionName, string property)
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement section = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == sectionName);

        Assert.IsTrue(section.Descendants().Attributes().Any(attribute =>
            attribute.Value.StartsWith($"{{x:Bind ViewModel.{property},", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("Global", "GlobalGitSettingsBlock")]
    [DataRow("Local", "CurrentRepositorySettingsBlock")]
    public void GitTabs_ContainTheirOwnSettingsBlock(string scope, string blockName)
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement section = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == $"Git{scope}SettingsSection");

        CollectionAssert.AreEqual(
            new[] { blockName },
            section.Elements().Where(element => element.Name.LocalName == "StackPanel")
                .Select(element => (string?)element.Attribute(XamlNamespace + "Name")).ToArray());
    }

    [TestMethod]
    [DataRow("Global")]
    [DataRow("Local")]
    public void SaveGitSettings_TargetsTheScopeOfTheTab(string scope)
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement button = document.Descendants().Single(element =>
            (string?)element.Attribute("Command") == "{x:Bind ViewModel.SaveRepositorySettingsCommand, Mode=OneWay}"
            && (string?)element.Attribute("CommandParameter") == scope.ToLowerInvariant());
        XElement tab = button.Ancestors().Single(element =>
            ((string?)element.Attribute(XamlNamespace + "Name"))?.EndsWith("SettingsSection", StringComparison.Ordinal) == true);

        Assert.AreEqual($"Git{scope}SettingsSection", (string?)tab.Attribute(XamlNamespace + "Name"));
    }

    [TestMethod]
    public void DefaultRemote_UsesRepositoryOptionsInComboBox()
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement selector = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "DefaultRemoteComboBox");
        Assert.AreEqual("ComboBox", selector.Name.LocalName);
        Assert.AreEqual("DisplayName", (string?)selector.Attribute("DisplayMemberPath"));
        Assert.AreEqual("{x:Bind ViewModel.DefaultRemoteOptions, Mode=OneWay}", (string?)selector.Attribute("ItemsSource"));
        Assert.AreEqual("{x:Bind ViewModel.SelectedDefaultRemote, Mode=TwoWay}", (string?)selector.Attribute("SelectedItem"));
    }

    [TestMethod]
    public void BackgroundChangesCheck_KeepsTheIntervalInsideTheToggleExpander()
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement toggle = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "BackgroundChangesCheckToggle");
        XElement expander = toggle.Parent!;
        Assert.AreEqual("SettingsExpander", expander.Name.LocalName);
        Assert.AreEqual("{x:Bind ViewModel.CheckForChangesInBackground, Mode=TwoWay}", (string?)toggle.Attribute("IsOn"));

        XElement items = expander.Element(expander.Name.Namespace + "SettingsExpander.Items")!;
        XElement input = items.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "ChangesPollIntervalInput");
        Assert.AreEqual("{x:Bind ViewModel.ChangesPollIntervalSeconds, Mode=TwoWay}", (string?)input.Attribute("Value"));
        Assert.AreEqual("{x:Bind ViewModel.CheckForChangesInBackground, Mode=OneWay}", (string?)input.Parent!.Attribute("IsEnabled"));
    }

    [TestMethod]
    [DataRow("FetchOnRepositoryOpen", "PullOnRepositoryOpen")]
    [DataRow("PushOnApplicationClose", "PushAllOnApplicationClose")]
    public void SynchronizationScope_IsNestedUnderTheMainToggleAndDependsOnIt(string main, string scope)
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement fetch = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == $"{main}Toggle");
        XElement expander = fetch.Parent!;
        Assert.AreEqual("SettingsExpander", expander.Name.LocalName);
        Assert.AreEqual($"{{x:Bind ViewModel.{main}, Mode=TwoWay}}", (string?)fetch.Attribute("IsOn"));

        XElement items = expander.Element(expander.Name.Namespace + "SettingsExpander.Items")!;
        XElement pull = items.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == $"{scope}Toggle");
        Assert.AreEqual("ToggleSwitch", pull.Name.LocalName);
        Assert.AreEqual($"{{x:Bind ViewModel.{main}, Mode=OneWay}}", (string?)pull.Attribute("IsEnabled"));
        Assert.AreEqual($"{{x:Bind ViewModel.{scope}, Mode=TwoWay}}", (string?)pull.Attribute("IsOn"));
    }

    [TestMethod]
    [DataRow("Global", "Rebase")]
    [DataRow("Global", "FastForward")]
    [DataRow("Repository", "Rebase")]
    [DataRow("Repository", "FastForward")]
    public void PullCards_UseFixedWidthSelectorsAndSeparateDetails(string scope, string setting)
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        string controlName = $"{scope}Pull{setting}ComboBox";
        XElement selector = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == controlName);
        Assert.AreEqual("180", (string?)selector.Attribute("Width"));
        Assert.IsNull(selector.Attribute("MinWidth"));
        StringAssert.Contains(selector.Attribute("SelectedItem")!.Value, "Mode=TwoWay");
        StringAssert.Contains(selector.Attribute("SelectedItem")!.Value, $"ViewModel.Selected{scope}Pull{setting}");
        StringAssert.Contains(selector.Attribute("ItemsSource")!.Value, $"ViewModel.{scope}Pull{setting}Options");
        Assert.IsFalse(document.Descendants().Any(element =>
            element.Name.LocalName == "Setter"
            && ((string?)element.Attribute("Target"))?.StartsWith(controlName + ".", StringComparison.Ordinal) == true));

        XElement card = selector.Parent!;
        StringAssert.Contains(card.Attribute("IsEnabled")!.Value, $"ViewModel.Is{scope}PullSettingsLoaded");
        XElement header = card.Elements().Single(element => element.Name.LocalName == "SettingsCard.Header");
        Assert.HasCount(2, header.Descendants().Where(element => element.Name.LocalName == "TextBlock").ToArray());
        XElement tooltip = card.Descendants().Single(element => element.Name.LocalName == "ToolTip");
        Assert.AreEqual($"Pull{setting}DetailsTextBlock", (string?)tooltip.Elements().Single().Attribute(XamlNamespace + "Uid"));
    }

    [TestMethod]
    [DataRow("en-US")]
    [DataRow("ru-RU")]
    public void PullResources_ContainOnlyValuesInOptionsAndTwoLineSummaries(string language)
    {
        XDocument document = LoadApplicationXml("Strings", language, "Resources.resw");
        Dictionary<string, string> resources = document.Root!.Elements("data").ToDictionary(
            element => element.Attribute("name")!.Value,
            element => element.Element("value")!.Value);
        Dictionary<string, string> expectedOptions = new()
        {
            ["PullMergeOption"] = "false",
            ["PullRebaseOption"] = "true",
            ["PullRebaseMergesOption"] = "merges",
            ["PullRebaseInteractiveOption"] = "interactive",
            ["PullFastForwardOption"] = "true",
            ["PullNoFastForwardOption"] = "false",
            ["PullFastForwardOnlyOption"] = "only"
        };
        foreach ((string key, string value) in expectedOptions)
        {
            Assert.AreEqual(value, resources[key]);
        }

        foreach (string setting in new[] { "Rebase", "FastForward" })
        {
            string summary = resources[$"Pull{setting}DescriptionTextBlock.Text"];
            Assert.HasCount(2, summary.Split('\n'));
            StringAssert.Contains(summary, language == "ru-RU" ? "(рекомендуется)" : "(recommended)");
            string details = resources[$"Pull{setting}DetailsTextBlock.Text"];
            Assert.IsGreaterThan(summary.Length, details.Length);
            Assert.AreEqual(details, resources[$"Pull{setting}ComboBox.ToolTipService.ToolTip"]);
        }

        Assert.IsFalse(resources.ContainsKey("PullConfigNotLoaded"));
        Assert.IsFalse(resources.ContainsKey("PullConfigNotSet"));
        Assert.IsFalse(resources.ContainsKey("PullConfigSetFormat"));
        Assert.IsFalse(resources.ContainsKey("PullExistingValueFormat"));
    }

    [TestMethod]
    [DataRow("CommitDialog.xaml")]
    [DataRow("TagCreateDialog.xaml")]
    public void MessageEditorsExposeEmptyGenericExtensionSlots(string fileName)
    {
        XDocument document = LoadApplicationXml("Dialogs", fileName);
        foreach (string slot in new[] { "BeforeMessageExtensions", "MessageHeaderActions" })
        {
            XElement panel = document.Descendants().Single(element => (string?)element.Attribute(XamlNamespace + "Name") == slot);
            Assert.IsFalse(panel.HasElements);
        }
        Assert.IsFalse(document.ToString().Contains("ViewModel.Ai", StringComparison.Ordinal));
        Assert.IsFalse(document.ToString().Contains("AiGenerate", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("Global", "GlobalGitSettingsBlock")]
    [DataRow("Repository", "CurrentRepositorySettingsBlock")]
    public void FileMode_UsesLocalizedSelectorInItsScope(string scope, string sectionName)
    {
        XDocument document = LoadApplicationXml("Pages", "SettingsPage.xaml");
        XElement section = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == sectionName);
        XElement selector = section.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == $"{scope}FileModeComboBox");
        Assert.AreEqual("ComboBox", selector.Name.LocalName);
        Assert.AreEqual("{x:Bind ViewModel.FileModeOptions}", (string?)selector.Attribute("ItemsSource"));
        Assert.AreEqual($"{{x:Bind ViewModel.Selected{scope}FileMode, Mode=TwoWay}}", (string?)selector.Attribute("SelectedItem"));
        Assert.AreEqual($"{{x:Bind ViewModel.Is{scope}FileModeLoaded, Mode=OneWay}}", (string?)selector.Parent!.Attribute("IsEnabled"));
        foreach (string language in new[] { "en-US", "ru-RU" })
        {
            XDocument resources = LoadApplicationXml("Strings", language, "Resources.resw");
            foreach (string key in new[] { "FileModeHeaderTextBlock.Text", "FileModeDescriptionTextBlock.Text", "FileModeComboBox.AutomationProperties.Name", "FileModeNotSetOption", "FileModeTrueOption", "FileModeFalseOption" })
            {
                Assert.IsTrue(resources.Root!.Elements("data").Any(element => (string?)element.Attribute("name") == key));
            }
        }
    }

    private static XDocument LoadApplicationXml(params string[] relativeSegments)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SimpleGit11", "SimpleGit11.csproj")))
            {
                return XDocument.Load(Path.Combine([directory.FullName, "SimpleGit11", .. relativeSegments]));
            }

            directory = directory.Parent;
        }

        throw new AssertFailedException($"Could not locate the repository root from {AppContext.BaseDirectory}.");
    }
}
