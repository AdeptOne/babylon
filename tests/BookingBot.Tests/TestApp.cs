using MaxBotKit;
using MaxBotKit.Dialogs;
using MaxBotKit.Examples.BookingBot.Bot;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Scheduling;
using MaxBotKit.Protocol;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

/// <summary>
/// Full in-memory test harness: a real EF Core store over an open in-memory SQLite connection,
/// the real flow/router/state machine, fake MAX API and a settable clock.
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

    public TestApp(Action<BookingOptions>? tweakBooking = null, DateTimeOffset? now = null)
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        Store = new EfBookingStore(new SingleConnectionDbContextFactory(_connection));
        Store.EnsureCreatedAsync().GetAwaiter().GetResult();

        Booking = new BookingOptions
        {
            BusinessName = "Тест-барбершоп",
            TimeZoneId = "UTC",
            OpenTime = "09:00",
            CloseTime = "18:00",
            SlotStepMinutes = 60,
            MinLeadMinutes = 30,
            ReminderHoursBefore = 3,
            MaxDaysAhead = 14,
            DemoMode = true,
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
            },
        };

        Clock = new MutableTimeProvider(now ?? BaseNow);
        Api = new FakeMaxBotApi();
        Dialogs = new DialogStateMachine();
        Flow = new BookingFlow(Api, Store, Dialogs, Booking, Catalog, Clock, NullLogger<BookingFlow>.Instance);
        Reminders = new ReminderService(Api, Store, Booking, Catalog, Clock, NullLogger<ReminderService>.Instance);
        Router = new UpdateRouter();
        Flow.RegisterOn(Router);
    }

    public FakeMaxBotApi Api { get; }

    public EfBookingStore Store { get; }

    public BookingFlow Flow { get; }

    public ReminderService Reminders { get; }

    public DialogStateMachine Dialogs { get; }

    public UpdateRouter Router { get; }

    public MutableTimeProvider Clock { get; }

    public BookingOptions Booking { get; }

    public CatalogOptions Catalog { get; }

    // ─── driving the bot ─────────────────────────────────────────────────────────────

    public Task SendTextAsync(long userId, string text) =>
        Router.RouteAsync(TextUpdate(userId, text), CancellationToken.None, throwOnHandlerError: true);

    /// <summary>Simulates a button press using one of the payloads the user currently sees.</summary>
    public Task PressAsync(string payload, long actorUserId = CustomerId, string firstName = "Иван", string lastName = "Петров") =>
        Router.RouteAsync(CallbackUpdate(payload, actorUserId, firstName, lastName), CancellationToken.None, throwOnHandlerError: true);

    public Task PressCurrentAsync(string payloadPrefix, long actorUserId = CustomerId) =>
        PressAsync(Api.PayloadStartingWith(payloadPrefix), actorUserId);

    /// <summary>Walks service → master → date → slot → confirm and returns the created booking (pending review).</summary>
    public async Task<Appointment> BookThroughFlowAsync(
        long userId = CustomerId,
        string serviceId = "haircut",
        string masterId = "anna",
        string dateIso = "2026-03-05",
        string slotLabel = "10:00")
    {
        await SendTextAsync(userId, "/book");
        await PressAsync($"svc:{serviceId}", userId);
        await PressAsync($"mst:{serviceId}:{masterId}", userId);
        await PressCurrentAsync($"d:{dateIso}", userId);

        var slotPayload = Api.ButtonsStartingWith("s:")
            .First(b => b.Label == slotLabel)
            .Payload;
        await PressAsync(slotPayload, userId);

        var confirmPayload = Api.PayloadStartingWith("ok:");
        await PressAsync(confirmPayload, userId);

        var active = await Store.ListActiveForCustomerAsync(userId, Clock.GetUtcNow().ToUnixTimeSeconds());
        return Assert.Single(active, a => a.ServiceId == serviceId && a.CustomerUserId == userId);
    }

    /// <summary>Books and admin-confirms (demo mode: the customer presses the admin card).</summary>
    public async Task<Appointment> BookAndConfirmAsync(
        long userId = CustomerId,
        string serviceId = "haircut",
        string masterId = "anna",
        string dateIso = "2026-03-05",
        string slotLabel = "10:00",
        long adminActor = CustomerId)
    {
        var appointment = await BookThroughFlowAsync(userId, serviceId, masterId, dateIso, slotLabel);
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
            CustomerName = "Сеансовый",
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

    public static MessageCreatedUpdate TextUpdate(long userId, string text) => new()
    {
        UpdateType = UpdateType.MessageCreated,
        // Realistic MAX shape for a DM: the recipient of an incoming message is the BOT itself
        // (recipient.user_id = bot), the human is the sender; recipient.chat_id is the dialog id.
        Message = new Message
        {
            Sender = new User { UserId = userId, FirstName = "Тест" },
            Recipient = new Recipient { ChatId = DialogId, ChatType = ChatType.Dialog, UserId = BotId },
            Body = new MessageBody { Mid = Guid.NewGuid().ToString("N"), Text = text },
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

    public static MessageCallbackUpdate CallbackUpdate(string payload, long userId, string firstName, string lastName) => new()
    {
        UpdateType = UpdateType.MessageCallback,
        Callback = new Callback
        {
            CallbackId = "cb-" + Guid.NewGuid().ToString("N"),
            Payload = payload,
            User = new User { UserId = userId, FirstName = firstName, LastName = lastName },
        },
    };

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

    private sealed class SingleConnectionDbContextFactory(SqliteConnection connection) : IDbContextFactory<BookingDbContext>
    {
        public BookingDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<BookingDbContext>().UseSqlite(connection).Options);

        public Task<BookingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
