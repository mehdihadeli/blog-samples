# AgentGateway Sample Tests

These are xUnit v3 integration tests. They call the running AgentGateway,
Keycloak, and ToolHive MCP proxies; they are not isolated unit tests.

## Prerequisites

From `samples/agentgateway-ai-gateway`:

1. Put values in `deployments/.env`:

   ```dotenv
   DEEPSEEK_API_KEY=your-deepseek-api-key
   DEEPSEEK_ENDPOINT=api.deepseek.com:443
   ```

2. Start the external MCP proxies before running tests:

   ```bash
   ./scripts/start-mcps.sh
   ```

   On Windows, run this Bash script from Git Bash or WSL. It starts the
   registry-backed `mcp-everything` on port `19101` and
   `mcp-sequentialthinking` on port `19103`.

3. Start the Compose stack:

   ```bash
   docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml up -d --build
   ```

   Compose publishes one host port per agentgateway listener: MCP on `3000`,
   A2A on `3001`, API-key LLM on `4000`, browser OIDC on `4001`, VS Code JWT on
   `4002`, Admin on `15000`, the role-gated UI on `15001`, and metrics on
   `15020`. Keycloak is on `8080` and Grafana on `3300`.

4. Start the Aspire AppHost for the first-party .NET MCPs and `SupportAgent`:

   ```bash
   aspire start --apphost src/AppHost/AppHost.csproj --non-interactive --nologo
   ```

   Aspire binds `mcp-tickets`, `mcp-catalog`, `mcp-customers`, `mcp-time`, and
   `support-agent` to host ports `8081-8084` and `9999`, which the gateway
   reaches through Docker host aliases.

## Run Tests

Run from the sample root:

```bash
dotnet test tests/AgentGateway.Samples.Tests/AgentGateway.Samples.Tests.csproj
```

PowerShell does not automatically load `.env` files. Set provider variables
in the current PowerShell session if provider-backed tests should run:

```powershell
$env:DEEPSEEK_API_KEY = (Get-Content deployments/.env | Where-Object { $_ -match '^DEEPSEEK_API_KEY=' }) -replace '^DEEPSEEK_API_KEY=', ''
$env:DEEPSEEK_ENDPOINT = (Get-Content deployments/.env | Where-Object { $_ -match '^DEEPSEEK_ENDPOINT=' }) -replace '^DEEPSEEK_ENDPOINT=', ''
```

Tests that require the external provider are skipped when
`DEEPSEEK_API_KEY` is absent. A missing Keycloak, gateway, or MCP upstream also
skips the affected test instead of reporting a false failure, so a green run on
a partially started stack means "everything that could run passed".

### Running one area

The runner uses Microsoft Testing Platform syntax:

```powershell
dotnet test tests/AgentGateway.Samples.Tests/AgentGateway.Samples.Tests.csproj -- --filter-class "*AccessControlTests"
dotnet test tests/AgentGateway.Samples.Tests/AgentGateway.Samples.Tests.csproj -- --filter-class "*RoleClaimTests"
```

## Test layout

| Path | Contents |
| --- | --- |
| `Infrastructure/` | `GatewayTestBase` (settings, token helpers, skip policy), `OidcBrowserSession` (browser-shaped OIDC login), `McpToolClient` (cached tool discovery), `GatewayTestCaseOrderer`, `TestAssembly` |
| `Fixtures/` | `testsettings.json` (endpoints, realm clients, users, virtual keys) and `GatewaySettings` (its strongly typed model) |
| `*Tests.cs` | The test classes, one per gateway area |

`AccessControlTests` is the matrix from the article: which role reaches which
console page, which API calls a non-admin may make, and what a consumer can do
without ever seeing the console. `RoleClaimTests` pins the token contract those
rules depend on, so a Keycloak mapper change fails a test instead of silently
opening or closing the console.


## Cleanup

Stop the Compose stack and external MCP proxies after testing:

```bash
docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml down
./scripts/stop-mcps.sh
aspire stop --apphost src/AppHost/AppHost.csproj
```
