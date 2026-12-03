#!/usr/bin/env bash
set -euo pipefail

# Publishes the MCP server in the shared API Management of the integration platform as an MCP server (passthrough).
# APIM accepts only a user token of the sign-in application of the bot and passes it to the server, which checks it again.
# The bot calls https://<APIM>.azure-api.net/<APIM_API_PATH>/mcp. A subscription key is not needed.

: "${APIM_SUBSCRIPTION_ID:?Missing APIM_SUBSCRIPTION_ID}"
: "${APIM_RESOURCE_GROUP_NAME:?Missing APIM_RESOURCE_GROUP_NAME}"
: "${APIM_SERVICE_NAME:?Missing APIM_SERVICE_NAME}"
: "${DEPLOY_TENANT_ID:?Missing DEPLOY_TENANT_ID}"
: "${AGENT_SIGN_IN_CLIENT_ID:?Missing AGENT_SIGN_IN_CLIENT_ID}"
: "${WEB_APP_HOST_NAME:?Missing WEB_APP_HOST_NAME}"

api_name="${APIM_API_NAME:-calendar-mcp}"
api_path="${APIM_API_PATH:-calendar-mcp}"
backend_name="${api_name}-backend"
api_version='2025-09-01-preview'

base="https://management.azure.com/subscriptions/$APIM_SUBSCRIPTION_ID/resourceGroups/$APIM_RESOURCE_GROUP_NAME/providers/Microsoft.ApiManagement/service/$APIM_SERVICE_NAME"

put() {
  az rest --method PUT --url "$base/$1?api-version=$api_version" --body "$2" --headers 'Content-Type=application/json' --output none --only-show-errors
}

put "backends/$backend_name" "$(jq -n \
  --arg url "https://$WEB_APP_HOST_NAME" \
  '{properties: {protocol: "http", url: $url, title: "Calendar MCP server"}}')"

put "apis/$api_name" "$(jq -n \
  --arg path "$api_path" \
  --arg backend "$backend_name" \
  '{properties: {
    type: "mcp",
    displayName: "Garage Calendar MCP",
    path: $path,
    protocols: ["https"],
    subscriptionRequired: false,
    backendId: $backend,
    mcpProperties: {endpoints: {mcp: {uriTemplate: "/mcp"}}}
  }}')"

# The values are not secrets: the tenant and the client id of the sign-in application are in every token
policy="$(cat <<XML
<policies>
  <inbound>
    <base />
    <validate-azure-ad-token tenant-id="$DEPLOY_TENANT_ID">
      <client-application-ids>
        <application-id>$AGENT_SIGN_IN_CLIENT_ID</application-id>
      </client-application-ids>
      <audiences>
        <audience>api://$AGENT_SIGN_IN_CLIENT_ID</audience>
        <audience>$AGENT_SIGN_IN_CLIENT_ID</audience>
      </audiences>
    </validate-azure-ad-token>
    <set-header name="Authorization" exists-action="override">
      <value>@(context.Request.Headers.GetValueOrDefault("Authorization", ""))</value>
    </set-header>
  </inbound>
  <backend>
    <base />
  </backend>
  <outbound>
    <base />
  </outbound>
  <on-error>
    <base />
  </on-error>
</policies>
XML
)"

put "apis/$api_name/policies/policy" "$(jq -n --arg value "$policy" '{properties: {format: "rawxml", value: $value}}')"

gateway="$(az rest --method GET --url "$base?api-version=$api_version" --query properties.gatewayUrl --output tsv --only-show-errors)"
echo "MCP server: $gateway/$api_path/mcp"
