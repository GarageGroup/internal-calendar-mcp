#!/usr/bin/env bash
set -euo pipefail

# Creates or updates the Web App of the MCP server and its user-assigned identity in the Resource Group of the bot.
# The App Service Plan must exist: the server shares it with the bot. A Web App must be in the region of its plan,
# so the region is taken from the plan.
#
# LOG_ANALYTICS_WORKSPACE_NAME is optional: an existing workspace of the Resource Group that gets the logs of the server.
# Without it the logs are not collected.
#
# The names of the resources are written into GITHUB_OUTPUT when it is set.

: "${AZURE_SUBSCRIPTION_ID:?Missing AZURE_SUBSCRIPTION_ID}"
: "${AZURE_RESOURCE_GROUP_NAME:?Missing AZURE_RESOURCE_GROUP_NAME}"
: "${ENVIRONMENT_NAME:?Missing ENVIRONMENT_NAME}"
: "${APP_SERVICE_PLAN_NAME:?Missing APP_SERVICE_PLAN_NAME}"
: "${WEB_APP_NAME:?Missing WEB_APP_NAME}"
: "${MANAGED_IDENTITY_NAME:?Missing MANAGED_IDENTITY_NAME}"

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
output_file="${GITHUB_OUTPUT:-/dev/null}"

az account set --subscription "$AZURE_SUBSCRIPTION_ID"

location="$(az appservice plan show --resource-group "$AZURE_RESOURCE_GROUP_NAME" --name "$APP_SERVICE_PLAN_NAME" --query location --output tsv --only-show-errors)"
[[ -n "$location" ]] || { echo "App Service Plan '$APP_SERVICE_PLAN_NAME' was not found" >&2; exit 1; }

if [[ "${DEPLOY_INFRASTRUCTURE:-true}" == 'true' ]]; then
  az deployment group create \
    --resource-group "$AZURE_RESOURCE_GROUP_NAME" \
    --name "calendar-mcp-${ENVIRONMENT_NAME}" \
    --template-file "$script_dir/../main.bicep" \
    --parameters \
      location="$location" \
      environmentName="$ENVIRONMENT_NAME" \
      appServicePlanName="$APP_SERVICE_PLAN_NAME" \
      webAppName="$WEB_APP_NAME" \
      managedIdentityName="$MANAGED_IDENTITY_NAME" \
      logAnalyticsWorkspaceName="${LOG_ANALYTICS_WORKSPACE_NAME:-}" \
    --output none --only-show-errors
fi

identity_client_id="$(az identity show --resource-group "$AZURE_RESOURCE_GROUP_NAME" --name "$MANAGED_IDENTITY_NAME" --query clientId --output tsv --only-show-errors)"
identity_principal_id="$(az identity show --resource-group "$AZURE_RESOURCE_GROUP_NAME" --name "$MANAGED_IDENTITY_NAME" --query principalId --output tsv --only-show-errors)"
host_name="$(az webapp show --resource-group "$AZURE_RESOURCE_GROUP_NAME" --name "$WEB_APP_NAME" --query defaultHostName --output tsv --only-show-errors)"

[[ -n "$identity_client_id" && -n "$host_name" ]] || { echo 'The Web App or its identity was not found' >&2; exit 1; }

{
  echo "web_app_name=$WEB_APP_NAME"
  echo "web_app_host_name=$host_name"
  echo "identity_client_id=$identity_client_id"
  echo "identity_principal_id=$identity_principal_id"
} >> "$output_file"

echo "Web App: https://$host_name, identity client id: $identity_client_id"
