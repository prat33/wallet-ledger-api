#!/usr/bin/env bash
# End-to-end check of a running system: sign up, deposit, pay out, and wait for the worker.
# Usage: scripts/smoke-test.sh http://localhost:8080   (SMOKE_WAIT=seconds to wait at each step)
set -euo pipefail
api=${1:?usage: smoke-test.sh <base-url>}
wait_s=${SMOKE_WAIT:-60}

# Until Kestrel listens the connection is refused or reset, so retry on any error.
curl -fsS --retry "$wait_s" --retry-all-errors --retry-delay 1 --retry-max-time "$wait_s" "$api/health/live"
echo
curl -fsS "$api/health/ready" | jq -e '.status == "Healthy"'

# Without a token the API refuses to answer.
test "$(curl -s -o /dev/null -w '%{http_code}' "$api/api/accounts")" = "401"

token=$(curl -fsS -X POST "$api/api/auth/register" -H 'Content-Type: application/json' \
  -d '{"email":"smoke@example.test","displayName":"Smoke test","password":"smoke-test-password"}' \
  | jq -r .accessToken)
auth="Authorization: Bearer $token"

id=$(curl -fsS -X POST "$api/api/accounts" -H "$auth" -H 'Content-Type: application/json' \
  -d '{"ownerName":"Smoke test","currency":"INR"}' | jq -r .id)
curl -fsS -X POST "$api/api/accounts/$id/deposits" -H "$auth" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: smoke-1' -d '{"amount":12345}'
echo
payout=$(curl -fsS -X POST "$api/api/accounts/$id/payouts" -H "$auth" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: smoke-2' -d '{"amount":2345,"destination":"ACC-SMOKE"}' | jq -r .id)

# The worker calls the fake bank, retrying its failures, until the payout completes.
for _ in $(seq 1 "$wait_s"); do
  status=$(curl -fsS "$api/api/payouts/$payout" -H "$auth" | jq -r .status)
  [ "$status" = "Completed" ] && break
  sleep 1
done
echo "payout: $status"
test "$status" = "Completed"
test "$(curl -fsS "$api/api/accounts/$id" -H "$auth" | jq -r .balance)" = "10000"

# Events went outbox -> RabbitMQ -> worker -> notifications.
for _ in $(seq 1 "$wait_s"); do
  count=$(curl -fsS "$api/api/accounts/$id/notifications" -H "$auth" | jq length)
  [ "$count" -ge 2 ] && break
  sleep 1
done
echo "notifications: $count"
test "$count" -ge 2

# The dashboard is served, and the real-time hub requires a token like the rest of the API.
curl -fsS "$api/" | grep -q '<title>Wallet dashboard</title>'
test "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$api/hubs/wallet/negotiate?negotiateVersion=1")" = "401"
echo "smoke test passed"
