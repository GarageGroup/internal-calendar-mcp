#!/usr/bin/env bash
set -euo pipefail

# Sets the settings of the MCP server. Runs at the installation and before every release starts,
# so a setting a release needs is in place before its code. Other settings of the Web App are kept.
# There are no secrets: in Azure the server proves itself to Entra ID with its managed identity.

: "${AZURE_SUBSCRIPTION_ID:?Missing AZURE_SUBSCRIPTION_ID}"
: "${AZURE_RESOURCE_GROUP_NAME:?Missing AZURE_RESOURCE_GROUP_NAME}"
: "${WEB_APP_NAME:?Missing WEB_APP_NAME}"
: "${MANAGED_IDENTITY_NAME:?Missing MANAGED_IDENTITY_NAME}"
: "${DEPLOY_TENANT_ID:?Missing DEPLOY_TENANT_ID}"
: "${AGENT_SIGN_IN_CLIENT_ID:?Missing AGENT_SIGN_IN_CLIENT_ID}"

az account set --subscription "$AZURE_SUBSCRIPTION_ID"

identity_client_id="$(az identity show --resource-group "$AZURE_RESOURCE_GROUP_NAME" --name "$MANAGED_IDENTITY_NAME" --query clientId --output tsv --only-show-errors)"
[[ -n "$identity_client_id" ]] || { echo "Managed identity '$MANAGED_IDENTITY_NAME' was not found" >&2; exit 1; }

settings=(
  "Calendar__TenantId=$DEPLOY_TENANT_ID"
  "Calendar__ClientId=$AGENT_SIGN_IN_CLIENT_ID"
  "Calendar__ManagedIdentityClientId=$identity_client_id"
  # The time zone of a user without a time zone in Outlook
  "Calendar__TimeZoneId=${CALENDAR_TIME_ZONE_ID:-Europe/Moscow}"
)

az webapp config appsettings set \
  --resource-group "$AZURE_RESOURCE_GROUP_NAME" \
  --name "$WEB_APP_NAME" \
  --settings "${settings[@]}" \
  --output none --only-show-errors

echo "Settings of '$WEB_APP_NAME' are updated"
