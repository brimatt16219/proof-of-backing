#!/usr/bin/env bash
# Starts a local Anvil chain, runs one demo scenario on it and stops the chain.
# Usage: demo/run-demo.sh [scenario] [more options of "pob demo run"]
set -euo pipefail
cd "$(dirname "$0")/.."
scenario="${1:-synapse-drift}"
shift || true
port="${POB_DEMO_PORT:-8545}"

anvil --port "$port" --hardfork osaka --silent &
anvil_pid=$!
trap 'kill "$anvil_pid" 2>/dev/null || true' EXIT
for _ in $(seq 100); do
  cast chain-id --rpc-url "http://127.0.0.1:$port" >/dev/null 2>&1 && break
  sleep 0.1
done

dotnet run --project src/Pob.Cli -c Release -- demo run --scenario "$scenario" --out "demo/out/$scenario" --rpc "http://127.0.0.1:$port" "$@"
