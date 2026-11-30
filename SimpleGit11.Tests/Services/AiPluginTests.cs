using Microsoft.Extensions.DependencyInjection;
using SimpleGit11.Extensibility.Plugins;
using SimpleGit11.Extensibility.Presentation;
using SimpleGit11.Models;
using SimpleGit11.Plugin.Ai.Models;
using SimpleGit11.Plugin.Ai.Services;
using SimpleGit11.Services;
using SimpleGit11.Services.Git.Execution;
using SimpleGit11.Services.Plugins;
using SimpleGit11.Tests.TestInfrastructure;
using Stub = SimpleGit11.Tests.ViewModels.SettingsPullSettingsTests.ServiceStub;

namespace SimpleGit11.Tests.Services;

[TestClass]
public sealed class AiPluginTests
{
    [TestMethod]
    public void HostAndSharedContractsDoNotReferenceAiPluginAssemblies()
    {
        foreach (System.Reflection.Assembly assembly in new[] { typeof(App).Assembly, typeof(IAiMessageProvider).Assembly })
        {
            Assert.IsFalse(assembly.GetReferencedAssemblies().Any(reference =>
                reference.Name is "SimpleGit11.Plugin.Ai" or "SimpleGit11.Plugin.ChatGpt"));
        }
        Assert.IsNull(typeof(AppSettings).GetProperty("Ai"));
    }

    [TestMethod]
    public void BothPackagedPluginsLoadThroughTheProductionLoader()
    {
        ServiceCollection services = new();
        using PluginCatalog catalog = new PluginLoader(new PluginAssemblyActivator()).Load(
            services, Path.Combine(AppContext.BaseDirectory, "AiPluginFixtures"), new Version(999, 0));
        Assert.IsEmpty(catalog.Failures, string.Join("\n", catalog.Failures.Select(failure => failure.Message)));
        CollectionAssert.AreEquivalent(new[] { "simplegit11.ai", "simplegit11.chatgpt" },
            catalog.Plugins.Select(plugin => plugin.Id).ToArray());
        Assert.AreEqual(1, services.Count(service => service.ServiceType == typeof(IMessageEditorContribution)));
        Assert.AreEqual(1, services.Count(service => service.ServiceType == typeof(IAiMessageProvider)));
    }

    [TestMethod]
    public void ExistingAiSettingsSurviveMovingIntoPlugin()
    {
        Dictionary<string, string> values = new()
        {
            ["Ai"] = """{"Enabled":true,"Model":"saved-model","MaximumInputCharacters":150000,"Tag":{"AdditionalRequirements":"Tag rules"}}""",
            ["AiHostId"] = "urn:uuid:existing-host"
        };
        ILocalSettingsStore store = Stub.Create<ILocalSettingsStore>((method, args) =>
        {
            if (method == nameof(ILocalSettingsStore.GetString)) { return values.GetValueOrDefault((string)args![0]!); }
            values[(string)args![0]!] = (string)args[1]!;
            return null;
        });
        AiSettingsService settings = new(store);
        Assert.IsTrue(settings.Current.Enabled);
        Assert.AreEqual("saved-model", settings.Current.Model);
        Assert.AreEqual(150000, settings.Current.MaximumInputCharacters);
        Assert.AreEqual("chatgpt", settings.Current.ProviderId);
        Assert.AreEqual("Tag rules", settings.Current.Tag.AdditionalRequirements);
        settings.Save();
        AiSettingsService restored = new(store);
        Assert.AreEqual("saved-model", restored.Current.Model);
        Assert.AreEqual("urn:uuid:existing-host", values["AiHostId"]);
    }

    [TestMethod]
    public async Task MissingProviderDisablesGenerationBeforeGitIsRead()
    {
        AiSettingsService settings = new(Stub.Create<ILocalSettingsStore>((_, _) => """{"Enabled":true}"""));
        AiMessageService service = new(Stub.Create<IGitCommandRunner>(), [], settings, key => key);
        Assert.IsFalse(service.Available);
        Assert.IsFalse(service.Enabled);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GenerateAsync("repository", MessageEditorOperation.Commit, [], "", "", default));
        Assert.AreEqual("AiProviderUnavailable", error.Message);
    }

    [TestMethod]
    [DataRow(false, false, 0, 0)]
    [DataRow(false, true, 0, 1)]
    [DataRow(true, false, 1, 0)]
    [DataRow(true, true, 1, 1)]
    public void RealPluginsRegisterFeatureUiAndProvidersIndependently(bool feature, bool chatGpt, int editors, int providers)
    {
        List<PluginActivation> activations = [];
        ServiceCollection services = new();
        try
        {
            if (feature) { ActivatePlugin("Ai"); }
            if (chatGpt) { ActivatePlugin("ChatGpt"); }
            Assert.AreEqual(editors, services.Count(service => service.ServiceType == typeof(IMessageEditorContribution)));
            Assert.AreEqual(editors, services.Count(service => service.ServiceType == typeof(ISettingsContribution)));
            Assert.AreEqual(providers, services.Count(service => service.ServiceType == typeof(IAiMessageProvider)));
            if (feature)
            {
                services.AddSingleton(Stub.Create<ILocalizationService>((method, args) => method switch
                {
                    "get_CurrentLanguage" => AppLanguage.English,
                    nameof(ILocalizationService.GetString) => args![0],
                    _ => null
                }));
                services.AddSingleton(Stub.Create<IPluginDialogHost>());
                using ServiceProvider container = services.BuildServiceProvider();
                Assert.AreEqual("AI", container.GetRequiredService<ISettingsContribution>().Label);
            }
        }
        finally
        {
            foreach (PluginActivation activation in activations) { activation.LoadContext.Unload(); }
        }

        void ActivatePlugin(string name)
        {
            string assembly = "SimpleGit11.Plugin." + name;
            string pluginPath = Path.Combine(AppContext.BaseDirectory, "AiPluginFixtures", name, assembly + ".dll");
            PluginActivation activation = new PluginAssemblyActivator().Activate(pluginPath, assembly + "." + name + "Plugin");
            activations.Add(activation);
            activation.Plugin.ConfigureServices(services);
        }
    }

    [TestMethod]
    public void PluginSettingsNormalizeInvalidLimitsAndRules()
    {
        AiSettingsService settings = new(Stub.Create<ILocalSettingsStore>((_, _) =>
            """{"MaximumInputCharacters":-1,"Commit":null,"ProviderModels":null}"""));
        Assert.AreEqual(1000, settings.Current.MaximumInputCharacters);
        Assert.IsNotNull(settings.Current.Commit);
        Assert.IsNotNull(settings.Current.ProviderModels);
    }
}
