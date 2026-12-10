# CI/CD и инфраструктура Calendar MCP

Устроено так же, как у бота `internal-timesheet-bot-app`.

```
push / pull request ──► build.yml   сборка, тесты, проверка Bicep и скриптов
Release (тег vX.Y.Z) ──► publish.yml архив в Blob Storage ──► выкатка на Test
вручную             ──► deploy.yml  выкатка релиза на Test или Prod
удаление Release    ──► delete.yml  удаление архива из Blob Storage и Git-тега
вручную             ──► install.yml создание Web App, federated credential, APIM, настройки
```

Версию в `deploy.yml` можно не указывать: тогда берётся последний релизный тег выбранной ветки (или сам тег,
если workflow запущен от тега).

Выкатка (`deploy-release.yml`) берёт скрипты из тега релиза, обновляет настройки Web App, заливает архив
и ждёт, пока `/health` ответит версией релиза.

## Что создаёт install.yml

| Шаг | Что делает | Права deployment App Registration |
| --- | --- | --- |
| `infrastructure` | Web App (Linux, .NET 10) на существующем App Service Plan бота, UAMI сервера и отправка логов в Log Analytics (`main.bicep`) | `Contributor` на Resource Group |
| `federated_credential` | Регистрирует UAMI как federated credential приложения входа бота: сервер меняет токен пользователя на Graph без секрета | Владелец приложения входа бота |
| `settings` | `Calendar__TenantId`, `Calendar__ClientId`, `Calendar__ManagedIdentityClientId`, `Calendar__TimeZoneId` | `Contributor` на Resource Group |
| `apim` | Backend, MCP-сервер (`type: mcp`) и политика `validate-azure-ad-token` в общем APIM | `API Management Service Contributor` на APIM |

Если у deployment App Registration нет роли на APIM среды, шаг `apim` выключается, а `configure-apim.sh` один раз
запускает вручную человек с правами на этот APIM (с переменными среды и `WEB_APP_HOST_NAME`). Повторять его нужно,
только если меняется адрес Web App или политика. Так же и шаг `federated_credential`: если deployment App Registration
не владеет приложением входа, credential добавляет администратор Entra ID.

Приложение входа бота настраивает администратор Entra ID, workflow этого не делает: Application ID URI
`api://<client id>`, scope `access_as_user`, права Graph (delegated) `Calendars.ReadWrite`, `User.ReadBasic.All`,
`User.Read.All`, `MailboxSettings.Read` и admin consent на них.

## Первая настройка среды

1. Deployment App Registration бота (календарь использует те же): federated credential для этого репозитория и среды.
   Subject должен совпадать с тем, что присылает GitHub. Для этого репозитория это формат с ID организации и
   репозитория (`repo:<org>@<org id>/<repo>@<repo id>:environment:<среда>`), а не старый `repo:<org>/<repo>:...`.
   Точное значение видно в логе шага `Log in to Azure with OIDC` (`subject claim`).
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

| Имя | Назначение |
| --- | --- |
| `DEPLOY_CLIENT_ID` | Client ID deployment App Registration среды |
| `DEPLOY_TENANT_ID` | Тенант |
| `DEPLOY_SUBSCRIPTION_ID` | Подписка бота |
| `AZURE_RESOURCE_GROUP_NAME` | Resource Group бота |
| `AZURE_NAME_POSTFIX` | Среда в тегах: `test` или `prod` |
| `APP_SERVICE_PLAN_NAME` | Существующий App Service Plan бота |
| `WEB_APP_NAME` | Web App сервера |
| `MANAGED_IDENTITY_NAME` | UAMI сервера |
| `LOG_ANALYTICS_WORKSPACE_NAME` | Необязательно: существующий Log Analytics workspace в Resource Group бота, куда уходят логи сервера. Если не задан, логи не собираются |
| `AGENT_SIGN_IN_CLIENT_ID` | Client ID приложения входа бота |
| `CALENDAR_TIME_ZONE_ID` | Необязательно: пояс пользователя без пояса в Outlook, по умолчанию `Europe/Moscow` |
| `APIM_SUBSCRIPTION_ID` | Подписка общего APIM |
| `APIM_RESOURCE_GROUP_NAME` | Resource Group общего APIM |
| `APIM_SERVICE_NAME` | Общий APIM |
| `APIM_API_PATH` | Необязательно: путь сервера в APIM, по умолчанию `calendar-mcp` |

## Логи

Сервер пишет лог в консоль, по одной строке на запись. App Service сам его нигде не хранит: чтобы логи собирались,
задайте `LOG_ANALYTICS_WORKSPACE_NAME` и запустите `install.yml` с шагом `infrastructure`. Тогда консоль сервера,
HTTP-запросы и события платформы уходят в этот workspace. Первые записи появляются через несколько минут.

Предупреждения и ошибки сервера, например отказы Microsoft Graph и повторы после ответа 429:

```kusto
AppServiceConsoleLogs
| where _ResourceId endswith "/sites/<WEB_APP_NAME>"
| where ResultDescription has_any ("warn:", "fail:", "crit:")
| order by TimeGenerated desc
```

## Доступы и значения настроек

Значения переменных (тенант, App Registration, подписки, ресурсы Azure) и доступы к средам выдаёт ответственный
за проект. В репозитории их нет.
