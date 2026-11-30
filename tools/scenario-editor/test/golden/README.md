# golden/ — эталонные трассы C#-движка (анти-дрейф предпросмотра)

Это не данные редактора, а **контракт**: каждый файл выдал настоящий
`MaxBotKit.Scenarios.ScenarioEngine` (тот же код, что в проде), а зеркало предпросмотра
(`src/engine/`) обязано воспроизвести шаг за шагом всё наблюдаемое.

## Как перегенерировать

```bash
MAXBOTKIT_GOLDEN=1 dotnet test tests/MaxBotKit.Tests
```

Без переменной `MAXBOTKIT_GOLDEN` тест-писатель — no-op: обычный `dotnet test` ничего не
читает и не пишет. Генерация детерминирована: повторный прогон даёт побайтово те же файлы
(`git diff --stat tools/scenario-editor/test/golden` — пусто).

## Формат трассы (`traceFormat: maxbotkit-golden-trace/1`)

* `scenario` — файл сценария как есть; `snapshot.hash8` — первые 8 hex канонического
  SHA-256, те же, что едут в payload каждого кнопки.
* `clock.startUnix` — часы движка на начало трассы (`MutableTimeProvider`, фиксированные).
  Зеркалу нужно стартовать с того же `nowUnix`, иначе разойдутся `dueUnix` и `captureDue`.
* `steps[].do.kind`: `start` | `text` | `contact` | `press` (ряд/колонка клавиатуры
  последнего сообщения; распознанный `payload` приложен) | `scan` (сдвинуть часы на
  `advanceSeconds` и вызвать `ScanDueAsync`) | `raw` (низкий уровень — смысл в `note`).
* `steps[].expect` — **абсолютное** состояние после шага: `sent` (тексты + ряды кнопок с
  полными `payload`), `answers` (тосты на callback), `session` (`null` = сессия закрыта),
  `records`, `reminders`.
* `bookingFixture` — данные эталонного booking-провайдера, которыми движок строил
  динамические клавиатуры.

## Что замаскировано и почему

| Маска | Причина |
|---|---|
| `<recordId:N>` | id записей — `Guid.NewGuid()` во встроенном booking-sink |
| `<utc-today>` | `sys.now.date` и `FormatDate` берут РЕАЛЬНЫЙ `DateTime.UtcNow`, а не инжектированные часы: без маски трасса протухала бы на следующий день |
| не маскируется | `recordId.remindAtUnix`, `dueUnix`, ключи напоминаний `{scenario}:{sessionKey}:{node}`, `hash8` в payload — зеркало обязано вычислить это само |

## История расхождений (зафиксировано трассами)

* **ИСПРАВЛЕНО (t29):** `condition.op = "in"` с **массивом** в `value` в C#-движке не
  матчился вообще: скалярный `expected` вычислялся только из string/number/bool, для
  массива получался `null`, и guard `if (actual is null || expected is null) return false`
  выходил раньше `case "in"`. Трасса `condition-else.json` (t27) вскрыла расхождение с
  доком §7.5. Фикс: матчинг массива (ordinal) выполняется до guard'а; скалярный `value`
  у `in` отвергается валидатором (E132 «in requires an array value») — скалярная ветка
  движка оборонительная.
  Док == движок == TS-зеркало == трасса: `team` уходит по ветке `s-team`.

* Расхождений док↔движок, требующих копирования бага в зеркало, на сейчас **нет**.

## Трассы

| Файл | Что закреплено |
|---|---|
| `booking-11.json` | официальный пример §11 целиком: все 9 типов узлов, динамические меню, record + reminder |
| `question-retries.json` | все 4 текста причин отказа `question` + `onFail` после `maxRetries` |
| `capture-onskip.json` | `onSkip` и success-исход `next` по карточке контакта |
| `capture-noskip.json` | 2 переспроса и закрытие без `onSkip` |
| `capture-timeout.json` | `timeoutMinutes` → `onTimeout` через скан |
| `condition-else.json` | ветки, `else`, нечисловой `gt`, `in`, `exists` |
| `budget-hops.json`, `budget-steps.json` | `TooLongText` + закрытие сессии по hops/steps |
| `payload-protocol.json` | полные `sb1:` payload, чужой/битый/stale callback |
| `reminder-delivery.json` | доставка сканом, resume по `then`, идемпотентность |
