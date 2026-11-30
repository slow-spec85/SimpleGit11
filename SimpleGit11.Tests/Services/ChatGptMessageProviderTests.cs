using System.Net;
using SimpleGit11.Services;
using SimpleGit11.Plugin.ChatGpt.Services;
using Stub = SimpleGit11.Tests.ViewModels.SettingsPullSettingsTests.ServiceStub;

namespace SimpleGit11.Tests.Services;

[TestClass]
public sealed class ChatGptMessageProviderTests
{
    private static readonly ILocalizationService Strings = Stub.Create<ILocalizationService>((_, args) => args![0] switch
    {
        "AiHttpErrorFormat" => "{0} (HTTP {1}). {2}",
        "AiErrorCodeFormat" => "Code {0}.",
        "AiRequestIdFormat" => "Request {0}.",
        _ => args[0]
    });

    [TestMethod]
    public async Task RegionRejectionReportsReasonStageAndRequestId()
    {
        using HttpResponseMessage response = new(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("""{"error":{"code":"unsupported_country_region_territory","message":"Country, region, or territory not supported"}}""")
        };
        response.Headers.Add("x-request-id", "req-test-123");

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChatGptMessageProvider.CheckResponseAsync(response, Strings.GetString, "AiTokenStage", default));

        StringAssert.Contains(error.Message, "AiRegionUnsupported");
        StringAssert.Contains(error.Message, "AiTokenStage (HTTP 403)");
        StringAssert.Contains(error.Message, "unsupported_country_region_territory");
        StringAssert.Contains(error.Message, "req-test-123");
        Assert.AreEqual(403, error.Data["HttpStatus"]);
        Assert.AreEqual("unsupported_country_region_territory", error.Data["ErrorCode"]);
        Assert.AreEqual("req-test-123", error.Data["RequestId"]);
    }

    [TestMethod]
    [DataRow("{\"detail\":\"private reflected token\"}")]
    [DataRow("<html>Access denied private reflected token</html>")]
    [DataRow("[]")]
    [DataRow("{\"error\":{\"code\":\"private reflected token\"}}")]
    public async Task UnknownForbiddenResponsesPreserveStatusWithoutExposingBodies(string body)
    {
        using HttpResponseMessage response = new(HttpStatusCode.Forbidden) { Content = new StringContent(body) };
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChatGptMessageProvider.CheckResponseAsync(response, Strings.GetString, "AiModelsStage", default));

        StringAssert.Contains(error.Message, "AiModelsStage (HTTP 403)");
        Assert.IsFalse(error.Message.Contains("private reflected token", StringComparison.Ordinal));
        Assert.IsFalse(error.Message.Contains("AiRegionUnsupported", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("subscription_sharing_user_not_eligible", "AiPlanUnavailable")]
    [DataRow("subscription_sharing_route_not_supported", "AiRouteUnavailable")]
    [DataRow("chatpass_v2_scope_not_authorized", "AiPlanPermissionDenied")]
    public async Task DifferentForbiddenCodesHaveDifferentReasons(string code, string resource)
    {
        using HttpResponseMessage response = new(HttpStatusCode.Forbidden)
        { Content = new StringContent("{\"error\":{\"code\":\"" + code + "\"}}") };
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChatGptMessageProvider.CheckResponseAsync(response, Strings.GetString, "AiGenerationStage", default));
        StringAssert.Contains(error.Message, resource);
    }

    [TestMethod]
    public async Task OAuthStringErrorCodeIsPreserved()
    {
        using HttpResponseMessage response = new(HttpStatusCode.BadRequest)
        { Content = new StringContent("""{"error":"invalid_grant"}""") };
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChatGptMessageProvider.CheckResponseAsync(response, Strings.GetString, "AiTokenStage", default));
        Assert.AreEqual("invalid_grant", error.Data["ErrorCode"]);
    }

    [TestMethod]
    public async Task SuccessDoesNotRequireAnErrorBody()
    {
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        await ChatGptMessageProvider.CheckResponseAsync(response, Strings.GetString, "AiTokenStage", default);
    }
}
