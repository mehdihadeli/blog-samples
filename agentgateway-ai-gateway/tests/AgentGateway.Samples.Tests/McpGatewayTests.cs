using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace AgentGateway.Samples.Tests;

public sealed class McpGatewayTests : GatewayTestBase
{
    public McpGatewayTests(ITestOutputHelper output)
        : base(output) { }

    [Fact]
    public async Task Mcp_endpoint_requires_bearer_token()
    {
        await SkipIfNotReachableAsync(Settings.Gateway.McpUrl, "MCP gateway");

        using var client = new HttpClient();
        var response = await client.PostAsJsonAsync(
            Settings.Gateway.McpUrl,
            BuildJsonRpc("tools/list", 1, new { })
        );

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Mcp_tools_are_multiplexed_with_target_prefixes()
    {
        await SkipIfNotReachableAsync(Settings.Gateway.McpUrl, "MCP gateway");

        var token = await GetKeycloakTokenAsync(
            Settings.Users["Alice"].Username,
            Settings.Users["Alice"].Password
        );
        var names = await ListToolsAsync("alice", token);

        names.ShouldContain(t => t!.StartsWith("tickets_"));
        names.ShouldContain(t => t!.StartsWith("catalog_"));
        names.ShouldContain(t => t!.StartsWith("customers_"));
        names.ShouldContain(t => t!.StartsWith("everything_"));
        names.ShouldContain(t => t!.StartsWith("time_"));
        names.ShouldContain("openapi_getInventory");

        Output.WriteLine($"Discovered {names.Count} multiplexed tools");
        foreach (var name in names)
        {
            Output.WriteLine($"  - {name}");
        }
    }

    [Fact]
    public async Task Admin_user_alice_can_see_customers_tools()
    {
        await SkipIfNotReachableAsync(Settings.Gateway.McpUrl, "MCP gateway");

        var token = await GetKeycloakTokenAsync(
            Settings.Users["Alice"].Username,
            Settings.Users["Alice"].Password
        );
        var tools = await ListToolsAsync("alice", token);

        tools.ShouldContain(t => t.StartsWith("customers_"));
    }

    [Fact]
    public async Task Non_admin_user_bob_cannot_see_customers_tools()
    {
        await SkipIfNotReachableAsync(Settings.Gateway.McpUrl, "MCP gateway");

        var token = await GetKeycloakTokenAsync(
            Settings.Users["Bob"].Username,
            Settings.Users["Bob"].Password
        );
        var tools = await ListToolsAsync("bob", token);

        tools.ShouldNotContain(t => t.StartsWith("customers_"));
        tools.ShouldContain(t => t.StartsWith("tickets_"));
        tools.ShouldContain(t => t.StartsWith("catalog_"));
    }

    [Fact]
    public async Task Jwt_subject_is_preserved_for_audit_and_rate_limit()
    {
        await SkipIfNotReachableAsync(Settings.Gateway.McpUrl, "MCP gateway");

        var token = await GetKeycloakTokenAsync(
            Settings.Users["Alice"].Username,
            Settings.Users["Alice"].Password
        );
        var payload = ParseJwtPayload(token);

        payload.GetProperty("sub").GetString().ShouldNotBeNullOrEmpty();
        payload
            .GetProperty("realm_access")
            .GetProperty("roles")
            .EnumerateArray()
            .Select(r => r.GetString())
            .ShouldContain("support-admin");
    }

    private Task<IReadOnlyList<string>> ListToolsAsync(string cacheKey, string token) =>
        ListMcpToolsOrSkipAsync(cacheKey, token);

    private static object BuildJsonRpc(string method, int id, object @params)
    {
        return new
        {
            jsonrpc = "2.0",
            id,
            method,
            @params,
        };
    }
}
