using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Web;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Security.Credentials;

using SimpleGit11.Services;

namespace SimpleGit11.Plugin.ChatGpt.Services;

internal sealed class ChatGptMessageProvider : IAiMessageProvider
{
    private const string Resource = "SimpleGit11.ChatGPT";
    private const string Api = "https://api.openai.com/v1";
    private readonly HttpClient _http;
    private readonly ILocalSettingsStore _store;
    private readonly ChatGptLocalizationService _strings;
    private readonly SemaphoreSlim _sessionLock = new(1);
    private Dictionary<string, string> _session = [];

    public ChatGptMessageProvider(ILocalSettingsStore store, ChatGptLocalizationService strings)
        : this(store, strings, new HttpClient { Timeout = Timeout.InfiniteTimeSpan }) { }

    private ChatGptMessageProvider(ILocalSettingsStore store, ChatGptLocalizationService strings, HttpClient http)
    {
        _store = store;
        _strings = strings;
        _http = http;
        try
        {
            PasswordCredential credential = new PasswordVault().Retrieve(Resource, "session");
            credential.RetrievePassword();
            _session = JsonSerializer.Deserialize<Dictionary<string, string>>(credential.Password) ?? [];
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or JsonException) { }
    }

    public string Id => "chatgpt";
    public string DisplayName => "ChatGPT";
    public string ConnectButtonText => _strings.GetString("AiConnectLabel");

