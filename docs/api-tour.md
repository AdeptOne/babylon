# MaxBotKit — API-тур

Краткий проход по публичному API библиотеки `MaxBotKit` (namespace `MaxBotKit`,
`MaxBotKit.Protocol`, `MaxBotKit.Dialogs`) с рабочими примерами. Всё, что
показано ниже, покрыто юнит-тестами в `tests/MaxBotKit.Tests`.

## 1. Подключение и конфигурация

```csharp
using MaxBotKit;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddMaxBotKit(builder.Configuration); // секция "MaxBot"
await builder.Build().RunAsync();                     // long polling стартует сам
```

`AddMaxBotKit` регистрирует: `IMaxBotApi` (REST-клиент), `UpdateRouter`,
`DialogStateMachine` (in-memory хранилище) и hosted-сервис поллинга.
Токен задаётся секцией `MaxBot:BotToken`, env `MAX_BOT_TOKEN`
(или `MaxBot__BotToken`) или делегатом `configure` — последний заданный
источник выигрывает, env рекомендуется для секретов в проде.

Полная карта ключей (все значения — дефолты):

| Ключ | Тип / дефолт | Что делает |
|---|---|---|
| `MaxBot:BotToken` | string | Токен бота. Без него `Validate()` роняет старт с инструкцией |
| `MaxBot:BaseUrl` | `https://platform-api2.max.ru` | Базовый URL API |
| `MaxBot:LongPolling:TimeoutSeconds` | `30` | Серверный таймаут одного запроса `/updates` |
| `MaxBot:LongPolling:Limit` | `100` | Максимум событий на страницу |
| `MaxBot:LongPolling:Types` | string? | Фильтр типов событий (если нужна только часть) |
| `MaxBot:LongPolling:HttpSlackSeconds` | `15` | Slack поверх таймаута для детекции «зависшего» поллинга |
| `MaxBot:LongPolling:ErrorBackoff` | `00:00:05` | Стартовый backoff при сетевых сбоях/5xx |
| `MaxBot:LongPolling:MaxErrorBackoff` | `00:01:00` | Потолок backoff (экспонента + jitter) |
| `MaxBot:Retry:MaxAttempts` | `4` | Повторы одного запроса |
| `MaxBot:Retry:BaseDelay` / `MaxDelay` | `500ms` / `30s` | Экспоненциальная задержка между ретраями |
| `MaxBot:Retry:MaxRetryAfter` | `60s` | Максимум, на который слушаем серверный `Retry-After` при 429 |
| `MaxBot:Retry:UseJitter` | `true` | Рандомизация задержек против синхронных штормов |
| `MaxBot:Retry:RequestTimeout` | `30s` | Таймаут одного HTTP-вызова |
| `MaxBot:Throttle:MinSendInterval` | `00:00:00.510` | Мин. пауза между исходящими в один чат (лимит платформы — 2 msg/сек) |
| `MaxBot:Throttle:Disabled` | `false` | Выключить троттлинг (не рекомендуется) |
| `MaxBot:CaCertificates:Path` | string или string[] | PEM-бандл пользовательских CA-корней (TLS в РФ, см. README) |

`IOptions<MaxBotOptions>.Value.Validate()` — фейл-фаст до первого сетевого
вызова: токен задан, бандл CA существует и читается. Вызывайте его на старте
(как в `examples/EchoBot/Program.cs`) — без токена бот печатает инструкцию
и завершается с кодом 1, а не уходит в цикл ретраев.

## 2. Отправка сообщений

Ядро — `IMaxBotApi` (одна реализация — `MaxBotClient`):

| Метод | ENDPOINT | Назначение |
|---|---|---|
| `GetMeAsync()` | `GET /me` | Проверка токена, имя и id бота |
| `GetUpdatesAsync(GetUpdatesRequest)` | `GET /updates` | Поллинг (использует поллер, напрямую — редко) |
| `SendMessageAsync(SendMessageRequest, NewMessageBody)` | `POST /messages` | Отправка текста/клавиатуры |
| `EditMessageAsync(mid, NewMessageBody)` | `PUT /messages` | Перевыпустить сообщение (live-обновление карточки) |
| `DeleteMessageAsync(mid)` | `DELETE /messages` | Удаление |
| `AnswerCallbackAsync(callbackId, CallbackAnswer)` | `POST /answers` | Ответ на нажатие кнопки (toast и/или edit) |

