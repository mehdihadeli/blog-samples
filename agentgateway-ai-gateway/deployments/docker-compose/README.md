# Docker Compose deployment

This folder holds the Docker Compose setup for the AgentGateway sample: the gateway, the .NET MCP servers, the A2A support agent, Keycloak, Postgres, the LGTM observability stack, and Langfuse. The Kubernetes setup in [../k8s/](../k8s/) mirrors these services.

## Layout

```text
docker-compose/
  docker-compose.yaml                         # full stack (source of truth for services)
  docker-compose.ratelimit.yaml               # OPTIONAL override: Envoy ratelimit + Redis
  agentgateway-config.yaml                    # gateway config (llm, mcp, a2a, tracing, local limits)
  agentgateway-config.remote-ratelimit.yaml   # variant that uses remoteRateLimit
  infra/                                      # otel, tempo, loki, prometheus, grafana, keycloak,
                                              # postgres init, ratelimit config
  costs/                                      # model cost catalog and its build script
  openapi/                                    # Petstore OpenAPI spec exposed as MCP tools
  optional/                                   # OPTIONAL snippets (fault injection, moderation,
                                              # multi-provider routing, MCP guardrails)
```

The secrets file `deployments/.env` stays one level up, in [../](../). Copy `deployments/.env.example` to create it.

## Prerequisites

- Docker with Compose v2
- A DeepSeek API key (`DEEPSEEK_API_KEY`)
- ToolHive, for the two host-run MCP servers (see below)

## Environment file

Compose reads `.env` only from the directory of the compose file. This file lives in `deployments/docker-compose/`, but the secrets are in `deployments/.env`, so **every compose command must pass `--env-file deployments/.env`**. Run the commands from the sample root (`samples/agentgateway-ai-gateway`):

```bash
cp deployments/.env.example deployments/.env   # then set DEEPSEEK_API_KEY
```

Validate the file without starting anything:

```bash
docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml config --quiet
```

## Start the stack

Start the two host-run MCP servers first. They are ToolHive containers that publish ports 19101 and 19103:

```bash
./scripts/start-mcps.sh
```

Then start the stack:

```bash
docker compose --env-file deployments/.env -f deployments/docker-compose/docker-compose.yaml up -d --build
```

To add the optional remote rate limiter (Envoy ratelimit + Redis), add the overlay file:

```bash
docker compose --env-file deployments/.env \
  -f deployments/docker-compose/docker-compose.yaml \
  -f deployments/docker-compose/docker-compose.ratelimit.yaml up -d --build
```

Stop the stack with the same `-f` flags and `down`. Add `-v` to delete the named volumes, which resets Postgres, Keycloak state, and Langfuse data. Compose does not stop the ToolHive proxies, so run `./scripts/stop-mcps.sh` when you are done.

## Endpoints

| Service                | URL                              | Notes                                          |
|------------------------|----------------------------------|------------------------------------------------|
| Gateway LLM            | http://localhost:4000            | OpenAI-compatible API (virtual keys)            |
| Gateway MCP            | http://localhost:3000/mcp        | Federated MCP targets                           |
| Gateway A2A            | http://localhost:3001            | `/.well-known/agent-card.json`, Keycloak JWT     |
| Gateway admin UI       | http://localhost:15000           | Routes, policies, playground                    |
| Keycloak               | http://localhost:8080            | `admin` / `admin`, realm imported at start      |
| Grafana                | http://localhost:3300            | `admin` / `admin`, AgentGateway dashboard       |
| Langfuse               | http://localhost:3101            | LLM traces                                      |
| Petstore (OpenAPI)     | (internal, via gateway MCP)      | Exposed as MCP tools                            |

## Host-run MCP servers

`everything` and `sequentialthinking` run as ToolHive containers on the host, not inside Compose. The gateway reaches them through `host-gateway` (an `extra_hosts` entry in `docker-compose.yaml`), so the Compose file works on Linux, macOS, and Windows without a shared Docker network. [start-mcps.sh](../../scripts/start-mcps.sh) starts them. The `everything` proxy uses the official `docker.io/mcp/everything` image.

## Aspire-run services

Compose does not run the first-party MCP servers (`tickets`, `catalog`, `customers`, `time`) or `support-agent`. The Aspire AppHost runs them on host ports 8081-8084 and 9999, and the gateway reaches them through the same `extra_hosts` aliases. Start the AppHost before you test MCP traffic:

```bash
aspire start --apphost src/AppHost/AppHost.csproj --non-interactive --nologo
```

Without the AppHost, the gateway's `/mcp` route returns HTTP 500 on `tools/list`, because it cannot reach every federated target. The LLM, admin UI, Keycloak, and observability services work without it.

## Logs

The gateway sends one OTLP LogRecord per request to the collector on `otel-collector:4317`. The collector's `transform/logs` processor rewrites each empty body into a line such as `GET /ui/login 200`, and `otlphttp/loki` forwards it to Loki. Method, path, and status stay as structured metadata. The collector no longer reads Docker log files, so logs from other containers are not shipped to Loki.

## Caveats

- All credentials are demo values. Do not reuse them outside a local sandbox.
- `postgres` init SQL hardcodes the Keycloak role password (`keycloak`), so keep `KEYCLOAK_DB_PASSWORD` at that value.
- Admin UI policy edits are not saved to the gateway config file, since the config is mounted read-only.
- The `optional/` snippets are not loaded by default. Copy their entries into `agentgateway-config.yaml` when you want them.
- Images use `:latest` tags, so behaviour can change when the upstream images are updated.