    public bool IsSignedIn => _session.TryGetValue("access_token", out string? token) && !string.IsNullOrWhiteSpace(token);
    public string Account => IsSignedIn ? _session.GetValueOrDefault("email", "") : "";

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _sessionLock.WaitAsync(cancellationToken);
        try
        {
            string host = _store.GetString("AiHostId") ?? "urn:uuid:" + Guid.NewGuid();
            _store.SetString("AiHostId", host);
            string client = _session.GetValueOrDefault("client_id", "dynamic_agent_client");
            string state = RandomToken();
            string nonce = RandomToken();
            string verifier = RandomToken();
            // TCP loopback avoids HTTP.sys URL reservations and holds the port throughout sign-in.
            using TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int number = ((IPEndPoint)listener.LocalEndpoint).Port;
            string callback = $"http://127.0.0.1:{number}/auth/callback";
            Dictionary<string, string> query = new()
            {
                ["client_id"] = client, ["ext_agent_host_id"] = host,
                ["response_type"] = "code", ["redirect_uri"] = callback,
                ["scope"] = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct",
                ["resource"] = Api, ["state"] = state, ["nonce"] = nonce,
                ["code_challenge_method"] = "S256",
                ["code_challenge"] = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            };
            if (client == "dynamic_agent_client") { query["agent_name_hint"] = "SimpleGit11"; }
            else if (_session.TryGetValue("id_token", out string? hint)) { query["id_token_hint"] = hint; }
            string url = "https://auth.openai.com/api/accounts/authorize?" + string.Join("&", query.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            NameValueCollection returned;
            while (true)
            {
                using TcpClient browser = await listener.AcceptTcpClientAsync(cancellationToken);
                using NetworkStream stream = browser.GetStream();
                using CancellationTokenSource readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                using StreamReader reader = new(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                string? line;
                try { line = await reader.ReadLineAsync(readTimeout.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { continue; }
                int headerSize = 0;
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(readTimeout.Token)))
                {
                    headerSize++;
                    if (headerSize > 100) { throw new InvalidOperationException(_strings.GetString("AiSignInFailed")); }
                }
                string[] request = line?.Split(' ') ?? [];
                if (request.Length < 2 || request[0] != "GET" || !Uri.TryCreate("http://127.0.0.1" + request[1], UriKind.Absolute, out Uri? received))
                { continue; }
                returned = HttpUtility.ParseQueryString(received.Query);
                bool valid = received.AbsolutePath == "/auth/callback" && returned["state"] == state;
                byte[] body = Encoding.UTF8.GetBytes(valid ? _strings.GetString("AiBrowserReturn") : _strings.GetString("AiSignInFailed"));
                byte[] headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {(valid ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(headers, cancellationToken);
                await stream.WriteAsync(body, cancellationToken);
                if (valid) { break; }
            }
            string? code = returned["code"];
            string? issued = returned["client_id"];
            if (string.IsNullOrWhiteSpace(code) || (client == "dynamic_agent_client" && string.IsNullOrWhiteSpace(issued)) || (client != "dynamic_agent_client" && issued is not null && issued != client))
            { throw new InvalidOperationException(_strings.GetString("AiSignInFailed")); }
            client = issued ?? client;
            Dictionary<string, string> tokens = await ExchangeAsync(new()
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client,
                ["code"] = code, ["code_verifier"] = verifier, ["redirect_uri"] = callback, ["resource"] = Api
            }, cancellationToken);
            string identity = await ValidateIdentityAsync(tokens["id_token"], client, nonce, cancellationToken);
            if (client == _session.GetValueOrDefault("client_id") && identity != _session.GetValueOrDefault("sub"))
            { throw new InvalidOperationException(_strings.GetString("AiSignInFailed")); }
            tokens["client_id"] = client;
            tokens["sub"] = identity;
            Save(tokens);
        }
        finally { _sessionLock.Release(); }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        await _sessionLock.WaitAsync(cancellationToken);
        try
        {
            if (_session.TryGetValue("refresh_token", out string? refresh))
            {
                using HttpResponseMessage result = await _http.PostAsync("https://auth.openai.com/api/accounts/oauth/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
                { ["token"] = refresh, ["token_type_hint"] = "refresh_token", ["client_id"] = _session["client_id"] }), cancellationToken);
                await CheckResponseAsync(result, _strings.GetString, "AiRevokeStage", cancellationToken);
            }
            Dictionary<string, string> registration = new();
            foreach (string key in new[] { "client_id", "sub", "email" })
            { if (_session.TryGetValue(key, out string? value)) { registration[key] = value; } }
            // Retain the registration for the next sign-in, but remove all renewable credentials.
            Save(registration);
        }
        finally { _sessionLock.Release(); }
    }

    public async Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Api + "/models");
        await AuthorizeAsync(request, cancellationToken);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
        await CheckResponseAsync(response, _strings.GetString, "AiModelsStage", cancellationToken);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return json.RootElement.GetProperty("models").EnumerateArray()
            .Where(model => model.GetProperty("visibility").GetString() == "list")
            .Select(model => model.GetProperty("slug").GetString()!).ToArray();
    }

    public async Task<string> GenerateAsync(string model, string instructions, string input, int maximumCharacters, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, Api + "/responses");
        await AuthorizeAsync(request, cancellationToken);
        request.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model, instructions, input = new[] { new { role = "user", content = input } }, store = false, stream = true
        }), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await CheckResponseAsync(response, _strings.GetString, "AiGenerationStage", cancellationToken);
        using StreamReader reader = new(await response.Content.ReadAsStreamAsync(cancellationToken));
        StringBuilder output = new();
        while (await reader.ReadLineAsync(cancellationToken) is string line)
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal) || line == "data: [DONE]") { continue; }
            using JsonDocument json = JsonDocument.Parse(line[6..]);
            string? type = json.RootElement.GetProperty("type").GetString();
            if (type == "response.output_text.delta")
            {
                output.Append(json.RootElement.GetProperty("delta").GetString());
                if (output.Length > maximumCharacters) { throw new InvalidOperationException(_strings.GetString("AiOutputTooLarge")); }
            }
            if (type == "response.completed") { return output.ToString(); }
            if (type is "response.failed" or "response.incomplete" or "error")
            { throw new InvalidOperationException(_strings.GetString("AiGenerationFailed")); }
        }
        throw new InvalidOperationException(_strings.GetString("AiGenerationFailed"));
    }

    private async Task AuthorizeAsync(HttpRequestMessage request, CancellationToken token)
    {
        await _sessionLock.WaitAsync(token);
        try
        {
            if (!_session.ContainsKey("access_token")) { throw new InvalidOperationException(_strings.GetString("AiNotConnected")); }
            if (!long.TryParse(_session.GetValueOrDefault("expires_at"), out long expiry) || expiry < DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds())
            {
                Dictionary<string, string> tokens = await ExchangeAsync(new()
                {
                    ["grant_type"] = "refresh_token", ["client_id"] = _session["client_id"],
                    ["refresh_token"] = _session["refresh_token"], ["resource"] = Api
                }, token);
                Dictionary<string, string> next = new(_session);
                foreach ((string key, string value) in tokens) { next[key] = value; }
                Save(next);
            }
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _session["access_token"]);
        }
        finally { _sessionLock.Release(); }
    }

    private async Task<Dictionary<string, string>> ExchangeAsync(Dictionary<string, string> form, CancellationToken token)
    {
        using HttpResponseMessage response = await _http.PostAsync("https://auth.openai.com/api/accounts/oauth/token", new FormUrlEncodedContent(form), token);
        await CheckResponseAsync(response, _strings.GetString, "AiTokenStage", token);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        Dictionary<string, string> values = json.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.ToString());
        if (values.TryGetValue("scope", out string? scope) && !scope.Split(' ').Contains("chatgpt.tokens.use.direct"))
        { throw new InvalidOperationException(_strings.GetString("AiSignInFailed")); }
        if (form["grant_type"] == "authorization_code" && !values.ContainsKey("scope"))
        { throw new InvalidOperationException(_strings.GetString("AiSignInFailed")); }
        values["expires_at"] = DateTimeOffset.UtcNow.AddSeconds(json.RootElement.GetProperty("expires_in").GetInt32()).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        return values;
    }

    private async Task<string> ValidateIdentityAsync(string jwt, string client, string nonce, CancellationToken token)
    {
        string[] parts = jwt.Split('.');
        if (parts.Length != 3) { throw new CryptographicException(); }
        using JsonDocument header = JsonDocument.Parse(Decode(parts[0]));
        using JsonDocument payload = JsonDocument.Parse(Decode(parts[1]));
        using JsonDocument keys = JsonDocument.Parse(await _http.GetStringAsync("https://auth.openai.com/.well-known/jwks.json", token));
        JsonElement key = keys.RootElement.GetProperty("keys").EnumerateArray().First(key => key.GetProperty("kid").GetString() == header.RootElement.GetProperty("kid").GetString());
        using RSA rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters { Modulus = Decode(key.GetProperty("n").GetString()!), Exponent = Decode(key.GetProperty("e").GetString()!) });
        JsonElement claims = payload.RootElement;
        JsonElement audience = claims.GetProperty("aud");
        bool validAudience = audience.ValueKind == JsonValueKind.Array ? audience.EnumerateArray().Any(value => value.GetString() == client) : audience.GetString() == client;
        if (header.RootElement.GetProperty("alg").GetString() != "RS256"
            || !rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Decode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            || claims.GetProperty("iss").GetString() != "https://auth.openai.com" || !validAudience
            || claims.GetProperty("exp").GetInt64() <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            || (claims.TryGetProperty("nbf", out JsonElement notBefore) && notBefore.GetInt64() > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            || claims.GetProperty("nonce").GetString() != nonce)
        { throw new CryptographicException(_strings.GetString("AiSignInFailed")); }
        return claims.GetProperty("sub").GetString()!;
    }

    private void Save(Dictionary<string, string> session)
    {
        if (session.TryGetValue("id_token", out string? jwt))
        {
            using JsonDocument claims = JsonDocument.Parse(Decode(jwt.Split('.')[1]));
            if (claims.RootElement.TryGetProperty("email", out JsonElement email)) { session["email"] = email.GetString() ?? ""; }
        }
        new PasswordVault().Add(new PasswordCredential(Resource, "session", JsonSerializer.Serialize(session)));
        _session = session;
    }

    internal static async Task CheckResponseAsync(HttpResponseMessage response, Func<string, string> getString,
        string operationResource, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (response.IsSuccessStatusCode) { return; }

        string? code = null;
        try
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            using JsonDocument json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("error", out JsonElement error))
            {
                if (error.ValueKind == JsonValueKind.String) { code = error.GetString(); }
                else if (error.ValueKind == JsonValueKind.Object
                    && error.TryGetProperty("code", out JsonElement errorCode)
                    && errorCode.ValueKind == JsonValueKind.String)
                { code = errorCode.GetString(); }
            }
        }
        catch (JsonException) { }

        // Only machine-readable diagnostics are displayed. Error bodies can contain reflected credentials.
        if (!IsDiagnosticIdentifier(code)) { code = null; }
        string reasonResource = code switch
        {
            "unsupported_country_region_territory" => "AiRegionUnsupported",
            "subscription_sharing_user_not_eligible" => "AiPlanUnavailable",
            "subscription_sharing_route_not_supported" => "AiRouteUnavailable",
            "chatpass_v2_scope_not_authorized" or "chatpass_v2_invalid_authorization_context" => "AiPlanPermissionDenied",
            _ => response.StatusCode == HttpStatusCode.TooManyRequests ? "AiUsageLimit" : "AiConnectionFailed"
        };
        string message = string.Format(System.Globalization.CultureInfo.CurrentCulture,
            getString("AiHttpErrorFormat"), getString(operationResource),
            (int)response.StatusCode, getString(reasonResource));
        if (code is not null)
        {
            message += " " + string.Format(System.Globalization.CultureInfo.CurrentCulture,
                getString("AiErrorCodeFormat"), code);
        }
        string? requestId = response.Headers.TryGetValues("x-request-id", out IEnumerable<string>? ids)
            ? ids.FirstOrDefault() : null;
        if (IsDiagnosticIdentifier(requestId))
        {
            message += " " + string.Format(System.Globalization.CultureInfo.CurrentCulture,
                getString("AiRequestIdFormat"), requestId);
        }
        InvalidOperationException exception = new(message);
        exception.Data["HttpStatus"] = (int)response.StatusCode;
        exception.Data["Operation"] = operationResource;
        if (code is not null) { exception.Data["ErrorCode"] = code; }
        if (IsDiagnosticIdentifier(requestId)) { exception.Data["RequestId"] = requestId; }
        throw exception;
    }

    private static bool IsDiagnosticIdentifier(string? value) => !string.IsNullOrEmpty(value)
        && value.Length <= 128 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static string RandomToken() => Encode(RandomNumberGenerator.GetBytes(32));
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] Decode(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));
}
