# internal-calendar-mcp

MCP-сервер календаря Outlook для агента Telegram-бота таймшитов (`internal-timesheet-bot-app`).
Агент смотрит встречи пользователя и создаёт новые. Все вызовы идут от имени пользователя:
сервер получает его токен от бота и обменивает его на токен Microsoft Graph (On-Behalf-Of).

```
бот ──Bearer (токен на App Registration входа)──► APIM ──► MCP /mcp
                                                             │ проверка токена
                                                             │ OBO → токен Graph
                                                             ▼
                                                  Graph /me/calendarView, /me/events
```

## Инструменты

| Инструмент | Что делает | Graph | Подтверждение в боте |
| --- | --- | --- | --- |
| `list_meetings` | Встречи за период (до 62 дней, до 300 встреч). Больше 50 встреч — короткий формат без участников, места и текста. Участники — только имена, без самого пользователя. Отменённые встречи — только с `includeCancelled` | `GET /me/calendarView` | нет |
| `get_meeting` | Карточка одной встречи: время с часовым поясом, организатор, участники с ответами (без организатора), ответ пользователя, текст без служебного блока Teams, ссылка на звонок (Teams или Телемост, Zoom, Skype, Meet из текста), ссылка Outlook, проект, комментарий для списания; для встречи из серии — правило повтора и даты начала и окончания серии | `GET /me/events/{id}` | нет |
| `get_my_profile` | Должность и отдел пользователя, его руководитель и подчинённые с отделами: по ним бот выбирает проект встречи по правилам компании | `GET /me`, `/me/manager`, `/me/directReports` | нет |
| `get_schedule` | Занятость людей за период (до 20 человек, до 31 дня): по каждому — самый сильный статус за период (`free`, `tentative`, `busy`, `oof`, `workingElsewhere`, `unknown`), рабочее время и интервалы, когда он не свободен; тема — только если человек её открыл. `freeSlots` — время, когда все свободны и у каждого рабочее время, не короче `duration` минут. По нему бот показывает расписание коллег, подбирает время встречи и ставит значок занятости участникам в карточке подтверждения | `POST /me/calendar/getSchedule` | нет |
| `find_people` | Поиск сотрудников по имени, фамилии или началу адреса. Кириллица ищется и в латинских вариантах написания, а при неудаче — по основе фамилии | `GET /users?$search` | нет |
| `create_meeting` | Создаёт встречу или серию (daily, weekdays, weekly, monthly; до даты или N раз), по умолчанию со ссылкой Teams, рассылает приглашения | `POST /me/events` | да |
| `update_meeting` | Меняет встречу или всю серию: время, тему, текст, место, Teams, участников, проект, дни и окончание серии | `PATCH /me/events/{id}` | да |
| `cancel_meeting` | Отменяет свою встречу или серию: участникам уходит отмена; встреча без других людей удаляется | `POST /me/events/{id}/cancel`, `DELETE` | да |
| `respond_meeting` | Отвечает на чужое приглашение: accept, decline, tentative | `POST /me/events/{id}/accept` и др. | да |

Встреча указывается `meetingId` из `list_meetings`, а вместе с ним `meetingStart` и `meetingSubject`: если модель
исказила длинный ID, сервер находит встречу по времени начала и теме.

Изменять и отменять можно только встречи, где пользователь организатор. Для встречи из серии `scope`
выбирает `occurrence` (одна встреча) или `series` (вся серия). Участник `me` — сам пользователь: адрес берётся из его токена.

Время принимается в ISO 8601. Значение без смещения считается временем в `Calendar:TimeZoneId`
(по умолчанию `Europe/Moscow`). Встречи сохраняются в этом поясе, ответы возвращают время в нём же со смещением.

### Проект встречи

Встреча может быть привязана к проекту, сделке, лиду или инциденту сервиса учёта времени (`projectId`, `projectType`,
`projectName` из результатов его поиска). Проект хранится в скрытых extended properties
`String {56d53a0c-d30a-4b1c-b411-5c0171b6b967} Name GarageProjectId/GarageProjectType/GarageProjectName`
и строкой в тексте встречи («Проект: …»). `list_meetings` возвращает его в поле `project`. Комментарий для списания
(`timesheetComment`) хранится там же, в свойстве `GarageTimesheetComment`, и в тексте встречи не показывается. Идентификатор набора
свойств менять нельзя: по нему читаются уже созданные встречи.

## Авторизация

Сервер принимает только пользовательский токен (`scp`), выпущенный для `Calendar:Audiences`
(по умолчанию `<ClientId>` и `api://<ClientId>`) клиентом из `Calendar:AllowedClientIds`
(по умолчанию сам `ClientId`). Токены v1 и v2 принимаются оба.

