using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Shouldly;
using Xunit;

namespace AgentGateway.Samples.Tests;

/// <summary>
/// The access tiers from the article: <c>agw-admin</c> gets the whole console,
/// <c>agw-platform</c> gets the read-only topology pages, and consumers get no
/// console at all while keeping programmatic access to the LLM and MCP APIs.
/// </summary>
public sealed class AccessControlTests : GatewayTestBase
{
    public AccessControlTests(ITestOutputHelper output)
        : base(output) { }

    [Theory]
    [InlineData("Admin", "/ui")]
    [InlineData("Admin", "/ui/llm/models")]
    [InlineData("Admin", "/ui/llm/keys")]
    [InlineData("Admin", "/ui/llm/policies")]
    [InlineData("Admin", "/ui/llm/guardrails")]
    [InlineData("Admin", "/ui/llm/logs")]
    [InlineData("Admin", "/ui/llm/costs")]
    [InlineData("Admin", "/ui/traffic")]
    [InlineData("Admin", "/ui/cel")]
    [InlineData("Admin", "/ui/settings/ui")]
    [InlineData("Platform", "/ui")]
    [InlineData("Platform", "/ui/llm/models")]
    [InlineData("Platform", "/ui/llm/providers")]
    [InlineData("Platform", "/ui/llm/logs")]
    [InlineData("Platform", "/ui/llm/costs")]
    [InlineData("Platform", "/ui/mcp/servers")]
    public async Task Should_Allow_Console_Pages_For_Operator_Roles(string userKey, string path)
    {
        using var session = await SignInToUiAsync(userKey);
        session.LandingStatus.ShouldBe(HttpStatusCode.OK, $"sign-in for {userKey}");

        using var response = await session.GetAsync(path);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("User", "/ui")]
    [InlineData("User", "/ui/llm/models")]
    [InlineData("User", "/ui/mcp/servers")]
    [InlineData("User", "/ui/llm/costs")]
    [InlineData("Platform", "/ui/llm/keys")]
    [InlineData("Platform", "/ui/llm/policies")]
    [InlineData("Platform", "/ui/llm/guardrails")]
    [InlineData("Platform", "/ui/traffic")]
    [InlineData("Platform", "/ui/cel")]
    [InlineData("Platform", "/ui/settings/ui")]
    public async Task Should_Forbid_Console_Pages_Outside_Role(string userKey, string path)
    {
        using var session = await SignInToUiAsync(userKey);

        using var response = await session.GetAsync(path);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Should_Deny_Consumer_On_First_Console_Request_After_Successful_Login()
    {
        // Sign-in itself throws when no gateway session cookie is issued, so a
        // 403 here proves the user authenticated and the role rule denied them.
        using var session = await SignInToUiAsync("User");

        session.LandingStatus.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/ui")]
    [InlineData("/ui/llm/models")]
    [InlineData("/api/config/effective")]
    public async Task Should_Redirect_Anonymous_Requests_To_Identity_Provider(string path)
    {
        await SkipIfUiGatewayUnavailableAsync();

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync($"{UiBaseUrl}{path}");

        response.StatusCode.ShouldBe(HttpStatusCode.Found);
        var location = response.Headers.Location?.ToString() ?? string.Empty;
        location.ShouldContain("openid-connect/auth");
        location.ShouldContain("code_challenge_method=S256");
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("Platform")]
    public async Task Should_Expose_Effective_Config_To_Console_Roles(string userKey)
    {
        using var session = await SignInToUiAsync(userKey);

        using var response = await session.GetAsync("/api/config/effective");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Should_Deny_Effective_Config_To_Consumer_Role()
    {
        using var session = await SignInToUiAsync("User");

        using var response = await session.GetAsync("/api/config/effective");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("Platform")]
    [InlineData("User")]
    public async Task Should_Forbid_Config_Writes_For_Non_Admin_Roles(string userKey)
    {
        using var session = await SignInToUiAsync(userKey);

        using var response = await session.SendAsync(
            HttpMethod.Put,
            "/api/config/resources/Gateway/probe",
            "{}"
        );

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Should_Let_Admin_Reach_Config_Write_Handler()
    {
        using var session = await SignInToUiAsync("Admin");

        // An empty body is rejected by the handler with 422. Reaching the
        // handler, rather than 403, is what proves the admin rule passed.
        using var response = await session.SendAsync(
            HttpMethod.Put,
            "/api/config/resources/Gateway/probe",
            "{}"
        );

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Theory]
    [InlineData("Alice")]
    [InlineData("Bob")]
    [InlineData("User")]
    public async Task Should_Accept_Provisioned_Virtual_Api_Key_On_Llm_Listener(string userKey)
    {
        await SkipIfNotReachableAsync(Settings.Gateway.LlmUrl, "LLM gateway");

        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Settings.ApiKeys[userKey]
        );

        using var response = await client.GetAsync($"{Settings.Gateway.LlmUrl.TrimEnd('/')}/models");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("sk-not-a-provisioned-key")]
    [InlineData("")]
    public async Task Should_Reject_Unprovisioned_Virtual_Api_Key_On_Llm_Listener(string apiKey)
    {
        await SkipIfNotReachableAsync(Settings.Gateway.LlmUrl, "LLM gateway");

        using var client = new HttpClient();
        if (apiKey.Length > 0)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                apiKey
            );
        }

        using var response = await client.GetAsync($"{Settings.Gateway.LlmUrl.TrimEnd('/')}/models");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Should_Limit_Consumer_Role_To_ReadOnly_Mcp_Tools()
    {
        await SkipIfNotReachableAsync(Settings.Gateway.McpUrl, "MCP gateway");
        var user = User("User");
        var token = await GetKeycloakTokenAsync(user.Username, user.Password);

        var tools = await ListMcpToolsOrSkipAsync("user", token);

        tools.ShouldContain(name => name.StartsWith("tickets_", StringComparison.Ordinal));
        tools.ShouldNotContain(name => name.StartsWith("customers_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_Keep_Admin_Interface_Unauthenticated()
    {
        // ui.policies only apply to the UI gateway. The admin interface stays
        // open by design, which is why it must not be published in production.
        await SkipIfNotReachableAsync(Settings.Gateway.AdminUrl, "AgentGateway Admin UI");

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync(
            $"{Settings.Gateway.AdminUrl.TrimEnd('/')}/ui/llm/models"
        );

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
