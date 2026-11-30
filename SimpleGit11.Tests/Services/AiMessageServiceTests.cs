using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Plugin.Ai.Models;
using SimpleGit11.Plugin.Ai.Services;
using System.Text.Json;
using SimpleGit11.Services.Git.Execution;
using SimpleGit11.Tests.TestInfrastructure;
using Stub = SimpleGit11.Tests.ViewModels.SettingsPullSettingsTests.ServiceStub;

namespace SimpleGit11.Tests.Services;

[TestClass]
public sealed class AiMessageServiceTests
{
    private static readonly ILocalizationService Strings = Stub.Create<ILocalizationService>((_, args) => args![0]);

    [TestMethod]
    [DataRow(1000, false)]
    [DataRow(4000, true)]
    public async Task PatchPreservesContextAndHonorsRequestLimit(int limit, bool fits)
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        string[] lines = Enumerable.Range(0, 12)
            .Select(index => "unchanged-context-" + index + new string('x', 200)).ToArray();
        lines[6] = "old value";
        repository.WriteFile("file.txt", string.Join('\n', lines) + "\n");
        await repository.CommitAllAsync();
        lines[6] = "new value";
        repository.WriteFile("file.txt", string.Join('\n', lines) + "\n");
        await repository.RunGitAsync("add", "file.txt");
        string fullPatch = await repository.RunGitAsync("diff", "--cached");
        Assert.IsGreaterThan(1000, fullPatch.Length);
        FakeProvider provider = new();
        AiSettings options = new() { Enabled = true, Model = "test", MaximumInputCharacters = limit };
        AiMessageService service = Service(provider, options);
        if (!fits)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.GenerateAsync(repository.Repository.Path, MessageEditorOperation.Commit, [], "", "", default));
            Assert.AreEqual("", provider.Input);
            return;
        }

        await service.GenerateAsync(repository.Repository.Path, MessageEditorOperation.Commit, [], "", "", default);

        StringAssert.Contains(provider.Input, "-old value");
        StringAssert.Contains(provider.Input, "+new value");
        StringAssert.Contains(provider.Input, "\n unchanged-context");
        Assert.IsLessThanOrEqualTo(limit, provider.Input.Length + provider.Instructions.Length);
    }

    [TestMethod]
    public async Task OversizedRequestReportsCompleteSizeIncludingRulesAndContext()
    {
        const string evidence = "diff evidence";
        string context = new('x', 1000);
        const string initial = "Existing title";
        FakeProvider provider = new();
        AiSettings options = new() { Enabled = true, Model = "test", MaximumInputCharacters = 1000 };
        options.Commit.AdditionalRequirements = "Use the passive voice";
        ILocalizationService strings = Stub.Create<ILocalizationService>((_, args) =>
            args![0] is "AiInputTooLargeFormat" ? "Request {0}; limit {1}" : args[0]);
        AiSettingsService appSettings = Settings(options);
        IGitCommandRunner git = Stub.Create<IGitCommandRunner>((_, _) =>
            Task.FromResult(new GitCommandResult(0, evidence, "")));
        AiMessageService service = new(git, [provider], appSettings, strings.GetString);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GenerateAsync("test-repository", MessageEditorOperation.Commit, [], context, initial, default));

        int expected = (evidence + Environment.NewLine + "\nExisting message:\n" + initial
            + "\nAuthor context:\n" + context).Length
            + AiMessageService.BuildInstructions(MessageEditorOperation.Commit, options.Commit, options.MaximumMessageCharacters).Length;
        Assert.AreEqual($"Request {expected}; limit 1000", error.Message);
        Assert.AreEqual("", provider.Input);
    }

    [TestMethod]
    public async Task FirstCommitUsesIndexAndExcludesUnstagedContent()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        repository.WriteFile("file.txt", "staged evidence\n");
        await repository.RunGitAsync("add", "file.txt");
        repository.WriteFile("file.txt", "unstaged secret\n");
        FakeProvider provider = new();
        AiMessageService service = Service(provider);

        await service.GenerateAsync(repository.Repository.Path, MessageEditorOperation.Commit, [], "", "", default);

        StringAssert.Contains(provider.Input, "+staged evidence");
        Assert.IsFalse(provider.Input.Contains("unstaged secret"));
        Assert.IsFalse(provider.Input.Contains("Author context"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AmendIncludesOriginalAndStagedChanges(bool root)
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        if (!root) { repository.WriteFile("base.txt", "base\n"); await repository.CommitAllAsync(); }
        repository.WriteFile("original.txt", "original change\n");
        await repository.CommitAllAsync("Original title");
        repository.WriteFile("new.txt", "additional change\n");
        await repository.RunGitAsync("add", "new.txt");
        FakeProvider provider = new();

        await Service(provider).GenerateAsync(repository.Repository.Path, MessageEditorOperation.Amend, [], "Purpose", "", default);

        StringAssert.Contains(provider.Input, "+original change");
        StringAssert.Contains(provider.Input, "+additional change");
        StringAssert.Contains(provider.Input, "Author context:\nPurpose");
        if (!root) { Assert.IsFalse(provider.Input.Contains("+base")); }
    }

    [TestMethod]
    public async Task TagUsesSelectedRevisionAndIgnoresIndex()
    {
        await using TemporaryGitRepository repository = await TemporaryGitRepository.CreateAsync();
        repository.WriteFile("tagged.txt", "tagged change\n");
        await repository.CommitAllAsync();
        string hash = (await repository.RunGitAsync("rev-parse", "HEAD")).Trim();
        repository.WriteFile("pending.txt", "pending change\n");
        await repository.RunGitAsync("add", "pending.txt");
        FakeProvider provider = new();
        GitCommit commit = new(hash, hash, "Author", "a@example.invalid", null, "title", "title");

        await Service(provider).GenerateAsync(repository.Repository.Path, MessageEditorOperation.Tag, [commit.Hash], "", "v1", default);

        StringAssert.Contains(provider.Input, "+tagged change");
        Assert.IsFalse(provider.Input.Contains("pending change"));
    }

    [TestMethod]
    public async Task InputLimitPreventsSendingPartialEvidence()
    {
        FakeProvider provider = new();
        AiSettings options = new() { Enabled = true, MaximumInputCharacters = 1000 };
        IGitCommandRunner git = Stub.Create<IGitCommandRunner>((_, _) => Task.FromResult(new GitCommandResult(0, new string('x', 1001), "")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(provider, options, git).GenerateAsync("test-repository", MessageEditorOperation.Commit, [], "", "", default));
        Assert.AreEqual("", provider.Input);
    }

    [TestMethod]
    public async Task DisabledFeatureDoesNotAccessGitOrProvider()
    {
        FakeProvider provider = new();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(provider, new()).GenerateAsync("test-repository", MessageEditorOperation.Commit, [], "", "", default));
        Assert.AreEqual("", provider.Input);
    }

    [TestMethod]
    public void EachKindUsesItsOwnRules()
    {
        AiSettings settings = new();
        settings.Tag.Language = AiLanguage.Other;
        settings.Tag.OtherLanguage = "French";
        settings.Tag.Format = AiMessageFormat.Title;
        settings.Tag.AdditionalRequirements = "Mention version";
        string prompt = AiMessageService.BuildInstructions(MessageEditorOperation.Tag, settings.Rules(MessageEditorOperation.Tag), 200);
        StringAssert.Contains(prompt, "French");
        StringAssert.Contains(prompt, "single-line");
        StringAssert.Contains(prompt, "Mention version");
        Assert.AreNotSame(settings.Tag, settings.Commit);
        Assert.AreNotSame(settings.Combine, settings.Amend);
    }

    [TestMethod]
    [DataRow("", AiMessageFormat.TitleAndDescription)]
    [DataRow("Title only", AiMessageFormat.TitleAndDescription)]
    [DataRow("Title\n\nBody", AiMessageFormat.Title)]
    public async Task InvalidOutputDoesNotBecomeTheMessage(string output, AiMessageFormat format)
    {
        FakeProvider provider = new() { Output = output };
        AiSettings options = new() { Enabled = true, Model = "test" };
        options.Commit.Format = format;
        IGitCommandRunner git = Stub.Create<IGitCommandRunner>((_, _) => Task.FromResult(new GitCommandResult(0, "diff evidence", "")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(provider, options, git).GenerateAsync("test-repository", MessageEditorOperation.Commit, [], "", "", default));
    }

    private static AiMessageService Service(FakeProvider provider, AiSettings? options = null, IGitCommandRunner? git = null)
    {
        AiSettingsService settings = Settings(options ?? new() { Enabled = true, Model = "test-model" });
        return new(git ?? new GitCommandRunner(), [provider], settings, Strings.GetString);
    }

    private static AiSettingsService Settings(AiSettings settings) => new(Stub.Create<ILocalSettingsStore>(
        (method, _) => method == nameof(ILocalSettingsStore.GetString) ? JsonSerializer.Serialize(settings) : null));

    private sealed class FakeProvider : IAiMessageProvider
    {
        public string Id => "chatgpt";
        public string DisplayName => "ChatGPT";
        public string ConnectButtonText => "Connect";
        public string Account => "test";
        public string Input { get; private set; } = "";
        public string Instructions { get; private set; } = "";
        public string Output { get; set; } = "Generated title\n\nGenerated description";
        public Task ConnectAsync(CancellationToken token) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<string>>(["test-model"]);
        public Task<string> GenerateAsync(string model, string instructions, string input, int maximumCharacters, CancellationToken token)
        {
            Input = input;
            Instructions = instructions;
            return Task.FromResult(Output);
        }
    }
}