Права Graph приложения (delegated, с admin consent): `Calendars.ReadWrite` (его же хватает для занятости коллег в `get_schedule`), `User.ReadBasic.All`, `User.Read.All`,
(должность и отдел в поиске людей), `MailboxSettings.Read` (часовой пояс Outlook пользователя: в нём встречи создаются и показываются; без права — `Calendar:TimeZoneId`).

Сервер и бот используют одно App Registration — то, через которое пользователи входят в бота. Бот берёт токен на это же приложение, сервер обменивает его на Graph.

## Настройки

| Ключ | Назначение |
| --- | --- |
| `Calendar:TenantId` | Тенант Entra ID |
| `Calendar:ClientId` | Client ID App Registration входа бота |
| `Calendar:ManagedIdentityClientId` | Client ID UAMI, зарегистрированной как federated credential приложения (Azure) |
| `Calendar:ClientSecret` | Секрет приложения — только для локального запуска, вместо UAMI |
| `Calendar:TimeZoneId` | Часовой пояс календаря, по умолчанию `Europe/Moscow` |
| `Calendar:Audiences`, `Calendar:AllowedClientIds` | Необязательные списки вместо значений по умолчанию |
| `Calendar:MaxListDays`, `Calendar:MaxListCount`, `Calendar:CompactListThreshold` | Лимиты `list_meetings`: 62 дня, 300 встреч, короткий формат после 50 |

## Локальная проверка вместе с ботом

```
Telegram ──webhook──► ngrok ──► бот (func start, :7071)
                                   │ MCP с токеном пользователя
                                   ▼
                       этот сервер (dotnet run, :5080) ──OBO──► Graph
```

### 1. Entra ID: App Registration входа бота (Test)

1. **Expose an API**: задать Application ID URI (по умолчанию `api://<client id>`) и добавить scope
   `access_as_user` (Admins and users).
2. **API permissions**: добавить delegated `access_as_user` этого же приложения (My APIs) и
   Microsoft Graph delegated `Calendars.ReadWrite`, затем **Grant admin consent**.
3. **Authentication**: добавить Web Redirect URI `https://<домен ngrok>/oauth2/callback`.
4. **Certificates & secrets**: создать client secret с коротким сроком (например, 30 дней).
   Секрет хранится только в локальных настройках и в git не попадает.

### 2. Запустить MCP-сервер

```powershell
cd src/Calendar.Mcp
dotnet user-secrets set "Calendar:TenantId" "<tenant id>"
dotnet user-secrets set "Calendar:ClientId" "<client id приложения входа>"
dotnet user-secrets set "Calendar:ClientSecret" "<секрет>"
dotnet run --urls http://localhost:5080
```

Проверка: `GET http://localhost:5080/health` возвращает `Healthy`, `POST /mcp` без токена — `401`.

### 3. Подключить сервер к боту

В `local.settings.json` бота добавить инструмент (номер — следующий после Timesheet):

```json
"Agent__Tools__1__Name": "Calendar",
"Agent__Tools__1__Type": "Mcp",
"Agent__Tools__1__Url": "http://localhost:5080/mcp",
"Agent__Tools__1__Audience": "api://<client id приложения входа>",
"Agent__Tools__1__NoConfirmationOperations__0": "list_meetings",
"Agent__Tools__1__NoConfirmationOperations__1": "find_people",
"Agent__Tools__1__NoConfirmationOperations__2": "get_meeting",
"Agent__Tools__1__NoConfirmationOperations__3": "get_my_profile",
"Agent__Tools__1__NoConfirmationOperations__4": "get_schedule",
"Agent__Tools__1__IsOptional": "true"
```

Создание, изменение, отмена и ответ на приглашение не входят в `NoConfirmationOperations`, поэтому бот выполняет их только после кнопки «Подтвердить». `IsOptional` — если сервер недоступен, бот работает без календаря.

### 4. Telegram webhook

Пока идёт проверка, webhook тестового бота смотрит на ngrok, и бот в Azure сообщения не получает.
После проверки webhook возвращается скриптом бота `.infra/scripts/configure-telegram-webhook.sh`
(или шагом `webhook` в `install.yml`).

## Выкатка

CI/CD и инфраструктура описаны в [.infra/README.md](.infra/README.md): Release выкатывается на Test сам,
на Prod — вручную через `deploy.yml`, ресурсы среды создаёт `install.yml`.

Бот подключает сервер переменной `CALENDAR_MCP_URL` своего GitHub Environment (см. `.infra/README.md` бота).

## Сборка и тесты

```powershell
dotnet test --solution Internal.Calendar.Mcp.slnx
```

## Доступы и значения настроек

Значения настроек (тенант, App Registration, подписки, ресурсы Azure) и доступы к средам выдаёт ответственный
за проект. В репозитории их нет.
