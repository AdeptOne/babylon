# MaxBotKit — стартовый набор для чат-ботов MAX на .NET 8

**MaxBotKit** — чистая (clean-room) .NET 8 библиотека клиента [MAX Bot API](https://dev.max.ru/docs-api)
(`platform-api2.max.ru`): long polling с ретраями, отправка сообщений и inline-клавиатур,
разбор callback-ов, диалоговая state machine, DI-интеграция и готовый example-бот.
Реализация написана с нуля строго по публичной документации; код других ботов не использовался.

```
src/MaxBotKit/          — библиотека
tests/MaxBotKit.Tests/  — 50 unit-тестов (мок HTTP, без сети и токена)
examples/EchoBot/       — консольный echo-бот (~120 строк): команды, клавиатуры, счётчик в state machine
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
    "Throttle": { "MinSendInterval": "00:00:00.510" }
  }
}
```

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

## Сборка и проверка офлайн

```bash
dotnet build MaxBotKit.sln   # 0 warnings (warnings as errors)
dotnet test  MaxBotKit.sln   # 50 tests, моки HTTP — сеть не нужна
```

## План развития

- webhook-подписки (`POST /subscriptions`) — прод-рекомендация MAX для production;
- загрузка медиа (`POST /uploads`) и отправка файлов/картинок;
- бэкенды состояния для нескольких инстансов (Redis/EF) вместо in-memory.

## Лицензия / дисклеймер

MIT. Проект независимый; MAX и MAX Bot API — товарные знаки их правообладателей.
Перед публикацией бота сверяйтесь с [правилами платформы](https://dev.max.ru/docs/legal/rules/).
