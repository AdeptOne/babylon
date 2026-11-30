# Релиз MaxBotKit Starter Kit

Релиз = **тег `vX.Y.Z`** + **архив `release/MaxBotKit-X.Y.Z.zip`**.
Пуш (remote, MR, NuGet-фид) — только по команде владельца; локально
коммитить и тебить можно в любой момент.

Полный операционный чек-лист (включая листинги Digiseller/Sponsr) —
[ops/release-checklist.md](../ops/release-checklist.md).

## Как собрать релиз (шаг за шагом)

```bash
# 1. Версия: единая для всего решения — в Directory.Build.props (<Version>).
# 2. Чистое дерево, зелёный билд и тесты:
dotnet build MaxBotKit.sln -warnaserror
dotnet test  MaxBotKit.sln

# 3. Пакеты:
dotnet pack src/MaxBotKit/MaxBotKit.csproj -c Release -o packages
dotnet pack templates/MaxBotKit.Templates/MaxBotKit.Templates.csproj -c Release -o packages

# 4. Проверить шаблон (в песочнице — перенаправить HOME, см. заметки):
dotnet new install packages/MaxBotKit.Templates.<ver>.nupkg
dotnet new maxbot-bot -o /tmp/verify-bot        # сгенерировать и dotnet build там
dotnet new uninstall MaxBotKit.Templates

# 5. Архив (см. «Состав архива» ниже) — складывается вручную из gitignored-
#    кэша .nuget-packages не используется; исходники берутся из дерева.
#    Чистый nuget.config в корень архива (локальный фид packages/ + nuget.org).

# 6. Коммит релизных файлов + тег:
git add <файлы релиза>
git commit -m "MaxBotKit vX.Y.Z: <что изменилось>"
git tag vX.Y.Z
```

## Состав архива MaxBotKit-1.0.0.zip (официальный манифест)

Корневая папка архива: `MaxBotKit-1.0.0/`. Всё, что продаётся — внутри;
ничего лишнего (никаких `.git`, `bin/`, `obj/`, секретов, machine-specific конфигов).

| Путь в архиве | Что это |
|---|---|
| `README.md` | Продуктовый README: quick start, состав, лицензия |
| `RELEASE-NOTES.md` | Что в версии 1.0.0, как установить шаблон и запускать ботов |
| `LICENSE` | MIT |
| `nuget.config` | Чистый: `nuget.org` + локальный фид `packages/` (MaxBotKit резолвится офлайн) |
| `MaxBotKit.sln` | Решение: библиотека + оба примера + оба тестовых проекта + шаблон |
| `Directory.Build.props` | Общие параметры сборки (TFM net8.0, Version, warnings-as-errors) |
| `packages/MaxBotKit.1.0.0.nupkg` | Библиотека (60 КБ): поллинг, REST, клавиатуры, callbacks, state machine, DI, CA-бандлы |
| `packages/MaxBotKit.Templates.1.0.0.nupkg` | Шаблон `dotnet new maxbot-bot` (13 КБ) |
| `src/MaxBotKit/` | Исходники библиотеки (~20 файлов) |
| `templates/MaxBotKit.Templates/` | Исходники шаблона (csproj + content/maxbot-bot) |
| `examples/EchoBot/` | Эхо-бот ~120 строк: команды, клавиатуры, счётчик в state machine |
| `examples/BookingBot/` | Вертикаль «запись клиентов + напоминания» (EF Core SQLite + Hangfire) |
| `tests/MaxBotKit.Tests/` | 64 офлайн-теста ядра (мок HTTP, openssl-PKI для CA-тестов) |
| `tests/BookingBot.Tests/` | 41 офлайн-тест вертикали (fake IMaxBotApi + in-memory SQLite) |
| `certs/russian-trusted-root-ca.pem` | Публичный корень ЦС «Russian Trusted Root CA» (ЦОД Минцифры, RSA, 2022–2032) — TLS в РФ из коробки: SHA256 `D2:6D:2D:02:31:B7:C3:9F:92:CC:73:85:12:BA:54:10:35:19:E4:40:5D:68:B5:BD:70:3E:97:88:CA:8E:CF:31`, сверен с живой цепью platform-api2.max.ru |
| `docs/api-tour.md` | API-тур библиотеки с рабочими примерами |
| `docs/booking-bot.md` | Документация вертикали: демо-скрипт, настройки, production-заметки |

**Не входит в архив** (сознательно): `ops/` (внутренний операционный
инструментарий: healthcheck, релизный чек-лист, рабочая копия CA-бандла),
`docs/market-research.md` (внутренняя аналитика), `docs/support-base.md`
(внутренняя база ответов), `.agent-teams/`, dev-кэши `.nuget-packages/`,
`.nuget-http-cache/`, machine-specific корневой `nuget.config`,
`appsettings.Local.json` (и так gitignored), любые токены
(в примерах `BotToken: ""`).

Объём: ~250–400 КБ zip.

## Правила

- **Версия**: одна на всё (Directory.Build.props); тег всегда `v` + версия.
- **Секреты**: в архив не попадают; grep по `Token/Secret/Password` перед упаковкой.
- **Состав**: т5 (карточка Digiseller) сверяется именно с этой таблицей;
  изменили состав — обновляем таблицу в том же коммите.
- **Проверка офлайн**: архив должен собираться без интернета
  (локальный фид `packages/` + кэш зависимостей из nuget.org при первом
  restore примеров — для полной офлайн-сборки кэш нужно разогреть:
  `dotnet restore MaxBotKit.sln`).
