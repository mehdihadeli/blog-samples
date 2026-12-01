using System.Text.Json;
using Shouldly;
using Xunit;

namespace AgentGateway.Samples.Tests;

/// <summary>
/// The role rules in <c>ui.policies</c> only work because Keycloak copies realm
/// roles into <c>agw_roles</c> on the ID token, which is the token the gateway
/// keeps in its session cookie. These tests pin that contract.
/// </summary>
public sealed class RoleClaimTests : GatewayTestBase
{
    public RoleClaimTests(ITestOutputHelper output)
        : base(output) { }

    [Theory]
    [InlineData("Admin", "agw-admin")]
    [InlineData("Admin", "agw-platform")]
    [InlineData("Admin", "agw-consumer")]
    [InlineData("Platform", "agw-platform")]
    [InlineData("User", "agw-consumer")]
    [InlineData("Alice", "agw-consumer")]
    [InlineData("Bob", "agw-consumer")]
    public async Task Should_Emit_Realm_Roles_In_Ui_Id_Token(string userKey, string expectedRole)
    {
        var payload = ParseJwtPayload(await GetUiIdTokenOrSkipAsync(userKey));
        var roles = ReadStringArray(payload, "agw_roles");

        roles.ShouldContain(expectedRole);
    }

    [Theory]
    [InlineData("User", "agw-admin")]
    [InlineData("User", "agw-platform")]
    [InlineData("Platform", "agw-admin")]
    public async Task Should_Not_Emit_Higher_Roles_In_Consumer_Id_Token(
        string userKey,
        string unexpectedRole
    )
    {
        var payload = ParseJwtPayload(await GetUiIdTokenOrSkipAsync(userKey));

        ReadStringArray(payload, "agw_roles").ShouldNotContain(unexpectedRole);
    }

    [Fact]
    public async Task Should_Emit_Roles_As_Array_Not_Delimited_String()
    {
        var payload = ParseJwtPayload(await GetUiIdTokenOrSkipAsync("Platform"));

        payload.TryGetProperty("agw_roles", out var claim).ShouldBeTrue();
        claim.ValueKind.ShouldBe(JsonValueKind.Array);
        claim.GetArrayLength().ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData("Alice", "support-admin")]
    [InlineData("Alice", "support-user")]
    [InlineData("User", "support-user")]
    [InlineData("Bob", "support-user")]
    public async Task Should_Keep_Support_Roles_In_Access_Token_For_Mcp_Authorization(
        string userKey,
        string expectedRole
    )
    {
        var user = User(userKey);
        string token;
        try
        {
            token = await GetKeycloakTokenAsync(user.Username, user.Password);
        }
        catch (HttpRequestException exception)
        {
            Assert.Skip($"the identity provider is not reachable: {exception.Message}");
            throw;
        }

        var payload = ParseJwtPayload(token);
        var roles = ReadStringArray(
            payload.GetProperty("realm_access"),
            "roles"
        );

        roles.ShouldContain(expectedRole);
    }

    [Fact]
    public async Task Should_Omit_Support_Admin_Role_From_Consumer_Access_Token()
    {
        var user = User("User");
        string token;
        try
        {
            token = await GetKeycloakTokenAsync(user.Username, user.Password);
        }
        catch (HttpRequestException exception)
        {
            Assert.Skip($"the identity provider is not reachable: {exception.Message}");
            throw;
        }

        var payload = ParseJwtPayload(token);
        var roles = ReadStringArray(payload.GetProperty("realm_access"), "roles");

        roles.ShouldNotContain("support-admin");
    }

    private async Task<string> GetUiIdTokenOrSkipAsync(string userKey)
    {
        try
        {
            return await GetUiIdTokenAsync(userKey);
        }
        catch (HttpRequestException exception)
        {
            Assert.Skip($"the identity provider is not reachable: {exception.Message}");
            throw;
        }
    }
}
