# Kubernetes deployment (k3d)

This folder holds the Kubernetes version of the AgentGateway sample. It mirrors the services in [../docker-compose/](../docker-compose/), with one manifest per component. The configuration comes from the same files that Compose uses, so the two setups stay in sync. [k3d-up.sh](./k3d-up.sh) creates a local k3d cluster, loads the images, and applies everything with Kustomize.

## Layout

```text
k8s/
  k3d-up.sh               # bootstrap script: up | down
  kustomization.yaml      # base: resources, generated ConfigMaps and Secrets, image pull patch
  namespace.yaml          # namespace "agentgateway"
  components/             # one manifest per component (Deployment/StatefulSet + Service + PVC)
    agentgateway.yaml
    keycloak.yaml
    langfuse-web.yaml
    ...                   # 27 workloads in total, including Jobs and DaemonSets
  .generated/             # gitignored: gateway.env (secrets) and rendered stack.yaml
```

ConfigMaps are generated from the Compose files, not copied:

- `configMapGenerator` reads `agentgateway-config.yaml`, the OTel collector config, the Keycloak realm, Grafana provisioning and dashboards, Prometheus, Loki, Tempo, the Postgres init SQL, and the model cost catalog from `../docker-compose/`.
- `secretGenerator` reads `.generated/gateway.env`. The script writes that file from `deployments/.env`. It holds `DEEPSEEK_API_KEY`, `ANTHROPIC_API_KEY`, and `OPENAI_API_KEY`, and it is gitignored. The Anthropic and OpenAI keys are always written, even when empty, because the gateway config references both.

Because the ConfigMap and Secret names carry content hashes, a change to a config file or to `.env` rolls the affected pods on the next apply.

## Prerequisites

- Docker
- [k3d](https://k3d.io/) v5 or later
- kubectl (the script uses the Kustomize built into kubectl, so a standalone `kustomize` is not needed)
- Git Bash on Windows, or any POSIX shell on Linux and macOS
- `deployments/.env`, copied from `deployments/.env.example` with `DEEPSEEK_API_KEY` set

## Start the cluster

From the sample root (`samples/agentgateway-ai-gateway`):

```bash
./deployments/k8s/k3d-up.sh up
```

The script runs these steps in order:

1. **load_env and write_gateway_env**: read `deployments/.env` and write `.generated/gateway.env`.
2. **ensure_cluster**: create the k3d cluster `agentgateway` with one server node and no agents. It maps the host ports to NodePorts (see below). If the cluster already exists, the script reuses it.
3. **render_stack**: render the Kustomize base to `.generated/stack.yaml`. The script uses `--load-restrictor LoadRestrictionsNone`, because the ConfigMap sources live in `../docker-compose/`, outside this folder.
4. **build_local_images**: build the five .NET images (`agentgateway/<name>:local`) that the sample uses.
5. **import_images**: pull the public images on the host, with retries, and import everything into the cluster with `k3d image import`. The k3d node often cannot reach Docker Hub or quay.io, so this step is slow on the first run, about 10 minutes.
6. **apply_stack**: delete the two one-shot Jobs (`grafana-dashboard-importer`, `minio-init`), because Jobs are immutable, and then run `kubectl apply --server-side` on the rendered stack.
7. **wait_for_stack**: wait for the Deployments (up to 900 s), DaemonSets (300 s), and Jobs (600 s).
8. **print_urls**: print the endpoints.

Run `up` again at any time. It is safe to re-apply.

## Endpoints

The NodePorts are mapped to host ports by k3d, so the URLs match the Compose setup:

| Service           | URL                       | Notes                                  |
|-------------------|---------------------------|----------------------------------------|
| Gateway LLM       | http://localhost:4000     | OpenAI-compatible API                   |
| Gateway MCP       | http://localhost:3000     | Federated MCP targets                   |
| Gateway A2A       | http://localhost:3001     | Agent card and Keycloak JWT             |
| Gateway admin UI  | http://localhost:15000    | Routes, policies, playground            |
| Keycloak          | http://localhost:8080     | `admin` / `admin`                       |
| Grafana           | http://localhost:3300     | `admin` / `admin`                       |
| Langfuse          | http://localhost:3101     | LLM traces                              |

The port map in `k3d-up.sh` (`PORT_MAPS`) must match the NodePort values in `components/*.yaml`. Change them together.

## Check the stack

```bash
kubectl --context k3d-agentgateway -n agentgateway get pods
kubectl --context k3d-agentgateway -n agentgateway logs deploy/agentgateway --tail=50
```

Every pod should be `Running`, or `Completed` for the Jobs.

## Stop the cluster

```bash
./deployments/k8s/k3d-up.sh down
```

This deletes the whole cluster, including all data in the pods.

## Caveats

- **Langfuse data is ephemeral.** `langfuse-db` has no volume, so restarting that pod resets the Langfuse data. The Compose setup has the same limitation for its Langfuse database.
- **Langfuse web uses `strategy: Recreate`.** Two ReplicaSets running Prisma migrations at once fail with P3009, a failed migration, so the old pod must stop before the new one starts.
- **The optional ratelimit overlay is not included.** `docker-compose.ratelimit.yaml` has no Kubernetes equivalent in this sample.
- **The gateway admin UI cannot persist policy edits.** The config is a read-only ConfigMap.
- **cAdvisor and node-exporter are best-effort on k3d.** cAdvisor runs privileged, and both depend on host paths that k3d does not fully expose.
- **The log pipeline reads `/var/log/pods`.** The Compose setup reads `/var/lib/docker/containers`. The collector config has both receivers, and the one that does not match the runtime does nothing. The collector runs as root so it can read the log directories.
- **Images are not pinned.** Public images use `:latest`, and the `IfNotPresent` pull policy keeps the images that the script imported.
- **All credentials are demo values.** Do not reuse them outside a local sandbox.
- **Not every path has been verified on k3d.** Supergateway in-cluster, the Keycloak issuer behind NodePort 30080, and running the gateway with a read-only root filesystem have not been confirmed.
