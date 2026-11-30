using SimpleGit11.Plugin.Ai.ViewModels;

namespace SimpleGit11.Tests.ViewModels;

[TestClass]
public sealed class AiGenerationViewModelTests
{
    [TestMethod]
    [DataRow("Fix startup after a failed update")]
    [DataRow("")]
    public async Task CommitEditorUsesMessageOnlyAsOptionalContext(string input)
    {
        string message = input;
        AiGenerationViewModel model = new(true, () => message, value => message = value,
            (context, previous, _) =>
            {
                Assert.AreEqual(input, context);
                Assert.AreEqual("", previous);
                return Task.FromResult("Generated");
            }, "Failed", useMessageAsContext: true);

        await model.GenerateCommand.ExecuteAsync(null);

        Assert.AreEqual("Generated", message);
        Assert.AreEqual("", model.Error);
    }

    [TestMethod]
    public async Task LateResponsePreservesUserEdits()
    {
        string message = "Original";
        TaskCompletionSource<string> response = new();
        AiGenerationViewModel model = new(true, () => message, value => message = value,
            (_, _, _) => response.Task, "Failed", useMessageAsContext: true);
        Task generation = model.GenerateCommand.ExecuteAsync(null);
        Assert.IsTrue(model.IsBusy);
        message = "User edit";
        response.SetResult("Generated");
        await generation;
        Assert.AreEqual("User edit", message);
        Assert.IsFalse(model.IsBusy);
    }

    [TestMethod]
    public async Task ClosingEditorCancelsLateResponse()
    {
        string message = "Original";
        TaskCompletionSource<string> response = new();
        AiGenerationViewModel model = new(true, () => message, value => message = value, (_, _, _) => response.Task, "Failed");
        Task generation = model.GenerateCommand.ExecuteAsync(null);
        model.GenerateCommand.Cancel();
        response.SetResult("Generated");
        await generation;
        Assert.AreEqual("Original", message);
    }

    [TestMethod]
    public async Task FailurePreservesMessageAndReportsError()
    {
        string message = "Original";
        AiGenerationViewModel model = new(true, () => message, value => message = value,
            (_, _, _) => Task.FromException<string>(new InvalidOperationException("Limit reached")), "Failed");
        await model.GenerateCommand.ExecuteAsync(null);
        Assert.AreEqual("Original", message);
        StringAssert.Contains(model.Error, "Limit reached");
    }
}
