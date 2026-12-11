#!/usr/bin/env bash
# Runs the API, the worker and the fake bank in one container. Free hosts give you a single web
# service, so the three processes share it. They are still separate processes, as in Compose:
# each has its own logs (tagged with its Application name), settings and failure behaviour.
set -uo pipefail
cd "$(dirname "$0")"

pids=()
stop_all() {
  kill -TERM "${pids[@]}" 2>/dev/null
  wait
}
trap 'stop_all; exit 0' TERM INT

# Each app starts in its own folder, which .NET uses as the content root (appsettings.json, wwwroot).
(cd fakebank && ASPNETCORE_HTTP_PORTS=5139 exec dotnet Wallet.FakeBank.dll) &
pids+=($!)
(cd api && ASPNETCORE_HTTP_PORTS="${PORT:-8080}" exec dotnet Wallet.Api.dll) &
pids+=($!)
# The worker retries until the API has applied the migrations.
(cd worker && PayoutProvider__BaseUrl=http://localhost:5139 exec dotnet Wallet.Worker.dll) &
pids+=($!)

# If any process stops, stop the others and exit, so the host restarts the whole container.
wait -n
status=$?
echo "A process exited with status $status; stopping the container." >&2
stop_all
exit $(( status == 0 ? 1 : status ))
