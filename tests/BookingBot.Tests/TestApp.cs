using MaxBotKit;
using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Protocol;
using MaxBotKit.Scenarios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// Full in-memory harness of the no-code showcase: a real EF Core store over an open in-memory
/// SQLite connection, the REAL <see cref="ScenarioEngine"/> running the shipping
/// <c>scenario.json</c> (copied to a temp directory so hot-reload tests can edit it), the host
/// business side (data provider, record sink, admin flow, dispatcher), a fake MAX API and a
/// settable clock. No dialog copy appears in this file — assertions reference scenario texts.
/// </summary>
public sealed class TestApp : IAsyncDisposable
{
    public const long CustomerId = 101;
    public const long OtherUserId = 202;

    /// <summary>The bot's own id: in real MAX dialogs incoming messages have recipient.user_id = bot.</summary>
    public const long BotId = 900;

    /// <summary>Dialog id (recipient.chat_id / bot_started.chat_id) — NOT a user id.</summary>
    public const long DialogId = 800;

    /// <summary>Wed 2026-03-04 06:00 UTC — 09:00 in the UTC test zone (business opens at 09:00).</summary>
    public static readonly DateTimeOffset BaseNow = new(2026, 3, 4, 6, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly string _tempRoot;

    private TestApp(Action<BookingOptions>? tweakBooking, DateTimeOffset? now, string? dataDir)
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "bookingbot-tests-" + Guid.NewGuid().ToString("N"));
        ScenarioDir = Path.Combine(_tempRoot, "scenario");
        Directory.CreateDirectory(ScenarioDir);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "scenario.json"), ScenarioFilePath);

        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        Store = new EfBookingStore(new SingleConnectionDbContextFactory(_connection));
        Store.EnsureCreatedAsync().GetAwaiter().GetResult();

        Booking = new BookingOptions
        {
            BusinessName = "Test barbershop",
            TimeZoneId = "UTC",
            OpenTime = "09:00",
            CloseTime = "18:00",
            SlotStepMinutes = 60,
            MinLeadMinutes = 30,
            MaxDaysAhead = 14,
            DemoMode = true,
            ScenarioPath = ScenarioFilePath,
            ScenarioDataPath = dataDir ?? Path.Combine(_tempRoot, "data"),
        };
        tweakBooking?.Invoke(Booking);

        Catalog = new CatalogOptions
        {
            Masters =
            {
                new MasterDefinition { Id = "anna", Name = "Анна" },
                new MasterDefinition { Id = "pavel", Name = "Павел" },
            },
            Services =
            {
                new ServiceDefinition { Id = "haircut", Title = "Стрижка", Emoji = "✂️", PriceRub = 1500, DurationMinutes = 45, MasterIds = { "anna", "pavel" } },
                new ServiceDefinition { Id = "beard", Title = "Борода", Emoji = "🪒", PriceRub = 900, DurationMinutes = 30, MasterIds = { "pavel" } },
                new ServiceDefinition { Id = "complex", Title = "Стрижка + борода", Emoji = "💈", PriceRub = 2100, DurationMinutes = 75, MasterIds = { "anna", "pavel" } },
            },
        };

        Clock = new MutableTimeProvider(now ?? BaseNow);
        Api = new FakeMaxBotApi();
        Strings = new ScenarioStrings(ScenarioFilePath);
        Source = new FileScenarioSource(new[] { ScenarioDir });

        Engine = new ScenarioEngine(
            Source,
            Api,
            new ScenarioEngineOptions
            {
                TimeProvider = Clock,
                DataDirectory = Booking.ScenarioDataPath,
                MenuProviders = [new BookingMenuProvider(new BookingDataProvider(Store, Catalog, Booking, Clock))],
                RecordSinks = [new BookingRecordSink(Api, Store, Catalog, Booking, Strings, Clock)],
                StaleButtonToast = Strings.Get("text.staleButton"),
                StartHintText = Strings.Get("text.startHint"),
                ReloadingText = Strings.Get("text.reloading"),
                TooLongText = Strings.Get("text.tooLong"),
            });

        Admin = new AdminFlow(Api, Store, Booking, Catalog, Strings);
        Dispatcher = new BotDispatcher(Engine, Admin, Api, Strings);
        Router = new UpdateRouter();
        Dispatcher.RegisterOn(Router);
    }

    /// <summary>Builds the harness and starts the hot-reload source (watcher + poller).</summary>
    public static async Task<TestApp> CreateAsync(
        Action<BookingOptions>? tweakBooking = null,
        DateTimeOffset? now = null,
        string? dataDir = null)
    {
        var app = new TestApp(tweakBooking, now, dataDir);
        await app.Source.StartAsync();
        return app;
    }

    public FakeMaxBotApi Api { get; }

    public EfBookingStore Store { get; }

    public ScenarioEngine Engine { get; }

    public FileScenarioSource Source { get; }

    public ScenarioStrings Strings { get; }

    public AdminFlow Admin { get; }

    public BotDispatcher Dispatcher { get; }

    public UpdateRouter Router { get; }

    public MutableTimeProvider Clock { get; }

    public BookingOptions Booking { get; }

    public CatalogOptions Catalog { get; }

    /// <summary>Temp directory holding the editable copy of scenario.json (hot-reload playground).</summary>
    public string ScenarioDir { get; }

    public string ScenarioFilePath => Path.Combine(ScenarioDir, "scenario.json");

    /// <summary>Durable engine journals (records/reminders/sessions); shared across "restarts" in tests.</summary>
    public string DataDir => Booking.ScenarioDataPath;

    // ─── driving the bot ─────────────────────────────────────────────────────────────

    public Task SendTextAsync(long userId, string text) =>
        Router.RouteAsync(TextUpdate(userId, text), CancellationToken.None, throwOnHandlerError: true);

    public Task SendContactAsync(long userId, string phone) =>
        Router.RouteAsync(ContactUpdate(userId, phone), CancellationToken.None, throwOnHandlerError: true);

    /// <summary>Simulates a button press using one of the payloads the user currently sees.</summary>
    public Task PressAsync(string payload, long actorUserId = CustomerId) =>
        Router.RouteAsync(CallbackUpdate(payload, actorUserId), CancellationToken.None, throwOnHandlerError: true);

    /// <summary>
    /// Presses the visible button whose label equals (preferred) or contains <paramref name="fragment"/>.
    /// Labels are the exact strings of scenario.json — tests never invent bot copy.
    /// </summary>
    public async Task PressLabelAsync(string fragment, long actorUserId = CustomerId)
    {
        var keyboard = Api.CurrentKeyboard;
        var button = keyboard.FirstOrDefault(b => b.Label == fragment)
            ?? keyboard.FirstOrDefault(b => b.Label.Contains(fragment, StringComparison.Ordinal))
            ?? throw new Xunit.Sdk.XunitException(
                $"No visible button matches \"{fragment}\". Current keyboard: [{string.Join(" | ", keyboard.Select(b => b.Label))}]");
        await PressAsync(button.Payload, actorUserId);
    }

    /// <summary>The one-minute Hangfire tick, wired straight to the engine.</summary>
    public Task ScanDueAsync() => Engine.ScanDueAsync();

    /// <summary>Walks the scenario chat (start → service → master → date → slot → confirm → name → phone)
    /// and returns the created appointment (pending review).</summary>
    public async Task<Appointment> BookThroughFlowAsync(
        long userId = CustomerId,
        string serviceLabel = "✂️ Стрижка —",
        string masterLabel = "👤 Анна",
        string dateFragment = "05.03",
        string slotLabel = "🕒 10:00",
        string customerName = "Иван Петров")
    {
        await SendTextAsync(userId, "/start");
        await PressLabelAsync("🗓 Записаться", userId);
        await PressLabelAsync(serviceLabel, userId);
        await PressLabelAsync(masterLabel, userId);
        await PressLabelAsync(dateFragment, userId);
        await PressLabelAsync(slotLabel, userId);
        await PressLabelAsync("✅ Подтвердить запись", userId);
        await SendTextAsync(userId, customerName);
        await SendContactAsync(userId, "+79991234567");

        var active = await Store.ListActiveForCustomerAsync(userId, Clock.GetUtcNow().ToUnixTimeSeconds());
        return Assert.Single(active, a => a.CustomerUserId == userId);
    }

    /// <summary>Books and admin-confirms (demo mode: the customer presses the admin card).</summary>
    public async Task<Appointment> BookAndConfirmAsync(
        long userId = CustomerId,
        string dateFragment = "05.03",
        string slotLabel = "🕒 10:00",
        long adminActor = CustomerId)
    {
        var appointment = await BookThroughFlowAsync(userId, dateFragment: dateFragment, slotLabel: slotLabel);
        await PressAsync($"adm:ok:{appointment.Id}", adminActor);
        var reloaded = await Store.FindAsync(appointment.Id);
        Assert.NotNull(reloaded);
        return reloaded!;
    }

    /// <summary>Seeds a booking directly in the store (bypasses the dialog).</summary>
    public async Task<Appointment> SeedAsync(
        AppointmentStatus status = AppointmentStatus.Confirmed,
        long? startUnix = null,
        long customerUserId = CustomerId,
        string serviceId = "haircut",
        string masterId = "anna",
        bool reminderSent = false)
    {
        var appointment = new Appointment
        {
            CustomerUserId = customerUserId,
            CustomerName = "Session User",
            ServiceId = serviceId,
            MasterId = masterId,
            StartUnix = startUnix ?? Clock.GetUtcNow().ToUnixTimeSeconds() + (5 * 3600),
            DurationMinutes = Catalog.FindService(serviceId)!.DurationMinutes,
            Status = status,
            CreatedAtUnix = Clock.GetUtcNow().ToUnixTimeSeconds(),
            ReminderSent = reminderSent,
        };
        await Store.AddAsync(appointment);
        return appointment;
    }

    // ─── MAX update fixtures (realistic DM shapes) ─────────────────────────────────

    public static MessageCreatedUpdate TextUpdate(long userId, string text) => new()
    {
        UpdateType = UpdateType.MessageCreated,
        // Realistic MAX shape for a DM: the recipient of an incoming message is the BOT itself
        // (recipient.user_id = bot), the human is the sender; recipient.chat_id is the dialog id.
        Message = new Message
        {
            Sender = new User { UserId = userId, FirstName = "Тест" },
            Recipient = new Recipient { ChatId = DialogId, ChatType = ChatType.Dialog, UserId = BotId },
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Body = new MessageBody { Mid = Guid.NewGuid().ToString("N"), Text = text },
        },
    };

    public static MessageCreatedUpdate ContactUpdate(long userId, string phone) => new()
    {
        UpdateType = UpdateType.MessageCreated,
        Message = new Message
        {
            Sender = new User { UserId = userId, FirstName = "Тест" },
            Recipient = new Recipient { ChatId = DialogId, ChatType = ChatType.Dialog, UserId = BotId },
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Body = new MessageBody
            {
                Mid = Guid.NewGuid().ToString("N"),
                Attachments = new[]
                {
                    new Attachment
                    {
                        Type = "contact",
                        RawPayload = System.Text.Json.JsonDocument
                            .Parse($$"""{ "type": "contact", "payload": { "max_info": { "phone": "{{phone}}" } } }""")
                            .RootElement.Clone(),
                    },
                },
            },
        },
    };

    public static BotStartedUpdate StartUpdate(long userId) => new()
    {
        UpdateType = UpdateType.BotStarted,
        ChatId = DialogId,
        User = new User { UserId = userId, FirstName = "Тест" },
    };

    /// <summary>Simulates pressing "Start" in the dialog.</summary>
    public Task StartBotAsync(long userId = CustomerId) =>
        Router.RouteAsync(StartUpdate(userId), CancellationToken.None, throwOnHandlerError: true);

    public static MessageCallbackUpdate CallbackUpdate(string payload, long userId) => new()
    {
        UpdateType = UpdateType.MessageCallback,
        Callback = new Callback
        {
            CallbackId = "cb-" + Guid.NewGuid().ToString("N"),
            Payload = payload,
            User = new User { UserId = userId, FirstName = "Иван", LastName = "Петров" },
        },
    };

    /// <summary>Applies an edit to the live scenario file and forces the source to re-read it.</summary>
    public void EditScenario(Func<string, string> edit)
    {
        File.WriteAllText(ScenarioFilePath, edit(File.ReadAllText(ScenarioFilePath)));
        Source.Refresh();
    }

    public async ValueTask DisposeAsync()
    {
        Source.Dispose();
        await _connection.DisposeAsync();
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: temp litter is acceptable, locked SQLite journals are not a test failure.
        }
    }

    private sealed class SingleConnectionDbContextFactory(SqliteConnection connection) : IDbContextFactory<BookingDbContext>
    {
        public BookingDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<BookingDbContext>().UseSqlite(connection).Options);

        public Task<BookingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