Эргономичные обёртки (extension-методы `MaxBotApiExtensions` — работают с
любым fake'ом `IMaxBotApi`, удобно в тестах):

```csharp
await api.SendTextToUserAsync(userId, "Привет");
await api.SendTextToChatAsync(chatId, "Новая заявка!");
await api.SendKeyboardToUserAsync(userId, "Выберите услугу:", keyboard);
await api.ReplyAsync(update.Message, "Эхо: " + text);          // ответ в тот же диалог
await api.AnswerWithNotificationAsync(update, "Сохранено ✓");  // toast на кнопку
```

Адресат: `SendMessageRequest.ToUser(long userId)` / `ToChat(long chatId)`.
Тело: `NewMessageBody.FromText(text)` или `NewMessageBody.WithKeyboard(text, keyboard)`.

## 3. Inline-клавиатуры

```csharp
var kb = Keyboard.Builder()
    .AddRow(Button.Callback("Записаться", "booking:new"))
    .AddRow(Button.Callback("Отмена", "booking:cancel"),
            Button.Link("Сайт", "https://example.ru"))
    .Build();
// или плоский список (одна строка):
var kb2 = Keyboard.Create(new Button[] { Button.Callback("ОК", "ok") });
```

Заводы кнопок (`Button`): `Callback(text, payload)`, `Link(text, url)`,
`RequestGeoLocation(text, quick)`, `RequestContact(text)`, `Clipboard(text, payload)`,
`OpenApp(text, webApp, payload, contactId)`.

Лимиты платформы enforced на клиенте (`Keyboard` бросает
`ArgumentException` с точным текстом до отправки):

- не более **7** кнопок в ряду (`Keyboard.MaxButtonsPerRow`);
- не более **3** «action»-кнопок (link/geo/contact/open_app) в ряду
  (`Keyboard.MaxActionButtonsPerRow`);
- не более **30** рядов (`Keyboard.MaxRows`).

Неизвестные типы кнопок из MAX сериализуются в `UnknownButton` — разбор
входящих не падает на новой кнопке, которую ваша версия библиотеки ещё не знает.

## 4. Приём обновлений: UpdateRouter

```csharp
var router = host.Services.GetRequiredService<UpdateRouter>();

router.OnMessage(async (update, ct) => { /* MessageCreatedUpdate */ });
router.OnCallback(async (update, ct) => { /* MessageCallbackUpdate */ });
router.OnBotStarted(async (update, ct) => { /* пользователь нажал /start */ });
router.OnAny(async (update, ct) => { /* ловушка для остальных типов */ });
router.On<SomeUpdateType>(async (u, ct) => { /* любой тип из Protocol */ });
```

- Хендлеры: `Func<T, CancellationToken, Task>`, `Func<T, Task>`, `Action<T>` —
  все формы регистрируются.
- **Изоляция ошибок**: исключение хендлера логируется (с текстом и типом
  обновления), цикл поллинга живёт дальше. Аргумент
  `RouteAsync(..., throwOnHandlerError: true)` — для тестов.
- Semantics доставки: at-most-once в пределах живого процесса; после падения
  процесса MAX переотправляет незакоммиченные события — **считайте обработку
  идемпотентной** (по `update.Message.MessageId` / свойским ключам).

## 5. Callback'и: ответ на нажатие

`CallbackAnswer` — два независимых канала:

```csharp
await api.AnswerCallbackAsync(update.Callback.CallbackId,
    CallbackAnswer.Notify("Счёт: 3"),                 // только toast
    ct);

await api.AnswerCallbackAsync(update.Callback.CallbackId, new CallbackAnswer
{
    Message = NewMessageBody.WithKeyboard("Счёт: 3", newKeyboard), // переписать сообщение
    Notification = "+1",                                         // и toast
}, ct);
```

Рекомендуемая конвенция payload'а — `«действие:параметры»` (как в примерах:
`booking:new`, `counter:inc`, `appt:123:cancel`): одна точка маршрутизации в
`OnCallback`, остальное — данные.

## 6. Диалоговая state machine

`DialogStateMachine` — именованные состояния + хуки + атомарные мутации данных
диалога (ключ — произвольная строка, обычно `user:<id>`):

```csharp
var dialogs = host.Services.GetRequiredService<DialogStateMachine>();

dialogs.Allow("idle", "choosing_service")
       .Allow("choosing_service", "choosing_master")
       .Allow("choosing_master", "idle");
dialogs.OnEnter("choosing_service", async (key, ct) => { /* приветствие */ });
dialogs.OnExit("choosing_service",  async (key, ct) => { /* очистка */ });

// внутри хендлера:
await dialogs.TryTransitionAsync("user:42", "choosing_service", ct); // false, если переход запрещён
var record = await dialogs.GetOrCreateAsync("user:42", ct);
await dialogs.MutateAsync("user:42", r => r.Data["service"] = "Стрижка", ct); // атомарно
var state = await dialogs.GetStateAsync("user:42", ct);
await dialogs.ResetAsync("user:42", ct);
```

