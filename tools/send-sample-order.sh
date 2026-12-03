#!/usr/bin/env bash
# Sends samples/order-webhook.sample.json to a WiserReview order webhook ONCE, so the dashboard
# "listens" and shows the JSON keys for field mapping.
# Put your own email in the sample first: once fields are mapped, the same call queues a real review email.
#
#   ./tools/send-sample-order.sh "https://api.wiserreview.com/...webhook-url-from-dashboard..."
set -euo pipefail
url="${1:?usage: $0 <webhook-url>}"
here="$(cd "$(dirname "$0")/.." && pwd)"
curl -sS -X POST "$url" -H "Content-Type: application/json" --data-binary @"$here/samples/order-webhook.sample.json"
echo
