#!/usr/bin/env bash
set -euo pipefail

# Registers the managed identity of the MCP server as a federated credential of the sign-in application of the bot.
# With it the server proves itself to Entra ID without a secret and exchanges the user token for a Graph token (OBO).
# The deployment App Registration must be an owner of the sign-in application. Nothing changes if the credential exists.

: "${AZURE_SUBSCRIPTION_ID:?Missing AZURE_SUBSCRIPTION_ID}"
: "${AZURE_RESOURCE_GROUP_NAME:?Missing AZURE_RESOURCE_GROUP_NAME}"
: "${MANAGED_IDENTITY_NAME:?Missing MANAGED_IDENTITY_NAME}"
: "${DEPLOY_TENANT_ID:?Missing DEPLOY_TENANT_ID}"
: "${AGENT_SIGN_IN_CLIENT_ID:?Missing AGENT_SIGN_IN_CLIENT_ID}"

credential_name="${FEDERATED_CREDENTIAL_NAME:-calendar-mcp-managed-identity}"

az account set --subscription "$AZURE_SUBSCRIPTION_ID"

principal_id="$(az identity show --resource-group "$AZURE_RESOURCE_GROUP_NAME" --name "$MANAGED_IDENTITY_NAME" --query principalId --output tsv --only-show-errors)"
[[ -n "$principal_id" ]] || { echo "Managed identity '$MANAGED_IDENTITY_NAME' was not found" >&2; exit 1; }

existing_subject="$(az ad app federated-credential list --id "$AGENT_SIGN_IN_CLIENT_ID" --query "[?name=='$credential_name'].subject | [0]" --output tsv --only-show-errors)"

if [[ "$existing_subject" == "$principal_id" ]]; then
  echo "Federated credential '$credential_name' already exists"
  exit 0
fi

if [[ -n "$existing_subject" ]]; then
  echo "Federated credential '$credential_name' exists for another identity ($existing_subject). Remove it or set FEDERATED_CREDENTIAL_NAME" >&2
  exit 1
fi

parameters="$(jq -n \
  --arg name "$credential_name" \
  --arg issuer "https://login.microsoftonline.com/$DEPLOY_TENANT_ID/v2.0" \
  --arg subject "$principal_id" \
  --arg description "Managed identity $MANAGED_IDENTITY_NAME of the calendar MCP server" \
  '{name: $name, issuer: $issuer, subject: $subject, description: $description, audiences: ["api://AzureADTokenExchange"]}')"

az ad app federated-credential create --id "$AGENT_SIGN_IN_CLIENT_ID" --parameters "$parameters" --output none --only-show-errors
echo "Federated credential '$credential_name' is created"