- `WithStrictTransitions(bool)` (дефолт `true`): `Allow` описывает допустимые
  переходы, `TryTransitionAsync` возвращает `false` на запрещённых.
- `DialogRecord.Data` — произвольный bag (`string -> object?`);
  `MutateAsync` выполняет чтение-модификацию-запись атомарно.
- Хранилище — `IDialogStateStorage`; в ките ships `InMemoryDialogStateStorage`.
  Для нескольких инстансов реализуйте свой (Redis/EF) и зарегистрируйте его
  **до** `AddMaxBotKit` — фабрика подхватит существующий регистр.

## 7. Ошибки и поведение при сбоях

- `MaxApiException` — все ошибки API: `StatusCode`, `ErrorCode` (например
  `chat.denied`), `ResponseBody`, `IsTransient`.
- `MaxBotConfigurationException` — неверная конфигурация (токен, CA-бандл):
  роняет старт **до** сети, с текстом, что именно не так.

Матрица поведения поллера/клиента:

| Ситуация | Реакция |
|---|---|
| Сетевой сбой / 5xx | Экспоненциальный backoff (5s → 60s, jitter), поллер жив |
| 429 | Ждём `Retry-After` (до `MaxRetryAfter`), без шторма ретраев |
| 401 | Поллер останавливается сразу — токен сам не починится |
| `200` + `success:false` (бизнес-ошибка) | Не ретрается, ошибка вверх как `MaxApiException` |
| Поллинг «завис» дольше `TimeoutSeconds + HttpSlackSeconds` | Соединение считается пустой страницей и пересоздаётся |
| Исключение в хендлере обновления | Логируется, цикл живёт (см. раздел 4) |

## 8. TLS в РФ: корень Минцифры

`platform-api2.max.ru` подписан корнём «Russian Trusted Root CA» (Минцифры),
которого нет в сторах Ubuntu/чистых контейнеров. Два пути — бандл в конфиге
(`MaxBot:CaCertificates:Path`, полная механика в README, раздел
[«TLS в РФ: корень Минцифры»](../README.md#tls-в-рф-корень-минцифры)) или
системное хранилище (`update-ca-certificates` / `SSL_CERT_FILE`).
Без секции `CaCertificates` HTTP-хендлер стандартный — поведение кита не меняется.

## 9. Тестирование своих ботов

`IMaxBotApi` — маленький интерфейс: для офлайн-тестов достаточно fake'а
(пример — `tests/BookingBot.Tests`):

```csharp
sealed class FakeMaxBotApi : IMaxBotApi
{
    public List<NewMessageBody> Sent { get; } = new();
    public Task<BotInfo> GetMeAsync(CancellationToken ct = default) =>
        Task.FromResult(new BotInfo { Username = "fake_bot", UserId = 1 });
    public Task<UpdateList> GetUpdatesAsync(GetUpdatesRequest r, CancellationToken ct = default) =>
        Task.FromResult(new UpdateList());
    public Task<SendMessageResult> SendMessageAsync(SendMessageRequest r, NewMessageBody b, CancellationToken ct = default)
    { Sent.Add(b); return Task.FromResult(new SendMessageResult()); }
    // Edit/Delete/Answer — пустые Task.FromResult(...)
}
```

Далее: регистрируете fake в DI вместо `AddMaxBotKit` (или переопределяете
регистр `IMaxBotApi`), прогоняете `UpdateRouter.RouteAsync` с синтетическими
обновлениями и проверяете `Sent`. Ни сеть, ни токен не нужны.

## 10. Структура проекта

```
src/MaxBotKit/
  MaxBotClient.cs      — REST-клиент (IMaxBotApi) + протокольные типы запросов
  MaxBotPoller.cs      — цикл long polling: маркер, ретраи, 401/429/5xx, stalled
  UpdateRouter.cs      — маршрутизация обновлений по типам + изоляция ошибок
  MaxBotOptions.cs     — модель конфигурации секции "MaxBot" + Validate()
  MaxBotHttpClientHandler.cs — primary handler: стандартный / с бандлом CA
  MaxBotApiExtensions.cs — эргономичные обёртки (Reply, keyboards, notifications)
  MaxApiException.cs   — MaxApiException / MaxBotConfigurationException
  Protocol/            — Keyboard, Button.*, Message, Callback, Update, User, Enums
  Dialogs/             — DialogStateMachine, DialogRecord, IDialogStateStorage
  DependencyInjection/ — AddMaxBotKit
```
