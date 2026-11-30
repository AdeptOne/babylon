# Healthcheck MaxBotKit (операционный инструмент)

Еженедельная (по пингу капитана) проверка двух вещей:

1. **[A] OpenAPI-дрейф** — официальный OpenAPI MAX Bot API
   ([max-messenger/api-schema](https://github.com/max-messenger/api-schema),
   master, `schema.yaml`) сверяется с контрактом клиента MaxBotKit
   (`expected/contract.json`): все эндпоинты, query-параметры и поля body,
   которые кит шлёт, плюс inbound-схемы, которые парсит. Удаление чего-либо из
   ожидаемого — **RED** (молчаливый breaking change MAX); появление нового —
   **YELLOW** (дрейф, клиент не сломан).
2. **[B] Smoke `GET /me`** — живой запрос к `platform-api2.max.ru` с токеном
   бота: TLS (корень Минцифры) + валидность токена.

## Запуск

```bash
# полная проверка (токен из env):
MAX_BOT_TOKEN="<токен>" python3 ops/healthcheck/healthcheck.py

# только сверка OpenAPI (без токена/сети к MAX):
python3 ops/healthcheck/healthcheck.py --skip-me

# офлайн: с локальной копией схемы:
python3 ops/healthcheck/healthcheck.py --spec-file /path/schema.yaml --skip-me

# конфиг бота как источник токена/CA/BaseUrl:
python3 ops/healthcheck/healthcheck.py --config /path/appsettings.json

# принять актуальный spec как новый базовый контракт (после ревью дрейфа):
python3 ops/healthcheck/healthcheck.py --update-snapshot
```

Зависимости: `python3` + `PyYAML` (`python3 -m pip install pyyaml`), интернет
до GitHub (ступень A) и до MAX (ступень B).

### Exit-коды и рапорт

| Код | Значение |
|---|---|
| 0 | GREEN или YELLOW — клиент не сломан |
| 1 | RED — breaking в OpenAPI или `/me` упал (токен/TLS/сеть) |
| 2 | окружение: нет PyYAML/файлов/сети до GitHub |

Последняя строка — `РАПОРТ: …` — и есть то, что уходит в еженедельный
отчёт: «зелено/сломалось + что делать».

## TLS: порядок выбора CA-бандла

Сервер MAX подписан корнём Минцифры; бандл берётся в этом порядке:

1. `--ca-bundle <pem>` (явно);
2. env `MAXBOT_CA_BUNDLE`;
3. `MaxBot:CaCertificates:Path` из `--config` (опция t7, строка или массив —
   первый существующий файл);
4. env `SSL_CERT_FILE`;
5. репозиторный бандл `ops/ca/russian-trusted-root-ca.pem`;
6. системное хранилище (с предупреждением в логе).

Вывод каждой пробы печатается в начале (`TLS: CA-бандл → …`), поэтому в
рапорте всегда видно, чем валидировался TLS.

### О репозиторном корне

`ops/ca/russian-trusted-root-ca.pem` — публичный корень «Russian Trusted Root
CA» (ЦОД Минцифры, RSA, валиден 2022–2032), SHA256
`D2:6D:2D:02:31:B7:C3:9F:92:CC:73:85:12:BA:54:10:35:19:E4:40:5D:68:B5:BD:70:3E:97:88:CA:8E:CF:31`.
Провенанс: получен из открытого архива CT (crt.sh id 6316640888),
криптографически сверен с живой цепью `platform-api2.max.ru`
(`openssl verify -CAfile … -untrusted sub.pem leaf.pem` → OK) 30.11.2026.
Публичные корневые сертификаты ЦС свободно распространяются; файл не секретен.

## Еженедельный протокол (по пингу капитана)

1. `MAX_BOT_TOKEN=… python3 ops/healthcheck/healthcheck.py` (токен — от
   владельца стенда; в репозиторий и логи не попадает).
2. GREEN/YELLOW → рапорт капитану одной строкой (последняя строка скрипта).
3. RED → в рапорте: что сломалось (дрейф OpenAPI / токен / TLS), первая
   гипотеза и план починки. При breaking-дрейфе: ревью diffs → патч клиента
   (инженер) → `--update-snapshot` только после принятия нового контракта.
4. YELLOW-дрейфы копим: новые пути/поля — кандидаты в фичи (webhook, uploads,
   команды — уже видны в spec).
