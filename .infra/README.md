# CI/CD и инфраструктура Calendar MCP

Устроено так же, как у бота `internal-timesheet-bot-app`.

```
push / pull request ──► build.yml   сборка, тесты, проверка Bicep и скриптов
Release (тег vX.Y.Z) ──► publish.yml архив в Blob Storage ──► выкатка на Test
вручную             ──► deploy.yml  выкатка релиза на Test или Prod
вручную             ──► install.yml создание Web App, federated credential, APIM, настройки
```

Выкатка (`deploy-release.yml`) берёт скрипты из тега релиза, обновляет настройки Web App, заливает архив
и ждёт, пока `/health` ответит версией релиза.

## Что создаёт install.yml

| Шаг | Что делает | Права deployment App Registration |
| --- | --- | --- |
| `infrastructure` | Web App (Linux, .NET 10) на существующем App Service Plan бота и UAMI сервера (`main.bicep`) | `Contributor` на Resource Group |
| `federated_credential` | Регистрирует UAMI как federated credential приложения входа бота: сервер меняет токен пользователя на Graph без секрета | Владелец приложения входа (`bot-internal-gtimesheet-signin-<среда>`) |
| `settings` | `Calendar__TenantId`, `Calendar__ClientId`, `Calendar__ManagedIdentityClientId`, `Calendar__TimeZoneId` | `Contributor` на Resource Group |
| `apim` | Backend, MCP-сервер (`type: mcp`) и политика `validate-azure-ad-token` в общем APIM | `API Management Service Contributor` на APIM |

Для Prod у deployment App Registration роли на общий APIM нет: шаг `apim` выключается, а MCP-сервер в
`apim-garage-integration-platform-prod` создаётся один раз вручную тем же скриптом под учётной записью с правами
Contributor (`configure-apim.sh` с переменными среды Prod и `WEB_APP_HOST_NAME`). Повторять его нужно, только если
меняется адрес Web App или политика.

Приложение входа бота настраивает администратор Entra ID, workflow этого не делает: Application ID URI
`api://<client id>`, scope `access_as_user`, права Graph (delegated) `Calendars.ReadWrite`, `User.ReadBasic.All`,
`User.Read.All`, `MailboxSettings.Read` и admin consent на них.

## Первая настройка среды

1. Deployment App Registration бота (календарь использует те же): federated credential для этого репозитория и среды
   (`repo:GarageGroup/internal-calendar-mcp:environment:<Test|Prod>`), как в `.infra/README.md` бота.
2. GitHub Environments `Test` и `Prod` с переменными ниже, repository variables и secret.
3. Запустить `install.yml` для среды.
4. Выпустить Release: он выкатится на Test. На Prod — `deploy.yml` с тегом релиза.
5. В боте задать `CALENDAR_MCP_URL` среды: `https://<APIM>.azure-api.net/<APIM_API_PATH>/mcp`.

## Repository variables и secrets

| Имя | Тип | Назначение |
| --- | --- | --- |
| `AZURE_ARTIFACT_NAME` | Variable | Базовое имя архива: `internal-calendar-mcp` |
| `AZURE_ARTIFACT_ACCOUNT_NAME` | Variable | Общий Storage Account релизов (тот же, что у бота) |
| `AZURE_ARTIFACT_CONTAINER_NAME` | Variable | Blob Container релизов |
| `AZURE_ACCOUNT_KEY_ARTIFACT` | Secret | Ключ Storage Account релизов |

## GitHub Environment variables

| Имя | Test | Prod | Назначение |
| --- | --- | --- | --- |
| `DEPLOY_CLIENT_ID` | `a9205b63-de76-4b11-9e61-0e4c6be04991` (`github-GG-timesheet-bot-deploy-dev`) | `087935b6-8295-4bf0-8f53-7085721151ea` (`github-GG-timesheet-bot-deploy-prod`) | Client ID deployment App Registration |
| `DEPLOY_TENANT_ID` | `69879a40-68bb-4b30-941b-eb9692ddd9b4` | тот же | Тенант |
| `DEPLOY_SUBSCRIPTION_ID` | `73a6f94e-bfb4-4926-a9dd-09228d53a2a5` | `106dd084-8190-453f-87c9-cd2cb714b1d6` | Подписка бота |
| `AZURE_RESOURCE_GROUP_NAME` | `rg-garage-timesheet-test` | `rg-garage-timesheet-prod` | Resource Group бота |
| `AZURE_NAME_POSTFIX` | `test` | `prod` | Среда в тегах |
| `APP_SERVICE_PLAN_NAME` | `asp-garage-timesheet-test` | `asp-garage-timesheet-prod` | Существующий план бота |
| `WEB_APP_NAME` | `app-internal-calendar-mcp-test` | `app-internal-calendar-mcp-prod` | Web App сервера |
| `MANAGED_IDENTITY_NAME` | `id-internal-calendar-mcp-test` | `id-internal-calendar-mcp-prod` | UAMI сервера |
| `AGENT_SIGN_IN_CLIENT_ID` | `9d7fe832-46e3-4d6f-9d3e-1996573e59dd` | `b519e4e4-4b37-4338-8c96-5db8952bb753` | Client ID приложения входа бота |
| `CALENDAR_TIME_ZONE_ID` | `Europe/Moscow` | `Europe/Moscow` | Необязательно: пояс пользователя без пояса в Outlook |
| `APIM_SUBSCRIPTION_ID` | `106dd084-8190-453f-87c9-cd2cb714b1d6` | `12495afb-c46a-4d23-9e80-3a1dae5406ff` | Подписка общего APIM |
| `APIM_RESOURCE_GROUP_NAME` | `rg-integration-platform-test` | `rg-integration-platform-prod` | Resource Group общего APIM |
| `APIM_SERVICE_NAME` | `apim-integration-platform-test-01` | `apim-garage-integration-platform-prod` | Общий APIM |
| `APIM_API_PATH` | `calendar-mcp` | `calendar-mcp` | Необязательно: путь сервера в APIM |
