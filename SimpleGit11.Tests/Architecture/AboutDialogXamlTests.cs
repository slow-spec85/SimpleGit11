using System.Xml.Linq;

namespace SimpleGit11.Tests.Architecture;

[TestClass]
public sealed class AboutDialogXamlTests
{
    [TestMethod]
    public void RepositoryLink_UsesRegularTextColorAndKeepsNavigation()
    {
        XDocument document = LoadApplicationXml("Dialogs", "AboutDialog.xaml");
        XElement link = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "AboutRepositoryLink");

        Assert.AreEqual("HyperlinkButton", link.Name.LocalName);
        Assert.AreEqual("{ThemeResource TextFillColorPrimaryBrush}", (string?)link.Attribute("Foreground"));
        StringAssert.Contains((string?)link.Attribute("NavigateUri"), "ViewModel.RepositoryUri");
    }

    [TestMethod]
    public void DialogFooter_ShowsUpdateBeforeNeutralClose()
    {
        XDocument document = LoadApplicationXml("Dialogs", "AboutDialog.xaml");
        XElement dialog = document.Root!;
        Assert.AreEqual("Close", (string?)dialog.Attribute("DefaultButton"));
        Assert.IsNull(dialog.Attribute("PrimaryButtonStyle"));
        Assert.IsNull(dialog.Attribute("SecondaryButtonText"));
        Assert.AreEqual("{StaticResource ApplicationContentDialogStyle}", (string?)dialog.Attribute("Style"));
        Assert.AreEqual("{x:Bind ViewModel.InstallUpdateButtonText, Mode=OneWay}",
            (string?)dialog.Attribute("PrimaryButtonText"));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        Assert.IsFalse(document.Descendants().Any(element =>
            (string?)element.Attribute(xaml + "Name") == "InstallUpdateButton"));
        Assert.IsFalse(document.Descendants().Any(element => element.Name.LocalName == "ProgressBar"));
        XElement releaseCheckProgress = document.Descendants().Single(element =>
            element.Name.LocalName == "ProgressRing");
        StringAssert.Contains((string?)releaseCheckProgress.Attribute("IsActive"), "ViewModel.IsLoadingLatestRelease");
        Assert.IsFalse(document.Descendants().Any(element => element.Name.LocalName == "ToggleSwitch"));
    }

    [TestMethod]
    [DataRow("en-US")]
    [DataRow("ru-RU")]
    public void UpdateResources_AreLocalizedAndPrereleaseToggleIsRemoved(string language)
    {
        XDocument document = LoadApplicationXml("Strings", language, "Resources.resw");
        HashSet<string> keys = document.Root!
            .Elements("data")
            .Select(element => element.Attribute("name")!.Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (string key in new[]
        {
            "AboutDialog.CloseButtonText",
            "AboutInstallUpdateButtonText",
            "AboutUpdateInProgress",
            "AboutUpdateFailed",
            "AboutUpdateValidateRelease",
            "AboutUpdateDownloadChecksum",
            "AboutUpdateDownloadChecksumViaApi",
            "AboutUpdateValidateChecksum",
            "AboutUpdatePrepareDownload",
            "AboutUpdateDownloadInstaller",
            "AboutUpdateDownloadInstallerViaApi",
            "AboutUpdateVerifyInstaller",
            "AboutUpdateSaveInstaller",
            "AboutUpdateLaunchInstaller"
        })
        {
            Assert.Contains(key, keys);
        }

        Assert.IsFalse(keys.Any(key => key.StartsWith(
            "IncludePrereleaseVersionsToggleSwitch.",
            StringComparison.Ordinal)));
        Assert.DoesNotContain("UpdateProgressRing.AutomationProperties.Name", keys);
    }

    [TestMethod]
    public void DialogStyle_AccentsOnlyPrimaryAction()
    {
        XDocument document = LoadApplicationXml("Styles", "DialogStyles.xaml");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement style = document.Descendants().Single(element =>
            (string?)element.Attribute(xaml + "Key") == "ApplicationContentDialogStyle");
        Dictionary<string, string> setters = style.Elements().Where(element =>
            (string?)element.Attribute("Property") != "Template").ToDictionary(
            element => element.Attribute("Property")!.Value,
            element => element.Attribute("Value")!.Value);

        Assert.AreEqual("{StaticResource AccentButtonStyle}", setters["PrimaryButtonStyle"]);
        Assert.AreEqual("{StaticResource DefaultButtonStyle}", setters["SecondaryButtonStyle"]);
        Assert.AreEqual("{StaticResource DefaultButtonStyle}", setters["CloseButtonStyle"]);
    }

    [TestMethod]
    [DataRow("PrimaryAsDefaultButton", "PrimaryButton.Style", "{StaticResource AccentButtonStyle}")]
    [DataRow("SecondaryAsDefaultButton", "SecondaryButton.Style", "{StaticResource DefaultButtonStyle}")]
    [DataRow("CloseAsDefaultButton", "CloseButton.Style", "{StaticResource DefaultButtonStyle}")]
    public void DefaultButtonState_AccentsOnlyPrimaryAction(string stateName, string target, string expectedStyle)
    {
        XDocument document = LoadApplicationXml("Styles", "DialogStyles.xaml");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement state = document.Descendants().Single(element =>
            (string?)element.Attribute(xaml + "Name") == stateName);
        XElement setter = state.Descendants().Single(element =>
            (string?)element.Attribute("Target") == target);

        Assert.AreEqual(expectedStyle, (string?)setter.Attribute("Value"));
    }

    [TestMethod]
    public void AllXamlDialogs_UseSharedButtonStyle()
    {
        // Locate the source directory independently of the test output layout.
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "SimpleGit11", "Dialogs")))
        {
            root = root.Parent;
        }

        Assert.IsNotNull(root);
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root.FullName, "SimpleGit11", "Dialogs"), "*.xaml"))
        {
            XElement dialog = XDocument.Load(path).Root!;
            if (dialog.Name.LocalName != "ContentDialog")
            {
                continue;
            }

            Assert.AreEqual("{StaticResource ApplicationContentDialogStyle}",
                (string?)dialog.Attribute("Style"), path);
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
