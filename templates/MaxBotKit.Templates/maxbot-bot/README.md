# MAX bot (MaxBotKit)

Минимальный рабочий бот для MAX на базе библиотеки **MaxBotKit** (.NET 8):
long polling, команды `/start` `/help`, эхо, inline-клавиатура и callback
с toast-уведомлением.

## Запуск

1. Получите токен: [MAX для бизнеса](https://business.max.ru/self) →
   **Чат-боты → ваш бот → ⋮ → Настройки**.
2. Передайте токен (любым способом):

   ```bash
   export MAX_BOT_TOKEN="<ваш токен>"
   # или в appsettings.json: { "MaxBot": { "BotToken": "<токен>" } }
   ```

3. Запустите:

   ```bash
   dotnet run
   ```

   `Logged in as @your_bot …` — бот в сети, напишите ему в MAX.

> Если HTTPS-запрос падает с `RemoteCertificateChainErrors`: сервер MAX
> подписан корнем Минцифры — добавьте бандл в `MaxBot:CaCertificates:Path`
> (см. README стартового комплекта, раздел «TLS в РФ: корень Минцифры»).

## Что дальше

- `Program.cs` — вся логика в одном файле, заменяйте эхо на свою.
- Клавиатуры: `Keyboard.Builder()`, `Button.Callback/Link/...`.
- Диалоги и состояние: `DialogStateMachine` (раздел API-тура в доках комплекта).
- Полный пример с состоянием и счётчиком кнопок — `examples/EchoBot` в комплекте.
