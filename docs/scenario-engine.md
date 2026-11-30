# Scenario Engine (s2) — руководство по API и отклонения от спеки

Реализация движка сценарного DSL v1 (`docs/scenario-dsl.md`) в `src/MaxBotKit/Scenarios/`.
Offline-first: ни один тест не требует сети или токена; транспорт — `IMaxBotApi`.

## 1. Быстрый старт

```csharp
using MaxBotKit;
using MaxBotKit.Scenarios;

// 1) Источник сценариев: каталог JSON-файлов с hot-reload (§9)
await using var source = new FileScenarioSource(new[] { "scenarios" });
await source.StartAsync();

// 2) Движок поверх кита (MaxBotClient = IMaxBotApi, файловые диалоги = IDialogStateStorage)
var engine = new ScenarioEngine(source, api, new ScenarioEngineOptions
{
    DataDirectory = "data",                                        // журналы records/reminders
    MenuProviders = new[] { new BookingMenuProvider(myBookingData) }, // свой провайдер динамических кнопок
    RecordSinks = new IRecordSink[] { new CrmSink() },              // свои цели record
});

// 3) Монтаж в роутер: callback'ы с префиксом `sb1:` идут движку, остальное — вам
var router = new UpdateRouter()
    .OnMessage(u => engine.ProcessMessageAsync(u))
    .OnCallback(u => engine.ProcessCallbackAsync(u))
    .OnBotStarted(u => engine.ProcessBotStartedAsync(u));

// 4) Скан напоминаний/таймаутов захвата (~раз в минуту, §10)
// engine.ScanDueAsync(ct) из фонового сервиса; идемпотентно.
```

Загрузка/валидация без источника (редактор, CI, тесты):

```csharp
var outcome = ScenarioLoader.Load(File.ReadAllBytes("booking.json"),
    knownRecordTargets: ScenarioEngine.KnownRecordTargets);   // встроенные: lead/booking/ticket
if (!outcome.Success)
    foreach (var d in outcome.Errors) Console.WriteLine(d);   // «узел → причина» (§8.2)
```

## 2. Публичный API (кратко)

| Тип | Роль (§спеки) |
| --- | --- |
| `ScenarioLoader.Load(bytes, knownRecordTargets?, strictReachability?)` | конвейер §8.1: JSON → синтаксис → семантика → иммутабельный снимок; `ScenarioLoadOutcome` с `Diagnostics` |
| `IScenarioSource`, `FileScenarioSource`, `InMemoryScenarioSource` | активных снимок на событие (§5.2, рантайм не читает файлы) + `GetStatus()` с E-кодами и `UsingLastGood` |
| `ScenarioEngine` | интерпретатор §5–§7: `ProcessMessageAsync` / `ProcessCallbackAsync` / `ProcessBotStartedAsync` / `ScanDueAsync`, `TooLongText`, `ReloadingText` |
| `ScenarioEngineOptions` | лимиты движения, `MenuProviders`, `RecordSinks`, `DataDirectory`, `TimeProvider`, `Logger` |
| `IMenuSourceProvider` | динамические кнопки `source` (§7.4): возвращает `MenuButton { Text, Goto, Saves }` |
| `IBookingDataProvider`, `BookingMenuProvider` | встроенный провайдер `booking`: `masters/dates/slots`; контракт переменных `date/time/slotUnix` |
| `IRecordSink`, `RecordResult` | цели `record` (§7.7): встроенная `booking` считает `recordId.remindAtUnix` (offset из `remindOffsetHours`, по умолчанию 24 ч) |
| `IScenarioStore`, `JsonFileScenarioStore` | журналы `scenario_records.json` / `scenario_reminders.json` (tmp+rename, идемпотентный ключ напоминания) |
| `ScenarioSession`, `ScenarioDiagnostic` | сериализуемая сессия; «узел → причина» диагностика |
| `ScenarioTextRenderer` | `{{var}}` с приоритетом `sys > сессия > vars`, null → пустая строка + warning |

Системные переменные v1: `sys.user.name`, `sys.user.id`, `sys.chat.id`,
`sys.now.date` (UTC `yyyy-MM-dd`), `sys.scenario.id`.

## 3. Hot-reload (§9)

