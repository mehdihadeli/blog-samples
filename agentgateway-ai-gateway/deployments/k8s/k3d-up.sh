#!/usr/bin/env bash
# Creates a k3d cluster, builds the local .NET images, and applies the Kustomize stack.
#
# Usage:
#   deployments/k8s/k3d-up.sh          create or update the cluster
#   deployments/k8s/k3d-up.sh down     delete the cluster
set -euo pipefail

CLUSTER_NAME="${CLUSTER_NAME:-agentgateway}"
NAMESPACE="agentgateway"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
SAMPLE_DIR="$(cd "$DEPLOY_DIR/.." && pwd)"
ENV_FILE="$DEPLOY_DIR/.env"
GENERATED_DIR="$SCRIPT_DIR/.generated"
GATEWAY_ENV="$GENERATED_DIR/gateway.env"
STACK_FILE="$GENERATED_DIR/stack.yaml"

# Host port -> NodePort. Must match the NodePort values in components/*.yaml.
PORT_MAPS=(
  "3000:30000" "3001:30001" "4000:30400" "4001:30401" "4002:30402"
  "15000:30500" "15001:30501" "15020:30520"
  "8080:30080" "3300:30300" "3101:30101"
)

log() { printf '\n==> %s\n' "$*"; }
die() { printf 'error: %s\n' "$*" >&2; exit 1; }

require() {
  command -v "$1" >/dev/null 2>&1 || die "'$1' is required but not installed"
}

teardown() {
  require k3d
  log "Deleting k3d cluster '$CLUSTER_NAME'"
  k3d cluster delete "$CLUSTER_NAME"
}

load_env() {
  [[ -f "$ENV_FILE" ]] || die "$ENV_FILE not found. Copy deployments/.env.example to deployments/.env and set DEEPSEEK_API_KEY."
  set -a
  # shellcheck disable=SC1090
  source "$ENV_FILE"
  set +a
  [[ -n "${DEEPSEEK_API_KEY:-}" ]] || die "DEEPSEEK_API_KEY is empty in $ENV_FILE"
}

# Secrets from .env are written to a gitignored file that Kustomize reads through secretGenerator.
write_gateway_env() {
  log "Generating $GATEWAY_ENV from deployments/.env"
  mkdir -p "$GENERATED_DIR"
  {
    echo "DEEPSEEK_API_KEY=${DEEPSEEK_API_KEY}"
    echo "DEEPSEEK_ENDPOINT=${DEEPSEEK_ENDPOINT:-api.deepseek.com:443}"
    echo "OIDC_COOKIE_SECRET=${OIDC_COOKIE_SECRET:-0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef}"
    echo "ANTHROPIC_API_KEY=${ANTHROPIC_API_KEY:-}"
    echo "OPENAI_API_KEY=${OPENAI_API_KEY:-}"
  } > "$GATEWAY_ENV"
}

ensure_cluster() {
  if k3d cluster list "$CLUSTER_NAME" >/dev/null 2>&1; then
    log "Cluster '$CLUSTER_NAME' already exists, reusing it"
    return
  fi

  log "Creating k3d cluster '$CLUSTER_NAME'"
  local args=(cluster create "$CLUSTER_NAME" --agents 0 --wait)
  for map in "${PORT_MAPS[@]}"; do
    args+=(-p "${map%%:*}:${map##*:}@loadbalancer")
  done
  k3d "${args[@]}"
}

render_stack() {
  log "Rendering Kustomize stack to $STACK_FILE"
  kubectl kustomize --load-restrictor LoadRestrictionsNone "$SCRIPT_DIR" > "$STACK_FILE"
}

build_local_images() {
  log "Building local .NET images"
  local images=(
    "mcp-tickets:src/Mcp.Tickets"
    "mcp-catalog:src/Mcp.Catalog"
    "mcp-customers:src/Mcp.Customers"
    "mcp-time:src/Mcp.Time"
    "support-agent:src/SupportAgent"
  )
  for entry in "${images[@]}"; do
    local name="${entry%%:*}"
    local project="${entry#*:}"
    docker build -f "$SAMPLE_DIR/$project/Dockerfile" -t "agentgateway/$name:local" "$SAMPLE_DIR/src"
  done
}

# Pulls an image on the host only when it is missing. Retries absorb transient registry errors.
ensure_host_image() {
  local image="$1" attempt
  docker image inspect "$image" >/dev/null 2>&1 && return 0
  for attempt in 1 2 3; do
    docker pull "$image" && return 0
    sleep 5
  done
  die "could not pull $image"
}

# Every image in the render is imported from the host, so the node never pulls on its own.
import_images() {
  log "Preparing images on the host and importing them into k3d"
  local images=()
  local image
  while read -r image; do
    [[ "$image" == *:local ]] && continue
    ensure_host_image "$image"
    images+=("$image")
  done < <(awk '/^[[:space:]]*image:/ { print $2 }' "$STACK_FILE" | sort -u)
  images+=(agentgateway/mcp-tickets:local agentgateway/mcp-catalog:local agentgateway/mcp-customers:local agentgateway/mcp-time:local agentgateway/support-agent:local)

  k3d image import "${images[@]}" -c "$CLUSTER_NAME"
}

apply_stack() {
  # Jobs are immutable, and their env references hashed Secret names.
  # Deleting them first lets the apply create them again.
  log "Removing completed Jobs so they can run again"
  kubectl -n "$NAMESPACE" delete job grafana-dashboard-importer minio-init --ignore-not-found --wait=true

  log "Applying manifests (server-side apply)"
  kubectl apply --server-side --force-conflicts -f "$STACK_FILE"
}

wait_for_stack() {
  log "Waiting for deployments and daemonsets"
  kubectl -n "$NAMESPACE" wait --for=condition=available deployment --all --timeout=900s
  kubectl -n "$NAMESPACE" rollout status daemonset/node-exporter --timeout=300s
  kubectl -n "$NAMESPACE" rollout status daemonset/cadvisor --timeout=300s

  log "Waiting for Jobs"
  kubectl -n "$NAMESPACE" wait --for=condition=complete job --all --timeout=600s
}

print_urls() {
  cat <<EOF

Stack is up on k3d cluster '$CLUSTER_NAME'.

  Gateway LLM     http://localhost:4000
  Gateway MCP     http://localhost:3000
  Gateway admin   http://localhost:15000
  Keycloak        http://localhost:8080   (admin / admin)
  Grafana         http://localhost:3300   (admin / admin)
  Langfuse        http://localhost:3101
EOF
}

main() {
  local action="${1:-up}"
  case "$action" in
    down) teardown; return ;;
    up) ;;
    *) die "unknown action '$action' (use 'up' or 'down')" ;;
  esac

  for tool in k3d kubectl docker; do require "$tool"; done

  load_env
  write_gateway_env
  ensure_cluster
  render_stack
  build_local_images
  import_images
  apply_stack
  wait_for_stack
  print_urls
}

main "$@"
