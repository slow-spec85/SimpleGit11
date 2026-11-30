using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Plugin.Ai.ViewModels;
using SimpleGit11.Plugin.Ai.Models;
using SimpleGit11.Plugin.Ai.Services;
using System.Text.Json;
using Stub = SimpleGit11.Tests.ViewModels.SettingsPullSettingsTests.ServiceStub;

namespace SimpleGit11.Tests.ViewModels;

[TestClass]
public sealed class AiSettingsViewModelTests
{
    [TestMethod]
    public void SwitchingProvidersKeepsSeparateModelNames()
    {
        AiSettings settings = new() { ProviderId = "chatgpt", Model = "existing-chatgpt-model" };
        AiSettingsService store = new(Stub.Create<ILocalSettingsStore>((method, _) =>
            method == nameof(ILocalSettingsStore.GetString) ? JsonSerializer.Serialize(settings) : null));
        AiMessageService ai = new(Stub.Create<SimpleGit11.Services.Git.Execution.IGitCommandRunner>(),
            [CreateProvider(id: "chatgpt", name: "ChatGPT"), CreateProvider(id: "local", name: "Local")], store, key => key);
        AiSettingsViewModel model = new(store, ai, key => key);

        model.SelectedProviderIndex = 1;
        Assert.AreEqual("local", store.Current.ProviderId);
        Assert.AreEqual("", model.Model);
        model.Model = "local-model";
        model.SelectedProviderIndex = 0;
        Assert.AreEqual("existing-chatgpt-model", model.Model);
        model.SelectedProviderIndex = 1;
        Assert.AreEqual("local-model", model.Model);
    }

    [TestMethod]
    [DataRow(nameof(AiSettingsViewModel.Enabled), true)]
    [DataRow(nameof(AiSettingsViewModel.Model), "test-model")]
    [DataRow(nameof(AiSettingsViewModel.MaximumInputCharacters), 25000d)]
    [DataRow(nameof(AiSettingsViewModel.MaximumMessageCharacters), 1000d)]
    [DataRow(nameof(AiSettingsViewModel.TimeoutSeconds), 60d)]
    public void SettingsStopReentrantBindingUpdates(string propertyName, object value)
    {
        int saves = 0;
        AiSettingsViewModel model = CreateModel(new(), () => saves++);

        AssertSingleBindingUpdate(model, propertyName, value);

        Assert.AreEqual(1, saves);
    }

    [TestMethod]
    [DataRow(nameof(AiRuleViewModel.Language), (int)AiLanguage.Other)]
    [DataRow(nameof(AiRuleViewModel.Format), (int)AiMessageFormat.Title)]
    [DataRow(nameof(AiRuleViewModel.OtherLanguage), "French")]
    public void RulesStopReentrantBindingUpdates(string propertyName, object value)
    {
        int saves = 0;
        AiSettingsViewModel model = CreateModel(new(), () => saves++);

        AssertSingleBindingUpdate(model.Commit, propertyName, value);

        Assert.AreEqual(1, saves);
    }

    [TestMethod]
    public async Task RefreshingModelListPreservesSelectionAndManualModelName()
    {
        AiSettings settings = new();
        settings.Model = "manual-model";
        IAiMessageProvider provider = CreateProvider((method, _) => method switch
        {
            nameof(IAiMessageProvider.GetModelsAsync) => Task.FromResult<IReadOnlyList<string>>(["available-model"]),
            _ => throw new NotSupportedException(method)
        });
        AiSettingsViewModel model = CreateModel(settings, () => { }, provider);
        // A two-way SelectedItem binding writes null while its items are being replaced.
        model.Models.CollectionChanged += (_, _) => model.Model = null!;
        await model.RefreshModelsCommand.ExecuteAsync(null);
        Assert.AreEqual("manual-model", model.Model);
        CollectionAssert.AreEqual(new[] { "", "available-model", "manual-model" }, model.GetModelChoices());

        model.Model = "available-model";
        await model.RefreshModelsCommand.ExecuteAsync(null);
        Assert.AreEqual("available-model", model.Model);
        CollectionAssert.AreEqual(new[] { "", "available-model" }, model.GetModelChoices());

        model.Model = "";
        Assert.AreEqual("", model.Model);
    }