`FileScenarioSource`: `FileSystemWatcher` + debounce 500 мс и поллинг каждые 3 с
(§9.3 — пережил без watcher). Файл с ошибкой → предыдущий снимок остаётся активным
(`UsingLastGood`, статус содержит E-коды), `E003` — дубликат id из другого файла
с другим содержимым (первый файл побеждает, обход отсортирован → детерминизм).
Удаление файла → сценарий выгружен, новые `/start` получают `ReloadingText`;
старые кнопки → тост «Кнопка устарела…» (§6.3), сессия не трогается.
Проверка снимка: первые 8 hex SHA256 canonical-JSON; кнопки содержат `snapshotHash8`,
поэтому смена файла мгновенно «протухает» для старых клавиатур (тест ≤ 5 с).

## 4. Отклонения от `docs/scenario-dsl.md` (зафиксировано кодом)

1. **`capture`: успешный переход — закрыто (t23).** Ранее — отклонение: в §7.6/§11
   у `capture` не было перехода после полученного контакта, официальный пример
   уходил в тупик (`remind-day-before` недостижим, W121/E121). Ревизия t23 закрыла
   дыру в спеке: §7.6 канонизирует **`next`** (успешный переход после контакта;
   алиас **`success`** тоже принимается — движок читает `next ?? success`,
   см. `ScenarioEngine.cs`), без обоих — тихое закрытие сессии; `ask-phone` в
   §11 несёт `"next": "remind-day-before"`. Фикстура
   `ScenarioFixtures.BookingOriginal` теперь дословно из доки (инжект строки
   убран), пример загружается с W121 = 0, в strict-режиме тоже; сам переход
   покрыт критерием D13.
2. **E121 (недостижимый узел) → предупреждение `W121` по умолчанию.** Официальный
   пример до поправки t23 иначе не загружался бы вовсе. Строгий режим —
   `ScenarioLoader.Load(..., strictReachability: true)` (тогда E121 — ошибка).
3. **Имена переменных: camelCase разрешён.** §3.2 задаёт `^[a-z][a-z0-9_-]{0,63}$`,
   но собственные примеры спеки (§4, §7.3, §11: `serviceId`, `customerName`,
   `recordId`) — camelCase; исполняемый пример приоритетнее.
   Реализация: `^[a-zA-Z][a-zA-Z0-9_-]{0,63}` с одним опциональным суффиксом
   `.имя` (для `recordId.remindAtUnix`); `sys.` зарезервирован и недоступен записи.
   Иdi сценариев/узлов остаются строгими §3.2 (нижний регистр, без `.`).
4. **Нормализация snapshotHash:** canonical-JSON сортирует ключи объектов
   рекурсивно и дополнительно сортирует массив верхнего уровня `nodes[]`
   (§3.1: «порядок не значим» → перестановка узлов не «протухляет» кнопки).
   Прочие массивы (`rows`, `branches`) значимы — не сортируются.
5. **`E02x` из §8.3 конкретизирован как `E021`** (пропущенное обязательное поле /
   неверный тип / значение вне лимита) с точным `fieldPath`.
6. **`visitsCount` в примере §11 никто не пишет** — встроенная sink `booking`
   считает только `recordId.remindAtUnix`. Хост может дополнять переменные через
   `RecordResult.SetVars` (там же можно посчитать визиты). В E2E-тесте ветка
   `is-returning` поэтому всегда идёт в `else` — контрактно корректно.
7. **`sys.now.date` — UTC-дата** (в §4 так и оговорено для v1 — не отклонение,
   фиксируем, т.к. `Booking:TimeZoneId` появится позже).

## 5. Диагностика и лимиты

Предупреждения рантайма: `W121` (недостижимый узел), `W221` (бюджет шагов),
`W522` (таймаут regex 100 мс = невалид), `W531` (пустой контакт / таймаут без
`onTimeout`), `W541` (resume мёртвой/истёкшей сессии после reminder), `W5xx`
(устаревшая кнопка). Жёсткие потолки движка (§5.4): шаги ≤ 200, хопы ≤ 30,
TTL ≤ 1440 мин, узлов ≤ 300, файл ≤ 512 КБ, текст ≤ 4000, кнопки ≤ 7/ряд,
payload ≤ 1024 Б — проверяются валидатором (`E0xx/E2xx/E3xx`).

## 6. Тесты

`tests/MaxBotKit.Tests/Scenarios/` — полностью офлайн (fake `IMaxBotApi`,
подменяемый `TimeProvider`, temp-каталоги): парсер/валидатор по каждому E-коду,
E2E-диалог примера §11 (D2: record + reminder `due = startUnix − 86400`,
доставка ровно один раз), retry/onFail вопроса (D6), контакт/onSkip/таймаут
захвата (D7), budgets шагов/хопов (D9/D10), тост устаревшей кнопки, hot-reload
(D3/D4/D12, E003, удалённый файл), идемпотентность напоминаний при «рестарте» (D8).
