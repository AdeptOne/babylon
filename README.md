# MaxBotKit — стартовый набор для чат-ботов MAX на .NET 8

**MaxBotKit** — чистая (clean-room) .NET 8 библиотека клиента [MAX Bot API](https://dev.max.ru/docs-api)
(`platform-api2.max.ru`): long polling с ретраями, отправка сообщений и inline-клавиатур,
разбор callback-ов, диалоговая state machine, DI-интеграция и готовый example-бот.
Реализация написана с нуля строго по публичной документации; код других ботов не использовался.

```
src/MaxBotKit/          — библиотека
tests/MaxBotKit.Tests/  — 64 unit-теста (мок HTTP, без сети и токена)
examples/EchoBot/       — консольный echo-бот (~120 строк): команды, клавиатуры, счётчик в state machine
examples/BookingBot/    — вертикаль «запись клиентов + напоминания» (барбершоп/автосервис/студия/репетитор)
tests/BookingBot.Tests/ — 41 тест вертикали (фейковый IMaxBotApi + in-memory SQLite + тестовый Hangfire)
```

## Быстрый старт за 5 минут

### 0–1 минута: токен бота

1. Зайдите на [платформу «MAX для бизнеса»](https://business.max.ru/self).
2. **Чат-боты → ваш бот → ⋮ → Настройки** — скопируйте токен.

### 1–2 минуты: запуск example-бота

```bash
git clone <репозиторий> && cd babylon
export MAX_BOT_TOKEN="<ваш токен>"
dotnet run --project examples/EchoBot
```

Бот напишет `Logged in as @your_bot …` — напишите ему в MAX: он повторяет сообщения,
а `/help` показывает клавиатуру с кнопками (callback-счётчик живёт в state machine).

Без токена бот не уйдёт в стектрейсы, а объяснит, что сделать:

```
MaxBotKit EchoBot: не задан токен бота — запускать нечего.
Как передать токен (любой вариант):
  a) переменная окружения:  export MAX_BOT_TOKEN="<токен>"
  b) env-файл окружения:    MaxBot__BotToken=<токен>
  c) appsettings.json:      { "MaxBot": { "BotToken": "<токен>" } }
```

### 2–5 минут: свой бот

```csharp
using MaxBotKit;
using MaxBotKit.Protocol;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddMaxBotKit(builder.Configuration); // токен из секции MaxBot / MAX_BOT_TOKEN

var host = builder.Build();
host.Services.GetRequiredService<UpdateRouter>()
    .OnMessage(async (update, ct) =>
    {
        var api = host.Services.GetRequiredService<IMaxBotApi>();
        await api.ReplyAsync(update.Message, $"Эхо: {update.Message.Text}", ct);
    });

await host.RunAsync(); // long polling стартует сам, с ретраями и маркером
```

Сконфигурируйте через `appsettings.json`:

```json
{
  "MaxBot": {
    "BotToken": "",                       // или env MAX_BOT_TOKEN
    "BaseUrl": "https://platform-api2.max.ru",
    "LongPolling": { "TimeoutSeconds": 30, "Limit": 100 },
    "Retry":   { "MaxAttempts": 4 },
    "Throttle": { "MinSendInterval": "00:00:00.510" },
    "CaCertificates": { "Path": "/etc/ssl/certs/russian-trusted-root-ca.pem" }
  }
}
```

`CaCertificates` — опциональный бандл CA-корней для TLS, см. раздел
[«TLS в РФ: корень Минцифры»](#tls-в-рф-корень-минцифры).

## Вертикаль: бот записи клиентов (BookingBot)

Готовый продаваемый продукт на ките — **запись + напоминания** для бизнеса услуг
(барбершоп, автосервис, студия красоты, репетитор). Внешних API — ноль: только MAX Bot API
и свой SQLite (Postgres — одной строкой).

```bash
export MAX_BOT_TOKEN="<ваш токен>"
dotnet run --project examples/BookingBot
```

Сценарий клиента в MAX:

1. `/start` → «🗓 Записаться» → **услуга → мастер → дата → слот** (inline-клавиатуры);
2. карточка проверки → «✅ Подтвердить» → заявка в БД (`⏳ ждёт подтверждения`);
3. **админ** получает карточку «🆕 Новая заявка» с кнопками «✅ Подтвердить / ⛔ Отклонить»;
4. после подтверждения — уведомление клиенту; **Hangfire** шлёт напоминание за N часов (по умолчанию 3);
5. `/my` — активные записи, **отмена и перенос в один тап**; слот освобождается.

Конфигурация (услуги, мастера, часы работы, часовой пояс, напоминания, админы) —
в `examples/BookingBot/appsettings.json`, демо-наполнение уже лежит там.
В **демо-режиме** (нет `Booking:AdminUserIds`) карточки подтверждения приходят самому
клиенту — весь флоу тестируется одним человеком.

Подробности: [docs/booking-bot.md](docs/booking-bot.md) — сценарий демо для продаж,
справочник настроек, переход на Postgres и production-заметки.

## Что умеет библиотека

| Возможность | API |
|---|---|
| Long polling `/updates` с маркером, ретраями и backoff | `MaxBotPoller` (+ `MaxBotPollingHostedService`, включается автоматически) |
| REST-клиент: `/me`, `/messages`, `/answers` | `IMaxBotApi` / `MaxBotClient` |
| Отправка текста, inline-клавиатур, редактирование и удаление сообщений | `MaxBotApiExtensions` (`SendTextToUserAsync`, `ReplyAsync`, …) |
| Клавиатуры с валидацией лимитов MAX (7 кнопок/ряд, 3 action-кнопки, 30 рядов) | `Keyboard.Builder()`, `Button.Callback/Link/OpenApp/...` |
| Разбор callback-ов + ответ тостом или новой карточкой | `OnCallback(...)`, `CallbackAnswer.Notify/Edit` |
| Диалоговая state machine (переходы, хуки, атомарные счётчики) | `DialogStateMachine` |
| Троттлинг исходящих (лимит платформы: 2 сообщения/сек в один чат) | `SendThrottle` |
| Маршрутизация обновлений по типам, устойчивая к неизвестным типам | `UpdateRouter.On...` |
| Понятные ошибки: `MaxApiException` (`code: chat.denied`, …), `MaxBotConfigurationException` | всегда с текстом-подсказкой |

### Обработка ошибок по спецификации MAX

- сетевые сбои, `429` (с учётом `Retry-After`) и `5xx` — экспоненциальный backoff с jitter;
- `401` — поллер останавливается сразу (токен сам не починится);
- бизнес-ошибки (`200` + `success:false`, например `chat.denied`) не ретраятся;
- long polling, зависший дольше `timeout + slack`, считается пустой страницей — соединение пересоздаётся.

### Доставка обновлений

Хендлер упал — ошибка залогирована, цикл живёт дальше (at-most-once на страницу;
после падения процесса MAX переотправит незакоммиченные события, то есть at-least-once
между запусками). Считайте обработку идемпотентной.

## TLS в РФ: корень Минцифры

`platform-api2.max.ru` подписан корнем **«Russian Trusted Root CA»** (Минцифры).
Этого корня нет в стандартных доверенных хранилищах Ubuntu/Debian, чистых
контейнеров и большинства корпоративных машин, поэтому первый HTTPS-запрос
падает (`AuthenticationException`, `RemoteCertificateChainErrors`) — на любой
машине, у которой корень не установлен. Две пути решения:

### Путь 1: бандл CA в конфигурации MaxBotKit (систему не трогаем)

`MaxBot:CaCertificates:Path` — один или несколько файлов PEM/PKCS#7 с CA-корнями
(строка **или** массив путей). Когда секция задана, HTTP-хендлер кита валидирует
цепочку сертификата сервера **против бандла без обращения к системному хранилищу**;
без секции поведение не меняется.

```json
{
  "MaxBot": {
    "BotToken": "…",
    "CaCertificates": {
      "Path": "/etc/ssl/certs/russian-trusted-root-ca.pem"
    }
  }
}
```

Несколько бандлов (например, корень + промежуточные):

```json
{
  "MaxBot": {
    "CaCertificates": {
      "Path": [
        "/etc/ssl/certs/russian-trusted-root-ca.pem",
        "/etc/ssl/certs/extra-intermediate.pem"
      ]
    }
  }
}
```

В бандл положите **корень** «Russian Trusted Root CA» (PEM) и, если MAX не
отправляет полную цепь, **промежуточные** сертификаты. Цепь можно снять с
сервера:

```bash
openssl s_client -connect platform-api2.max.ru:443 -showcerts </dev/null 2>/dev/null \
  | sed -n '/BEGIN CERTIFICATE/,/END CERTIFICATE/p' > maxchain.pem
# затем допишите в файл корень «Russian Trusted Root CA» (PEM)
```

Отсутствие файла или нечитаемый бандл роняют старт сразу —
`MaxBotConfigurationException` с указанием ключа `MaxBot:CaCertificates:Path`.
EchoBot и любой бот на ките читают секцию из `appsettings.json` автоматически
(просто добавьте ключ в секцию `MaxBot`).

### Путь 2: системное хранилище (без настройки MaxBotKit)

```bash
# Ubuntu / Debian / Docker (в образ — те же команды в Dockerfile)
sudo mkdir -p /usr/local/share/ca-certificates
sudo cp russian-trusted-root-ca.pem /usr/local/share/ca-certificates/
sudo update-ca-certificates
```

Или для одного процесса указать бандл через OpenSSL:
`export SSL_CERT_FILE=/path/to/bundle.pem`. При пути 2 секция `CaCertificates`
не нужна — хендлер остаётся стандартным.

## Сборка и проверка офлайн

```bash
dotnet build MaxBotKit.sln   # 0 warnings (warnings as errors)
dotnet test  MaxBotKit.sln   # все зелёные, моки HTTP — сеть не нужна
```

## План развития

- webhook-подписки (`POST /subscriptions`) — прод-рекомендация MAX для production;
- загрузка медиа (`POST /uploads`) и отправка файлов/картинок;
- бэкенды состояния для нескольких инстансов (Redis/EF) вместо in-memory.

## Лицензия / дисклеймер

MIT. Проект независимый; MAX и MAX Bot API — товарные знаки их правообладателей.
Перед публикацией бота сверяйтесь с [правилами платформы](https://dev.max.ru/docs/legal/rules/).
