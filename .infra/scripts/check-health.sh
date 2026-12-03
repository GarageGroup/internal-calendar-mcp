#!/usr/bin/env bash
set -euo pipefail

# Waits until the Web App answers /health with the deployed version: the release is running, not the previous one.

: "${WEB_APP_HOST_NAME:?Missing WEB_APP_HOST_NAME}"
: "${VERSION:?Missing VERSION}"

url="https://$WEB_APP_HOST_NAME/health"
attempts="${HEALTH_ATTEMPTS:-30}"
delay="${HEALTH_DELAY_SECONDS:-15}"

for ((attempt = 1; attempt <= attempts; attempt++)); do
  actual="$(curl --silent --max-time 10 "$url" | jq -r '.version // empty' 2>/dev/null || true)"
  if [[ "$actual" == "$VERSION" ]]; then
    echo "$url answers with $VERSION"
    exit 0
  fi

  echo "Attempt $attempt of $attempts: version '${actual:-none}', waiting for $VERSION"
  sleep "$delay"
done

echo "$url has not answered with $VERSION" >&2
exit 1
