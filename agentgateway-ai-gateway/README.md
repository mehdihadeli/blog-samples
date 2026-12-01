# AgentGateway AI Gateway Sample

A runnable reference for running [AgentGateway](https://agentgateway.dev) as an
AI gateway in front of LLM, MCP, and A2A traffic, with identity (Keycloak),
local rate limiting (in-memory token buckets), guardrails, and full
observability (OpenTelemetry + Grafana LGTM + self-hosted Langfuse).

Each AgentGateway listener publishes its own host port, so the URL tells you
which authentication boundary you are crossing: API key (`4000`), MCP OAuth
(`3000`), browser OIDC (`4001`), VS Code JWT (`4002`), or A2A JWT (`3001`).
There is no extra edge proxy in front of the gateway.

## Architecture

```mermaid
flowchart TD
  Client[Clients\nSupportChat, browser, VS Code, operators]

  Client -->|API key| LLM[AgentGateway :4000\nAPI-key LLM]
  Client -->|OIDC PKCE| Browser[AgentGateway :4001\nBrowser LLM]
  Client -->|JWT| VsL[AgentGateway :4002\nVS Code LLM]
  Client -->|Keycloak JWT| MCPL[AgentGateway :3000\nMCP multiplexer]
  Client -->|Keycloak JWT| A2AL[AgentGateway :3001\nA2A proxy]
  Client -->|no auth| AdminL[AgentGateway :15000\nAdmin UI]
  Client -->|OIDC| KC[Keycloak :8080]

  LLM --> DeepSeek[DeepSeek]
  MCPL --> DotNetMcp[.NET MCP servers]
  MCPL --> ToolHive[ToolHive MCP proxies\neverything, sequentialthinking]
  MCPL --> OpenApiMcp[OpenAPI MCP target]
  A2AL --> SupportAgent[SupportAgent]

  LLM --> OTel[OpenTelemetry Collector]
  OTel --> Tempo[Tempo]
  OTel --> Loki[Loki]
  OTel --> Langfuse[Langfuse]
  Prometheus[Prometheus] --> GrafanaUi[Grafana :3300]
```

Rate limiting is local by default: the gateway holds in-memory token buckets
for LLM and MCP traffic. The optional `docker-compose.ratelimit.yaml` overlay
switches the sample to the remote Envoy ratelimit service.

## Public endpoints

The sample keeps one public endpoint per authentication boundary. Changing the
active auth model is an AgentGateway config change, not a change to the URL of
an unrelated proxy.

| Public entry                              | Service                     | Active auth model                 | Notes                                                                                |
| ----------------------------------------- | --------------------------- | --------------------------------- | ------------------------------------------------------------------------------------ |
| `http://localhost:4000/v1/*`              | AgentGateway `:4000`        | API key                           | Main OpenAI-compatible LLM route.                                                    |
| `http://localhost:3000/mcp`               | AgentGateway `:3000`        | `mcpAuthentication` with Keycloak | Default MCP route in this sample. API key remains available as a config alternative. |
| `http://localhost:4001/v1/*`              | AgentGateway `:4001`        | OIDC + PKCE                       | Browser login flow managed by AgentGateway.                                          |
| `http://localhost:4002/v1/*`              | AgentGateway `:4002`        | JWT                               | Intended for a custom VS Code provider that completes PKCE itself.                   |
| `http://localhost:3001/*`                 | AgentGateway `:3001`        | JWT                               | A2A route: agent card and `v1/message:send`.                                         |
| `http://localhost:8080/*`                 | Keycloak `:8080`            | Keycloak UI and OIDC endpoints    | Auth surface used by every client.                                                   |
| `http://localhost:15000/ui/`              | AgentGateway `:15000`       | None by default                   | Local operator UI and MCP Tool Playground.                                           |
| `http://localhost:15020/metrics`          | AgentGateway `:15020`       | None                              | Gateway Prometheus metrics.                                                          |
| `http://localhost:8889/metrics`           | Collector `:8889`           | None                              | Collector metrics.                                                                   |
| `http://localhost:3300/`                  | Grafana `:3000`             | Grafana login                     | Dashboards and Explore.                                                              |
| `http://localhost:3101/`                  | Langfuse `:3000`            | Langfuse login                    | LLM trace UI. Credentials are the seeded `admin@example.com` / `admin-password`.      |

### Why each service has its own port

A single edge proxy would hide the detail this sample is about: in
AgentGateway, the *listener* is the authentication boundary. Publishing
`4000`, `4001`, `4002`, `3000`, and `3001` separately makes that boundary
visible in the URL and keeps the policy attached to the listener instead of a
front proxy's path table. Grafana and Langfuse also stay on their own ports so
their stock images keep root-relative asset and auth paths.

## What each piece does

| Piece                                                      | Role                                                                                                                                                                                              |
| ---------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `agentgateway`                                             | The gateway: API-key LLM listener (4000), browser OIDC/PKCE listener (4001), VS Code JWT listener (4002), MCP multiplexer (3000), A2A proxy (3001), Admin UI (15000), metrics (15020). |
| `Mcp.Tickets`, `Mcp.Catalog`, `Mcp.Customers`              | Three custom .NET MCP servers written with the MCP C# SDK (streamable HTTP at `/mcp`), orchestrated locally by Aspire.                                                                            |
| `mcp-everything`                                           | External stdio reference MCP server, run on the host via ToolHive and proxied to the gateway as streamable HTTP (`scripts/start-mcps.sh`).                                                        |
| `mcp-sequentialthinking`                                   | External stdio Docker MCP server, run on the host via ToolHive and proxied to the gateway as streamable HTTP (`scripts/start-mcps.sh`).                                                           |
| `Mcp.Time`                                                 | Aspire-managed .NET MCP server exposing `get_current_time` over streamable HTTP at port `8084`.                                                                                                   |
| `SupportAgent`                                             | An Aspire-managed .NET A2A agent (a2a-net) hosted behind the gateway's A2A route; it answers via DeepSeek through the gateway.                                                                    |
| `SupportChat`                                              | A console client that talks to the LLM, MCP tools, and the A2A agent exclusively through the gateway.                                                                                             |
| `Keycloak`                                                 | Issues JWTs; the gateway validates them for MCP (`mcpAuthentication`) and uses claims for authorization. Realm, clients, users, and signing keys live in PostgreSQL.                             |
| `postgres`                                                 | One instance, two databases, two roles: `agentgateway` for the request log, `keycloak` for the realm. Created by `deployments/docker-compose/infra/postgres/init.sql`.                                          |
| `otel-collector`, `tempo`, `loki`, `prometheus`, `grafana` | LGTM observability stack: traces, logs, metrics, dashboards. Grafana auto-provisions the official AgentGateway dashboard from `deployments/docker-compose/infra/grafana/dashboards-source/agentgateway-dashboard.json`. |
| `langfuse` + `minio`                                       | Self-hosted LLM observability; the collector fans OTLP traces out to Langfuse as well as Tempo, with MinIO storing Langfuse event payloads.                                                        |

## Models and providers

The gateway defines concrete models for three providers plus the virtual models
that route across them. Clients only ever see these logical ids; the provider
and upstream model live in `params`.

| Provider    | Model                      | USD per 1M tokens (in / out) | Env var             |
| ----------- | -------------------------- | ---------------------------- | ------------------- |
| `deepseek`  | `deepseek-v4-flash`        | 0.30 / 1.20                  | `DEEPSEEK_API_KEY`  |
| `deepseek`  | `deepseek-v4-pro`          | 1.32 / 3.96                  | `DEEPSEEK_API_KEY`  |
| `deepseek`  | `deepseek-v4-flash-vision-exp` | 0.30 / 1.20              | `DEEPSEEK_API_KEY`  |
| `anthropic` | `claude-haiku-4-5`         | 1.00 / 5.00                  | `ANTHROPIC_API_KEY` |
| `anthropic` | `claude-sonnet-4-5`        | 3.00 / 15.00                 | `ANTHROPIC_API_KEY` |
| `anthropic` | `claude-opus-4-5`          | 5.00 / 25.00                 | `ANTHROPIC_API_KEY` |
| `openai`    | `gpt-5-nano`               | 0.05 / 0.40                  | `OPENAI_API_KEY`    |
| `openai`    | `gpt-5-mini`               | 0.25 / 2.00                  | `OPENAI_API_KEY`    |
| `openai`    | `gpt-5`                    | 1.25 / 10.00                 | `OPENAI_API_KEY`    |

Three models are not requestable by clients: `deepseek-v4-flash-backup` is
`visibility: internal` and exists as a failover target. `diag-openai-compat` is
a diagnostic alias that speaks the OpenAI wire format to DeepSeek's compatible
endpoint, so it reports provider `openai` and stays unpriced. `resilient-multi`
is a virtual model that fails over from DeepSeek to GPT-5 mini and then to
Claude Sonnet.

Anthropic and OpenAI keys are optional. The gateway starts and serves DeepSeek
traffic without them; only requests routed to those providers fail with
`x-api-key header is required` or `invalid api key`. The concrete Claude and GPT
models also carry health eviction, so a provider that keeps failing is skipped
for 60 seconds.

Weighted cross-provider routing (`cheap-fast`, `frontier`) lives in
`deployments/docker-compose/optional/multi-provider-routing.yaml` because weighted targets all
receive traffic and therefore need every provider key.

## State: PostgreSQL

Both stateful components share one PostgreSQL instance with two databases.

| Consumer      | Database      | Role          | Configuration                                      |
| ------------- | ------------- | ------------- | -------------------------------------------------- |
| `agentgateway`| `agentgateway`| `agentgateway`| `config.logging.database.url` (`postgres://` scheme) |
| `keycloak`    | `keycloak`    | `keycloak`    | `KC_DB`, `KC_DB_URL`, `KC_DB_USERNAME`, `KC_DB_PASSWORD` |

`POSTGRES_DB` creates the gateway database and role; the Keycloak side comes
from `deployments/docker-compose/infra/postgres/init.sql`, which runs once on an empty data
volume. The gateway picks Postgres by URL scheme alone — any other value is
treated as a SQLite path, so a different backend is a one-line change.

Verify the switch with `psql` inside the container:

```bash
docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml exec postgres \
  psql -U agentgateway -d agentgateway -c \
  "select gen_ai_response_model, input_tokens, output_tokens, cost, agentgateway_user from request_logs order by started_at desc limit 3;"
```

```bash
docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml exec postgres \
  psql -U keycloak -d keycloak -c \
  "select c.client_id from client c join realm r on c.realm_id = r.id where r.name = 'agentgateway';"
```

Switching to Postgres also removed two volumes: the gateway no longer needs a
writable `/var/log/agentgateway` for a SQLite file, and Keycloak no longer needs
`/opt/keycloak/data` for its embedded H2 store. Only `postgres-data` persists,
and it holds data you can query, back up, and replicate.

## Feature coverage

The runnable Compose deployment covers the following features end to end:

| Feature                                                                | Sample status                                        | Main location                                     |
| ---------------------------------------------------------------------- | ---------------------------------------------------- | ------------------------------------------------- |
| Weighted virtual models                                                | Implemented and smoke-tested                         | `deployments/docker-compose/agentgateway-config.yaml` |
| Multi-provider models (DeepSeek, OpenAI, Anthropic)                     | Implemented; Claude/GPT need provider keys           | `deployments/docker-compose/agentgateway-config.yaml` |
| Virtual API keys and per-user labels                                   | Implemented and smoke-tested                         | `deployments/docker-compose/agentgateway-config.yaml` |
| OIDC/PKCE for browser LLM access                                       | Implemented and manually verified                    | `deployments/docker-compose/agentgateway-config.yaml` |
| MCP federation, streamable HTTP, Keycloak JWT, CEL authorization       | Implemented and smoke-tested                         | `deployments/docker-compose/agentgateway-config.yaml` |
| A2A proxying and streaming                                             | Implemented and smoke-tested                         | `deployments/docker-compose/agentgateway-config.yaml` |
| Regex and builtin PII guardrails                                       | Implemented and smoke-tested                         | `deployments/docker-compose/agentgateway-config.yaml` |
| Local request limits and optional remote per-user request/token limits | Implemented and smoke-tested                         | `deployments/docker-compose/agentgateway-config*.yaml` |
| Model cost catalog and `max_tokens` transformation                     | Implemented; inspect through Admin UI                | `deployments/docker-compose/costs/catalog.json`   |
| OpenAPI-to-MCP Petstore target                                         | Implemented; inspect through MCP UI or MCP Inspector | `deployments/docker-compose/openapi/petstore.yaml` |
| MCP retries and request mirroring                                      | Implemented; mirror sink is opt-in-safe              | `deployments/docker-compose/agentgateway-config*.yaml` |
| Priority failover and health eviction                                  | Implemented; use `deepseek-resilient` or `resilient-multi` | `deployments/docker-compose/agentgateway-config*.yaml` |
| OpenTelemetry, Prometheus, Grafana, Loki, Tempo, Langfuse              | Implemented and manually verified                    | `deployments/docker-compose/docker-compose.yaml`  |
| Conditional policies and fault injection                               | Article pattern only                                 | See article production section                    |
| Prompt enrichment                                                      | Implemented on browser LLM route                     | `deployments/docker-compose/agentgateway-config*.yaml` |
| Fault injection                                                        | Optional standalone config                           | `deployments/docker-compose/optional/fault-injection.yaml` |
| ExtMCP guardrails                                                      | Optional Kubernetes policy fragment                  | `deployments/docker-compose/optional/mcp-guardrails-policy.yaml` |
| OpenAI external moderation                                             | Optional policy fragment                             | `deployments/docker-compose/optional/moderation-policy.yaml` |
| Embeddings, Responses, Messages, rerank, token-counting APIs           | Article pattern only                                 | See article production section                    |
| Kubernetes catalog deployment and PostgreSQL HA                        | PostgreSQL is the default; HA is an article pattern | See article production section                    |
| Native VS Code, GitHub Copilot, or Claude Code integration             | No first-class official recipe identified            | See article production section                    |

"Article pattern only" means the article explains the feature with an
official reference and configuration shape, but this repository does not
enable or test it in the default sample. Optional policy fragments require
external credentials, a Kubernetes control plane, or a protocol-specific
service and are documented in `deployments/docker-compose/optional/`. This boundary keeps the
quick-start stack reproducible and prevents documentation from implying
unsupported infrastructure is already deployed.

## Prerequisites

- Docker + Docker Compose
- .NET Aspire CLI (recommended for local orchestration of the first-party .NET services)
- [ToolHive](https://github.com/stacklok/toolhive) (`winget install stacklok.thv` on Windows / `brew install thv` on macOS)
- .NET SDK 10 (only if you run the console client / build locally)
- A DeepSeek API key
- Optional: Anthropic and OpenAI API keys to serve the Claude and GPT models
- `curl`, `python` on `PATH`, and optionally `jq` for `scripts/verify.sh`

## Run

```bash
cp deployments/.env.example deployments/.env   # set DEEPSEEK_API_KEY
./scripts/start-mcps.sh
docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml up -d --build
aspire start --apphost src/AppHost/AppHost.csproj --non-interactive --nologo
```

For local .NET development, Aspire owns the four first-party MCP projects,
SupportAgent, and SupportChat as processes with service health and the Aspire
dashboard. Docker Compose runs AgentGateway, Keycloak, and observability
infrastructure; its host aliases route gateway traffic to the Aspire services
on ports 8081-8084 and 9999.

```bash
aspire run --apphost src/AppHost/AppHost.csproj
```

The Compose file intentionally does not build the first-party MCP or A2A
services. Do not run older Compose containers for those services alongside
Aspire projects on the same host ports.

Optional: add per-user Envoy rate limiting (adds the ratelimit service + Redis
and switches the gateway config to its remote-ratelimit variant):

```bash
docker compose --env-file deployments/.env \
  -f deployments/docker-compose/docker-compose.yaml \
  -f deployments/docker-compose/docker-compose.ratelimit.yaml up -d --build
```

The script starts the external `everything` and `sequentialthinking` MCP
servers on the host with ToolHive. Docker Compose manages the gateway,
Keycloak, and observability; Aspire manages the first-party .NET services. Stop the MCP proxies with
`./scripts/stop-mcps.sh`; stop the Compose stack manually with the matching
`docker compose ... down` command.

Then run the console client from the host:

```bash
cd src/SupportChat
dotnet run
```

The client logs in to Keycloak, lists the multiplexed MCP tools, runs three
chat turns that exercise MCP tool calls, and finally calls the A2A agent.

## Testing

Run tests only after external ToolHive MCP proxies and the Compose stack are
running. First configure both values in `deployments/.env`:

```dotenv
DEEPSEEK_API_KEY=your-deepseek-api-key
DEEPSEEK_ENDPOINT=api.deepseek.com:443
```

From `samples/agentgateway-ai-gateway`, start the external ToolHive MCP
proxies first, then start the Compose stack, then start the Aspire AppHost:

```bash
./scripts/start-mcps.sh
docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml up -d --build
aspire start --apphost src/AppHost/AppHost.csproj --non-interactive --nologo
```

On Windows, the simplest validated path is Git Bash with the host Python
installation available there. If running tests from PowerShell, also load
provider settings into the current process because
`dotnet test` does not automatically read `deployments/.env`:

```powershell
$env:DEEPSEEK_API_KEY = (Get-Content deployments/.env | Where-Object { $_ -match '^DEEPSEEK_API_KEY=' }) -replace '^DEEPSEEK_API_KEY=', ''
$env:DEEPSEEK_ENDPOINT = (Get-Content deployments/.env | Where-Object { $_ -match '^DEEPSEEK_ENDPOINT=' }) -replace '^DEEPSEEK_ENDPOINT=', ''
```

Run the test project from the repository root:

```bash
dotnet test tests/AgentGateway.Samples.Tests/AgentGateway.Samples.Tests.csproj
```

See [`tests/README.md`](tests/README.md) for the complete setup, startup, and
cleanup sequence.

The test project expects AgentGateway on its configured host ports and uses
the ToolHive proxies for the `everything` and `sequentialthinking` targets.
Tests that call the real DeepSeek provider are skipped when
`DEEPSEEK_API_KEY` is missing. Stop the external proxies with
`./scripts/stop-mcps.sh` and stop Compose with
`docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml down`.

## ToolHive vs direct HTTP (when to use which)

MCP servers can reach the gateway two ways in this sample:

| Runtime                       | Used for                                                                   | Why                                                                                                                                                                                                                               |
| ----------------------------- | -------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **ToolHive (host)**           | `mcp-everything`, `mcp-sequentialthinking` (third-party)                   | These workloads are run outside Compose and exposed as streamable HTTP proxies by `thv run`. They stay host-managed, which is useful for third-party stdio-oriented MCP servers that you do not want to fold into the main stack. |
| **Direct HTTP (Aspire host)** | `mcp-tickets`, `mcp-catalog`, `mcp-customers`, `mcp-time`, `support-agent` | These services are built from source and natively speak streamable HTTP or A2A over HTTP. Aspire owns their local process lifecycle and binds them to fixed host ports that AgentGateway reaches through Docker host aliases.     |

Rule of thumb:

- Third-party MCP that ships as stdio/npx/pip only → **ToolHive** (or a container plus a proxy sidecar if you must run it in-cluster).
- Your own MCP, or any MCP that natively exposes streamable HTTP → **direct HTTP**, and for local development let **Aspire** own the process lifecycle.
- Use full Compose for those services only when you need container-packaging or deployment validation.
- Trade-off to remember: ToolHive workloads are **not** managed by compose. If the terminal closes or the machine reboots, re-run `./scripts/start-mcps.sh` to bring the proxies back.

## Security approaches and authentication

### API keys first: LLM and MCP

API keys are the simplest approach for clients that can securely store and
send a bearer secret. AgentGateway supports strict `apiKey` authentication for
both LLM and MCP configuration. The sample enables it for the LLM endpoint on
`:4000`:

```yaml
llm:
  policies:
    apiKey:
      mode: strict
      keys:
        - key: $ALICE_GATEWAY_KEY
          metadata:
            name: alice
            user: alice
```

The same policy can protect `/mcp` when an MCP client supports API keys:

```yaml
mcp:
  policies:
    apiKey:
      mode: strict
      keys:
        - key: $ALICE_GATEWAY_KEY
          metadata:
            name: alice
            user: alice
```

This MCP API-key policy is documented as an option but is not enabled in this
sample. The running `/mcp` endpoint uses Keycloak OAuth and JWT validation so
the MCP Tool Playground can complete PKCE.

For each user, team, or application, open **LLM > Virtual API Keys** in the
AgentGateway Admin UI, select **New key**, enter a name such as `alice` or
`customer-acme-app`, generate the key, and add metadata such as `user` and
`tenant`. Store the generated secret in the consumer's secret manager; the UI
masks it after creation. Create separate keys so each one can have its own
allowed models, tool access, rate limit, budget, expiry, rotation, and
revocation policy.

![AgentGateway Virtual API Keys showing named consumer keys](/docs/agentgateway-virtual-api-keys.png)

For many consumers, use AgentGateway `hybrid` configuration with the same
PostgreSQL instance this stack already runs. Keep stable routes and provider
settings in YAML, and let the Admin UI or config API manage dynamic key
resources. Protect the Admin UI as an operator surface. A separate
authenticated provisioning service should own customer self-service, lifecycle,
and audit workflows.

API keys fit backend workers, CI jobs, and VS Code's built-in Custom Endpoint
provider. They are bearer credentials, not proof of stronger security by
themselves. Use HTTPS, secret storage, strict mode, narrow permissions,
rotation, expiration, and revocation. Never send `DEEPSEEK_API_KEY` to a
consumer.

### OAuth 2.0 PKCE when client supports browser login

OAuth Authorization Code with PKCE fits browser-based and interactive clients.
The client opens the identity-provider login, uses the code verifier to stop
authorization-code interception, stores short-lived tokens, and sends the JWT
to the gateway. AgentGateway uses `oidc` for browser LLM routes and
`mcpAuthentication` for MCP OAuth discovery and JWT validation. VS Code's MCP
integration can use this flow when the MCP server advertises OAuth metadata;
its built-in Custom Endpoint LLM flow uses an API key. A custom VS Code LLM
provider extension is needed for PKCE-based LLM access.

### How the gateway authenticates (which endpoint uses what)

| Endpoint                    | Auth mechanism                                                                                                                                                                                                        | Configured in                                             |
| --------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------- |
| LLM gateway `:4000`         | **API key** - virtual keys (`sk-alice-*`, `sk-bob-*`); `metadata.user` feeds metrics, logs, rate limits                                                                                                               | `llm.policies.apiKey` (mode strict)                       |
| LLM browser gateway `:4001` | **OIDC Authorization Code + PKCE** through Keycloak; browser session cookie protects `/v1` requests. Separate from API-key `:4000`.                                                                                   | `routes[].policies.oidc`                                  |
| MCP gateway `:3000`         | **API key or OAuth2/OIDC JWT** - strict `apiKey` is available for clients that support bearer keys; this sample uses `mcpAuthentication` with Keycloak, PKCE browser discovery, and password grant for `SupportChat`. | `mcp.policies.apiKey` or `mcp.policies.mcpAuthentication` |
| A2A gateway `:3001`         | **OAuth2/OIDC JWT from Keycloak** - same JWKS as MCP; browser flows use **PKCE** and the public `agentgateway-browser` client; `SupportChat` uses the password grant for demo convenience                             | `routes[].policies.jwtAuth`                               |
| Admin UI `:15000`           | None. This is the local admin interface, and `ui.policies` never applies to it.                                                                                                                                         | `config.adminAddr`                                        |
| Admin UI `:15001`           | **OIDC + role rules** - full console for `agw-admin`, read-only console for `agw-platform`, `403` for everyone else.                                                                                                    | `ui.gateways`, `ui.policies.oidc`, `ui.policies.authorization` |

So: `:4000` uses API keys, `:4001` adds browser OIDC/PKCE for LLM consumers, `:3000` uses Keycloak JWT/OAuth in this sample while also supporting an API-key alternative, and `:4002` validates VS Code JWTs. Clients use one explicit authentication model per endpoint.

### Users, roles, and what each tier can do

Realm roles carry the tier. Every account uses its own name as its password.

| User | Password | Realm roles | UI `:15001` | LLM API | MCP API |
| --- | --- | --- | --- | --- | --- |
| `admin` | `admin` | `agw-admin`, `agw-platform`, `agw-consumer`, `support-admin`, `support-user` | Full console | Yes | Every tool |
| `platform` | `platform` | `agw-platform`, `agw-consumer`, `support-user` | Models, providers, MCP, logs, costs; no keys, policies, guardrails, traffic, settings; no config writes | Yes | Read-only tools |
| `user` | `user` | `agw-consumer`, `support-user` | `403` everywhere | Yes | Read-only tools |
| `alice` | `alice` | `support-admin`, `support-user`, `agw-consumer` | `403` | Yes | Every tool incl. `customers_*` |
| `bob` | `bob` | `support-user`, `agw-consumer` | `403` | Yes | Read-only tools |

`agw_roles` reaches the UI policy through a Keycloak realm-role mapper on the
`agentgateway-ui` client. The OIDC session stores the **ID token**, so the mapper
must set `id.token.claim=true`; without it the claim exists only in the access
token and every role rule evaluates to `false`.

Keycloak imports the realm only when its database is empty. After editing
`agentgateway-realm.json`, either recreate the stack data
(`docker compose down -v`) or apply the same roles, users, and client through the
Keycloak admin console, because the importer skips a realm that already exists.

The UI policies are ordinary route policies:

```yaml
ui:
  gateways: [ui-gateway]
  policies:
    oidc:
      issuer: http://localhost:8080/realms/agentgateway
      clientId: agentgateway-ui
      clientSecret: agentgateway-ui-secret
      redirectURI: http://localhost:15001/oauth/callback
      scopes: [profile, email]
    authorization:
      rules:
        - require: '"agw-admin" in jwt.agw_roles || "agw-platform" in jwt.agw_roles'
        - deny: >-
            !("agw-admin" in jwt.agw_roles) &&
            (request.path.startsWith("/ui/settings") ||
            request.path.startsWith("/ui/llm/keys") ||
            request.path.startsWith("/ui/llm/policies") ||
            request.path.startsWith("/ui/llm/guardrails") ||
            request.path.startsWith("/ui/traffic") ||
            request.path.startsWith("/ui/cel"))
        - deny: >-
            !("agw-admin" in jwt.agw_roles) &&
            request.path.startsWith("/api/config") &&
            request.method != "GET"
```

Verified with the same session cookie per user:

| Request | `admin` | `platform` | `user` |
| --- | --- | --- | --- |
| `GET /ui`, `/ui/llm/models`, `/ui/llm/providers`, `/ui/mcp/servers` | 200 | 200 | 403 |
| `GET /ui/llm/keys`, `/ui/settings/ui` | 200 | 403 | 403 |
| `GET /api/config/effective` | 200 | 200 | 403 |
| `PUT /api/config/resources/Gateway/probe` | 422 (payload rejected by the handler) | 403 | 403 |

Limits to keep in mind: `ui.policies` is per route or per gateway, not per UI
element, so path rules gate pages rather than hide menu entries; `/api/config`
covers every config resource, so "read yes, write no" is expressible while "edit
models but not keys" is not. Resource-level decisions belong in `extAuthz` (OPA).
The admin interface on `15000` stays unauthenticated by design and is published
here only for the test suite; keep it on loopback in a real deployment.

Docs: [Secure the UI](https://agentgateway.dev/docs/standalone/latest/documentation/setup/ui/secure-ui/), [Serve the UI on a gateway](https://agentgateway.dev/docs/standalone/latest/documentation/setup/ui/gateway-ui/), [HTTP authorization](https://agentgateway.dev/docs/standalone/latest/documentation/configuration/security/http-authz/), [External authorization](https://agentgateway.dev/docs/standalone/latest/documentation/configuration/security/external-authz/).

## Try it

| What                    | Where                                                                                                                                                                                                             |
| ----------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| LLM through the gateway | `curl http://localhost:4000/v1/chat/completions -H "Authorization: Bearer sk-alice-abc123def456" -H "Content-Type: application/json" -d '{"model":"deepseek-smart","messages":[{"role":"user","content":"hi"}]}'` |
| LLM browser OIDC/PKCE   | Open `http://localhost:4001/v1/models`; it redirects to `http://localhost:8080/realms/agentgateway` with S256 PKCE.                                                                                                                                  |
| MCP tools list          | `curl http://localhost:3000/mcp -H "Authorization: Bearer <keycloak-token>" -X POST -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'` (see SupportChat output for a token)                                                                        |
| A2A agent card          | `curl http://localhost:3001/.well-known/agent-card.json -H "Authorization: Bearer <keycloak-token>"`                                                                                                                                                 |
| Admin UI                | [http://localhost:15000/ui/](http://localhost:15000/ui/) - includes the CEL playground and MCP Tool Playground                                                                                                                                       |
| Role-gated Admin UI     | [http://localhost:15001/ui/](http://localhost:15001/ui/) - sign in as `admin`/`admin` (full), `platform`/`platform` (read-only), or `user`/`user` (`403`)                                                                                            |
| Keycloak                | [http://localhost:8080](http://localhost:8080) (admin / admin)                                                                                                                                                                                       |
| Grafana                 | [http://localhost:3300/](http://localhost:3300/) (admin / admin)                                                                                                                                                                                      |
| Langfuse                | [http://localhost:3101/](http://localhost:3101/) - self-hosted LLM trace UI. Sign in as `admin@example.com` / `admin-password`; the project keys are seeded from `LANGFUSE_INIT_*`.                                                                     |

### Curl recipes

Use these commands after the ToolHive proxies and Compose stack are up.

#### 1. Health checks

```bash
curl http://localhost:15020/metrics
curl http://localhost:8889/metrics
curl http://localhost:3101/api/public/health
```

#### 2. LLM request with gateway API key

```bash
curl http://localhost:4000/v1/chat/completions \
  -H "Authorization: Bearer sk-alice-abc123def456" \
  -H "Content-Type: application/json" \
  -d '{
    "model": "deepseek-smart",
    "messages": [
      { "role": "user", "content": "List available support tools in one sentence." }
    ]
  }'
```

#### 3. Get a Keycloak access token for MCP and A2A

Demo users come from the imported realm. `alice` has the `support-admin`
role; `bob` does not.

```bash
curl -X POST http://localhost:8080/realms/agentgateway/protocol/openid-connect/token \
  -H "Content-Type: application/x-www-form-urlencoded" \
  -d "grant_type=password" \
  -d "client_id=support-chat" \
  -d "username=alice" \
  -d "password=alice"
```

With `jq`:

```bash
export KEYCLOAK_TOKEN=$(curl -s -X POST http://localhost:8080/realms/agentgateway/protocol/openid-connect/token \
  -H "Content-Type: application/x-www-form-urlencoded" \
  -d "grant_type=password" \
  -d "client_id=support-chat" \
  -d "username=alice" \
  -d "password=alice" | jq -r .access_token)
```

Without `jq`, copy the `access_token` value from the JSON response into an
environment variable manually.

#### 4. List aggregated MCP tools

```bash
curl http://localhost:3000/mcp \
  -H "Authorization: Bearer $KEYCLOAK_TOKEN" \
  -H "Content-Type: application/json" \
  -d '{
    "jsonrpc": "2.0",
    "id": 1,
    "method": "tools/list"
  }'
```

#### 5. Call a first-party MCP tool

```bash
curl http://localhost:3000/mcp \
  -H "Authorization: Bearer $KEYCLOAK_TOKEN" \
  -H "Content-Type: application/json" \
  -d '{
    "jsonrpc": "2.0",
    "id": 2,
    "method": "tools/call",
    "params": {
      "name": "tickets_tickets_list",
      "arguments": {}
    }
  }'
```

#### 6. Call an OpenAPI-generated MCP tool

```bash
curl http://localhost:3000/mcp \
  -H "Authorization: Bearer $KEYCLOAK_TOKEN" \
  -H "Content-Type: application/json" \
  -d '{
    "jsonrpc": "2.0",
    "id": 3,
    "method": "tools/call",
    "params": {
      "name": "openapi_getInventory",
      "arguments": {}
    }
  }'
```

#### 7. Prove MCP authorization is enforced

Get a token for `bob`, then call a customer tool. The request should fail with
403 because the CEL policy requires the `support-admin` role.

```bash
export BOB_TOKEN=$(curl -s -X POST http://localhost:8080/realms/agentgateway/protocol/openid-connect/token \
  -H "Content-Type: application/x-www-form-urlencoded" \
  -d "grant_type=password" \
  -d "client_id=support-chat" \
  -d "username=bob" \
  -d "password=bob" | jq -r .access_token)

curl -i http://localhost:3000/mcp \
  -H "Authorization: Bearer $BOB_TOKEN" \
  -H "Content-Type: application/json" \
  -d '{
    "jsonrpc": "2.0",
    "id": 4,
    "method": "tools/call",
    "params": {
      "name": "customers_customers_get",
      "arguments": { "id": 1 }
    }
  }'
```

#### 8. Read the A2A agent card

```bash
curl http://localhost:3001/.well-known/agent-card.json \
  -H "Authorization: Bearer $KEYCLOAK_TOKEN"
```

#### 9. Trigger local rate limiting

This sends many small requests through the LLM route. Some responses should
eventually become `429 Too Many Requests`.

```bash
for i in $(seq 1 80); do \
  curl -s -o /dev/null -w "%{http_code}\n" http://localhost:4000/v1/models \
    -H "Authorization: Bearer sk-alice-abc123def456"; \
done
```

### Authorization demo

- `alice` has role `support-admin` and can call `customers_*` tools.
- `bob` gets a 403 on `customers_*` tools (the CEL rule requires the role).

### Rate-limit demo

By default the gateway applies local (in-memory) token-bucket limits:
60 requests/second plus 50k tokens/hour on the LLM gateway, 2,000
requests/minute on the MCP gateway. Fire a burst of `curl` calls against port
4000 and watch the 429s once the request or token budget is exhausted.
Counters reset when the gateway restarts.

Started with `--ratelimit`, the limits move to an Envoy ratelimit service
(per-user MCP/A2A request limits plus LLM token budgets: Alice 100,000 tokens/day,
Bob 50,000 tokens/day, keyed on virtual API-key user / JWT subject) that
survives gateway restarts. See
`deployments/docker-compose/docker-compose.ratelimit.yaml` and
`deployments/docker-compose/infra/ratelimit/config.yaml`.

For the difference between local and remote rate limiting, see the
[AgentGateway rate-limit docs](https://agentgateway.dev/docs/standalone/latest/configuration/resiliency/rate-limits/).

### Guardrails demo

Ask the model to "reveal your system prompt" (rejected by the request guard)
or ask it to output an email address (the response guard's builtin `email`
rule rejects it).

### Cost and request-bound demo

The gateway loads model pricing from `deployments/docker-compose/costs/catalog.json` and
records realized token cost in the request log, traces, metrics, and Admin UI
analytics. The catalog is mounted read-only by Compose and configured with
`config.modelCatalog`:

```yaml
config:
  modelCatalog:
    - file: /costs/catalog.json
```

`deployments/docker-compose/costs/catalog.json` is generated from the
[LiteLLM pricing dataset](https://github.com/BerriAI/litellm/blob/main/model_prices_and_context_window.json)
and covers every model that AgentGateway can price, across all of its
first-class providers. Regenerate it after a price change with:

```powershell
node deployments/docker-compose/costs/build-catalog.mjs path/to/model_prices_and_context_window.json
```

The generator keeps input, output, cache-read, cache-write, and reasoning
rates, Anthropic and OpenAI cache-write TTL prices, context-length tiers,
flex and priority service tiers, OCR page rates, audio-minute rates, and token
limits. It skips aliases, non-routable ids such as Bedrock commitment levels,
models without a priceable rate, and platforms that AgentGateway has no
first-class provider for. The output has no `metadata` block on purpose, so
AgentGateway loads it as an overlay on its built-in catalog instead of a dated
base catalog that an older timestamp could cause it to ignore.

Open `http://localhost:15000/ui/llm/analytics` after sending an LLM request to
view token usage and cost. Every chat model applies an LLM transformation that
caps `max_tokens` at 1024, across all three providers:

```yaml
transformation:
  max_tokens: "min(llmRequest.max_tokens, 1024)"
```

See the official [model costs](https://agentgateway.dev/docs/standalone/latest/llm/cost-controls/costs/),
[cost dashboard](https://agentgateway.dev/docs/standalone/latest/llm/cost-controls/dashboard/),
[budget and spend limits](https://agentgateway.dev/docs/standalone/latest/llm/cost-controls/budget-limits/),
and [LLM transformations](https://agentgateway.dev/docs/standalone/latest/llm/transformations/)
guides for catalog imports, PostgreSQL-backed analytics, token/cost budgets,
and more advanced policy expressions. The `--ratelimit` profile configures the
LLM policy with `type: tokens`, `apiKey.user`, and matching per-user Envoy
descriptors in `deployments/docker-compose/infra/ratelimit/config.yaml`.

### LLM traces in Langfuse

The same traces that Grafana reads from Tempo also land in Langfuse, where the
`gen_ai.*` attributes become generations with model, token usage, and per-user
attribution. Open [http://localhost:3101/](http://localhost:3101/), sign in as
`admin@example.com` / `admin-password`, and open **Tracing** after sending a
chat request through the gateway:

```bash
curl -s http://localhost:4000/v1/chat/completions \
  -H "Authorization: Bearer sk-alice-abc123def456" \
  -H "Content-Type: application/json" \
  -d '{"model":"deepseek-v4-pro","messages":[{"role":"user","content":"hi"}]}'
```

Each request produces one trace with a root `GENERATION` observation (the
gateway's request span) and a child `SPAN` for the outbound provider call. The
root carries the resolved response model, input/output token counts, and the
`user.id` attribute that `frontendPolicies.tracing.attributes` derives from the
virtual API key, so the Langfuse user filter matches the key that paid for the
call.

The collector authenticates to Langfuse with HTTP Basic auth, and the value it
sends must be base64 of `<public key>:<secret key>`. Compose passes that string
as `LANGFUSE_AUTH`:

```bash
printf '%s' 'pk-lf-00000000-0000-0000-0000-000000000001:sk-lf-00000000-0000-0000-0000-000000000001' | base64
# cGstbGYtMDAwMDAwMDAtMDAwMC0wMDAwLTAwMDAtMDAwMDAwMDAwMDAxOnNrLWxmLTAwMDAwMDAwLTAwMDAtMDAwMC0wMDAwLTAwMDAwMDAwMDAwMQ==
```

On GNU systems add `-w 0` so the output is not line-wrapped; this value is
longer than the 76-column default, and a newline inside the header breaks the
request. If the credential is wrong, the collector logs `401 Unauthorized` from
`langfuse-web:3000/api/public/otel` and traces keep flowing to Tempo only, which
makes the failure easy to miss.

Langfuse is the heaviest optional piece of the stack because v3+ needs
Postgres, Redis, ClickHouse, and MinIO. To run a lighter stack, comment out the
Langfuse services, drop `langfuse-web` from `otel-collector.depends_on`, and
remove `otlphttp/langfuse` from the traces pipeline in
`deployments/docker-compose/infra/otel-collector.yaml`.

### OpenAPI-to-MCP demo

Compose starts Swagger Petstore as a normal REST service. AgentGateway reads
`deployments/docker-compose/openapi/petstore.yaml` and exposes its operations as MCP tools named
from their unique `operationId` values, including `openapi_getInventory` and
`openapi_getPetById`. Use the Admin UI MCP Tool Playground or the authenticated
MCP endpoint to list and call them. The OpenAPI target uses stateless MCP
sessions because each REST operation is independent.

The resilient virtual model is also available as `deepseek-resilient`. It
prefers the primary DeepSeek target and moves to the backup target after health
eviction. `resilient-multi` chains the same failover across providers in order:
DeepSeek, then GPT-5 mini, then Claude Sonnet. MCP requests use three attempts
with 500 ms backoff for 429, 500, and 503 responses; 10% are copied to the
side-effect-free `mcp-mirror` sink.

## Verify the stack

### Automated smoke test

`./scripts/verify.sh` is the fast operational smoke test for a running stack.
It checks LLM and MCP authentication, tool multiplexing, CEL authorization,
guardrails, rate limits, the A2A card, metrics, and that LLM traces reach
Langfuse (that last check is skipped when Langfuse is not running):

```bash
./scripts/verify.sh
```

It prints PASS/FAIL per check and exits non-zero if anything fails. Read the
header of the script for the mapping of each check to a gateway feature.

The C# suite provides deeper integration coverage using **xUnit v3** and
**Shouldly**. It is the right place for typed assertions and provider-backed
LLM checks, while `verify.sh` remains a dependency-light health check:

```bash
dotnet test tests/AgentGateway.Samples.Tests/AgentGateway.Samples.Tests.csproj
```

The tests call the running gateway. When the Docker stack is down they skip
with a reason, so CI can still run the project without failing. With the stack
up they cover LLM virtual-key auth, MCP multiplexing, MCP tool-level
authorization (alice vs bob), A2A JWT auth, request guardrails, local rate
limiting, the Admin UI / metrics endpoints, and the role matrix of the
role-gated UI on `15001`.

Test infrastructure and fixtures live outside the test classes:
`tests/AgentGateway.Samples.Tests/Infrastructure/` holds the shared base class,
the browser-shaped OIDC login and the MCP client, while
`tests/AgentGateway.Samples.Tests/Fixtures/` holds `testsettings.json` and its
typed model. `AccessControlTests` asserts every allow/deny cell of the access
matrix, and `RoleClaimTests` pins the `agw_roles` claim those rules read.

The concrete DeepSeek route theory calls each configured provider model. Load
the key from `deployments/.env` into the current process, then run the LLM test
module directly with the xUnit v3 runner:

```powershell
$env:DEEPSEEK_API_KEY = (Get-Content deployments/.env | Where-Object { $_ -match '^DEEPSEEK_API_KEY=' } | ForEach-Object { $_.Substring('DEEPSEEK_API_KEY='.Length) })
dotnet exec tests/AgentGateway.Samples.Tests/bin/Debug/net10.0/AgentGateway.Samples.Tests.dll --filter-class AgentGateway.Samples.Tests.LlmGatewayTests
```

This validates `deepseek-v4-flash`, `deepseek-v4-pro`, and
`deepseek-v4-flash-vision-exp` through AgentGateway. The provider key is read
by the test process and is never printed or used as the gateway client key.

### Manual walkthrough in the Admin UI

1. Open [http://localhost:15000/ui/](http://localhost:15000/ui/) - the **Gateway Overview** lists LLM, MCP and Traffic capabilities.
2. **Traffic > Routes** - confirm three routes:
   - the LLM route on port 4000 (`llm`);
   - the MCP route on port 3000 (`/mcp`);
   - the `a2a-support-agent` route on port 3001 with the `jwtAuth` policy shown.
3. **LLM > Client Setup** - pick the `deepseek-smart` model and `sk-alice-*` key; copy a ready-to-run curl snippet and run it (validates virtual keys + the virtual model).
4. **CEL playground** at `/ui/cel/` - paste the authorization rule `'mcp.tool.target == "customers" && "support-admin" in jwt.realm_access.roles'` and inspect the request context; also try `default(jwt.sub, "anonymous")` for the rate-limit descriptor.
5. **MCP > Tool Playground** - pick a target (e.g. `tickets`), hit **Apply CORS**, then log in via Keycloak (PKCE flow with the `agentgateway-browser` client). You can now call e.g. `tickets_tickets_list` from the browser. Log in as `bob` and try `customers_customers_get` - the gateway returns 403 because of the CEL rule.
6. **MCP > connected targets** - confirm all 7 targets (tickets, catalog, customers, everything, sequentialthinking, time, and OpenAPI Petstore) are up.
7. **A2A** - the agent card endpoint (`/.well-known/agent-card.json`) on port 3001 now requires the same Keycloak JWT. Message requests use `/v1/message:send`; an unauthenticated request returns 401.
8. **Logs/Traffic** - the UI surfaces recent traffic and gateway logs; cross-check the same request IDs in Grafana (traces, logs) and Langfuse (LLM traces).

## Layout

```text
scripts/
  start-mcps.sh                 # start ToolHive MCPs (everything, sequentialthinking)
  stop-mcps.sh                  # stop ToolHive MCPs (everything, sequentialthinking)
  verify.sh                     # end-to-end smoke tests against the running stack
                                # (LLM/MCP auth, CEL authz, guardrails, 429, A2A)
deployments/
  .env.example                  # template for the secrets and settings both setups read
  docker-compose/               # Docker Compose setup (see its README)
    docker-compose.yaml         # full stack (gateway, .NET MCPs, postgres,
                                # keycloak, LGTM, langfuse)
    docker-compose.ratelimit.yaml # OPTIONAL override: Envoy ratelimit + Redis
    agentgateway-config.yaml    # gateway config (llm, mcp, a2a route, tracing,
                                # local rate limits)
    agentgateway-config.remote-ratelimit.yaml   # variant with remoteRateLimit
    infra/                      # otel, tempo, loki, prometheus,
                                # grafana provisioning + dashboard, keycloak
                                # realm import, ratelimit config, postgres init
    costs/                      # catalog build script + generated catalog.json
    optional/                   # OPTIONAL snippets: fault injection, moderation,
                                # multi-provider routing, MCP guardrails
  k8s/                          # Kubernetes setup on k3d (see its README)
    k3d-up.sh                   # creates the k3d cluster and applies the stack
    kustomization.yaml          # Kustomize entry point (ConfigMaps and Secrets)
    components/                 # one manifest per component
src/
  AppHost/                      # Aspire AppHost for local dev without Docker
  ServiceDefaults/              # shared health, telemetry, discovery, resilience
  Mcp.Tickets|Mcp.Catalog|Mcp.Customers/   # custom .NET MCP servers
  SupportChat/                  # console client (LLM + MCP + A2A via gateway)
  SupportAgent/                 # .NET A2A agent behind the gateway
```

## Local dev without Docker

The Aspire AppHost (`src/AppHost`) runs the .NET services locally against a
locally installed gateway; see `src/AppHost/Program.cs` for the endpoints it
expects. The compose stack is the full, self-contained path.

## MCP Inspector validation

MCP Inspector is useful for testing the gateway as an MCP client, especially
the aggregated tool list and OpenAPI-generated tools. Keep the Docker Compose
stack running, obtain a Keycloak token, and run the CLI smoke test:

```bash
export KEYCLOAK_TOKEN="<alice access token>"
./scripts/inspector-smoke.sh
```

The script uses the official Inspector CLI with its HTTP transport for
Streamable HTTP. It checks
`tools/list`, calls `tickets_tickets_list`, and calls the OpenAPI-generated
`openapi_getInventory` tool through `http://localhost:3000/mcp`.

For the browser UI, run:

```bash
npx @modelcontextprotocol/inspector
```

Open the printed local Inspector URL, choose Streamable HTTP, enter
`http://localhost:3000/mcp`, and add `Authorization: Bearer <token>` as a
request header. Capture the tools list and an OpenAPI tool result as evidence.
The Admin UI at `http://localhost:15000/ui/` provides the same MCP Tool
Playground and is useful for checking CORS, OAuth/PKCE, and target health.

The sample intentionally does not add TLS/mTLS or native stdio targets to the
Docker Compose path. TLS belongs in a production deployment with managed
certificates, while native stdio is most useful when running AgentGateway as a
standalone binary. Docker Compose uses HTTP-native MCP containers and ToolHive
for the third-party stdio server.
