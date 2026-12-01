using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;
using Xunit.Sdk;

namespace AgentGateway.Samples.Tests;

public abstract class GatewayTestBase : IAsyncLifetime
{
    private readonly HttpClient _httpClient;
    protected GatewaySettings Settings { get; }
    protected ITestOutputHelper Output { get; }

    protected GatewayTestBase(ITestOutputHelper output)
    {
        Output = output;

        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("testsettings.json", optional: false)
            .AddEnvironmentVariables()
            .Build();

        Settings = configuration.Get<GatewaySettings>() ?? new GatewaySettings();
        _httpClient = new HttpClient();
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual ValueTask DisposeAsync()
    {
        _httpClient.Dispose();
        return ValueTask.CompletedTask;
    }

    protected static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    protected HttpClient HttpClient => _httpClient;

    protected string UiBaseUrl => Settings.Gateway.UiUrl.TrimEnd('/');

    protected UserSettings User(string key) =>
        Settings.Users.TryGetValue(key, out var user)
            ? user
            : throw new InvalidOperationException(
                $"testsettings.json has no user '{key}'. Known users: {string.Join(", ", Settings.Users.Keys)}"
            );

    /// <summary>
    /// Skips when the role-gated UI gateway is not serving, or when it is not
    /// behind OIDC. Without the redirect the access matrix cannot be evaluated.
    /// </summary>
    protected async Task SkipIfUiGatewayUnavailableAsync()
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler);
            using var response = await client.GetAsync($"{UiBaseUrl}/ui", cts.Token);

            if (response.StatusCode is not HttpStatusCode.Redirect and not HttpStatusCode.Found)
            {
                Assert.Skip(
                    $"the UI gateway at {UiBaseUrl} did not redirect to the identity provider "
                        + $"(status {response.StatusCode}); ui.policies may not be loaded."
                );
            }

            var location = response.Headers.Location?.ToString() ?? string.Empty;
            if (!location.Contains("openid-connect/auth", StringComparison.Ordinal))
            {
                Assert.Skip(
                    $"the UI gateway at {UiBaseUrl} redirected to '{location}' instead of Keycloak."
                );
            }
        }
        catch (SkipException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Assert.Skip($"the UI gateway is not reachable at {UiBaseUrl}: {ex.Message}");
        }
    }

    /// <summary>
    /// Completes the browser login flow and returns a session-bound client.
    /// The returned session may still be denied by role rules; assert on the
    /// response status, not on the sign-in itself.
    /// </summary>
    protected async Task<OidcBrowserSession> SignInToUiAsync(string userKey)
    {
        await SkipIfUiGatewayUnavailableAsync();
        return await OidcBrowserSession.SignInAsync(Settings, User(userKey), CancellationToken);
    }

    /// <summary>
    /// Requests an ID token directly from Keycloak for the UI client. This is the
    /// token the gateway stores in its session cookie, so it is the right subject
    /// for asserting which claims the role rules can see.
    /// </summary>
    protected async Task<string> GetUiIdTokenAsync(string userKey)
    {
        var user = User(userKey);
        var form = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["client_id"] = Settings.Keycloak.UiClientId,
                ["client_secret"] = Settings.Keycloak.UiClientSecret,
                ["username"] = user.Username,
                ["password"] = user.Password,
                ["scope"] = "openid profile email",
            }
        );

        var response = await _httpClient.PostAsync(
            Settings.Keycloak.TokenUrl,
            form,
            CancellationToken
        );
        var body = await response.Content.ReadAsStringAsync(CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        json.RootElement.TryGetProperty("id_token", out var idToken)
            .ShouldBeTrue($"Keycloak returned no id_token for '{userKey}': {body}");

        return idToken.GetString()!;
    }

    protected static IReadOnlyList<string> ReadStringArray(JsonElement payload, string property) =>
        payload.TryGetProperty(property, out var value)
            ? value.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToList()
            : [];

    /// <summary>
    /// Skips the current test if the given endpoint is not reachable.
    /// Use this to keep the suite useful when the Docker stack is not running.
    /// </summary>
    protected async Task SkipIfNotReachableAsync(string url, string because)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            var response = await _httpClient.GetAsync(url, cts.Token);
            if ((int)response.StatusCode >= 500)
            {
                Assert.Skip($"{because} returned server error {response.StatusCode} at {url}");
            }
        }
        catch (SkipException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Assert.Skip($"{because} is not reachable at {url}: {ex.Message}");
        }
    }

    /// <summary>
    /// Lists MCP tools, skipping when the gateway is healthy but a multiplexed
    /// target behind it is down. Losing an upstream is an environment problem,
    /// not an authorization result, so it must not fail the suite.
    /// </summary>
    protected async Task<IReadOnlyList<string>> ListMcpToolsOrSkipAsync(
        string cacheKey,
        string bearerToken
    )
    {
        try
        {
            return await McpToolClient.ListToolsAsync(
                Settings,
                cacheKey,
                bearerToken,
                CancellationToken
            );
        }
        catch (Exception exception) when (McpToolClient.IsUpstreamUnavailable(exception))
        {
            Assert.Skip($"an MCP target is not running: {exception.Message}");
            throw;
        }
    }

    protected async Task<string> GetKeycloakTokenAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default
    )
    {
        var form = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["client_id"] = Settings.Keycloak.ClientId,
                ["client_secret"] = Settings.Keycloak.ClientSecret,
                ["username"] = username,
                ["password"] = password,
            }
        );

        var response = await _httpClient.PostAsync(
            Settings.Keycloak.TokenUrl,
            form,
            cancellationToken
        );
        response.StatusCode.ShouldBe(
            HttpStatusCode.OK,
            await response.Content.ReadAsStringAsync(cancellationToken)
        );

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        return json.GetProperty("access_token").GetString()!;
    }

    protected static JsonElement ParseJwtPayload(string accessToken)
    {
        var parts = accessToken.Split('.');
        parts.Length.ShouldBe(3);

        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload += new string('=', (4 - payload.Length % 4) % 4);

        var bytes = Convert.FromBase64String(payload);
        return JsonDocument.Parse(bytes).RootElement;
    }
}