    [TestMethod]
    public async Task ConnectionActionsFollowSignInStateEvenWithoutAnAccountName()
    {
        bool signedIn = false;
        TaskCompletionSource signIn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IAiMessageProvider provider = CreateProvider((method, _) => method switch
        {
            "get_IsSignedIn" => signedIn,
            nameof(IAiMessageProvider.ConnectAsync) => signIn.Task,
            nameof(IAiMessageProvider.DisconnectAsync) => Disconnect(),
            nameof(IAiMessageProvider.GetModelsAsync) => Task.FromResult<IReadOnlyList<string>>([]),
            _ => throw new NotSupportedException(method)
        });
        AiSettingsViewModel model = CreateModel(new(), () => { }, provider);
        Assert.IsTrue(model.ShowConnect);
        Assert.IsFalse(model.ShowDisconnect);

        Task connection = model.ConnectCommand.ExecuteAsync(null);
        Assert.IsTrue(model.IsConnecting);
        Assert.IsFalse(model.ShowConnect);
        Assert.IsFalse(model.ShowDisconnect);

        signedIn = true;
        signIn.SetResult();
        await connection;
        Assert.IsFalse(model.IsConnecting);
        Assert.IsFalse(model.ShowConnect);
        Assert.IsTrue(model.ShowDisconnect);
        Assert.AreEqual("", model.Account);

        await model.DisconnectCommand.ExecuteAsync(null);
        Assert.IsTrue(model.ShowConnect);
        Assert.IsFalse(model.ShowDisconnect);

        Task Disconnect()
        {
            signedIn = false;
            return Task.CompletedTask;
        }
    }

    private static void AssertSingleBindingUpdate(CommunityToolkit.Mvvm.ComponentModel.ObservableObject target,
        string propertyName, object value)
    {
        System.Reflection.PropertyInfo property = target.GetType().GetProperty(propertyName)!;
        int notifications = 0;
        target.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != propertyName) { return; }
            notifications++;
            // Bound the simulation so a regression fails an assertion instead of crashing the test host.
            if (notifications < 4) { property.SetValue(target, property.GetValue(target)); }
        };
        property.SetValue(target, value);
        property.SetValue(target, value);
        Assert.AreEqual(value, property.GetValue(target));
        Assert.AreEqual(1, notifications);
    }

    private static AiSettingsViewModel CreateModel(AiSettings settings, Action save, IAiMessageProvider? provider = null)
    {
        AiSettingsService service = new(Stub.Create<ILocalSettingsStore>((method, _) =>
        {
            if (method == nameof(ILocalSettingsStore.GetString)) { return JsonSerializer.Serialize(settings); }
            if (method == nameof(ILocalSettingsStore.SetString)) { save(); return null; }
            throw new NotSupportedException(method);
        }));
        AiMessageService ai = new(Stub.Create<SimpleGit11.Services.Git.Execution.IGitCommandRunner>(),
            [provider ?? CreateProvider()], service, key => key);
        return new(service, ai, key => key);
    }

    private static IAiMessageProvider CreateProvider(Func<string, object?[]?, object?>? invoke = null,
        string id = "chatgpt", string name = "ChatGPT") => Stub.Create<IAiMessageProvider>((method, args) => method switch
        {
            "get_Id" => id,
            "get_DisplayName" => name,
            "get_ConnectButtonText" => "Connect " + name,
            "get_Account" => "",
            _ => invoke?.Invoke(method, args) ?? throw new NotSupportedException(method)
        });

    [TestMethod]
    public async Task ConnectionFailureAppearsOnceAndDoesNotLoadModels()
    {
        AiSettings settings = new();
        const string failure = "Token exchange failed (HTTP 403). Unsupported region.";
        bool requestedModels = false;
        IAiMessageProvider provider = CreateProvider((method, _) =>
        {
            if (method == nameof(IAiMessageProvider.ConnectAsync))
            { return Task.FromException(new InvalidOperationException(failure)); }
            if (method == nameof(IAiMessageProvider.GetModelsAsync)) { requestedModels = true; }
            throw new NotSupportedException(method);
        });
        AiSettingsViewModel model = CreateModel(settings, () => { }, provider);

        await model.ConnectCommand.ExecuteAsync(null);

        Assert.AreEqual(failure, model.Status);
        Assert.IsFalse(requestedModels);
    }
}
