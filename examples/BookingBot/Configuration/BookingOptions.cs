namespace MaxBotKit.Examples.BookingBot.Configuration;

/// <summary>
/// Business settings for the booking vertical. Bound from the <c>Booking</c> configuration section.
/// </summary>
public sealed class BookingOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Booking";

    /// <summary>Display name of the business (shown in greetings and reminders).</summary>
    public string BusinessName { get; set; } = "Барбершоп «Топор»";

    /// <summary>Free-form "about us" text shown by /about.</summary>
    public string About { get; set; } =
        "Работаем ежедневно 9:00–20:00.\nАдрес: г. Москва, ул. Примерная, д. 1.\nЗапись — прямо в чате, напомним за 3 часа.";

    /// <summary>Windows/IANA time zone id the business operates in (slots are shown in local time).</summary>
    public string TimeZoneId { get; set; } = "Europe/Moscow";

    /// <summary>How many hours before the appointment the reminder is sent.</summary>
    public int ReminderHoursBefore { get; set; } = 3;

    /// <summary>Daily opening time ("HH:mm", local business time).</summary>
    public string OpenTime { get; set; } = "09:00";

    /// <summary>Daily closing time ("HH:mm", local business time).</summary>
    public string CloseTime { get; set; } = "20:00";

    /// <summary>Minimum lead time: a slot must start at least this many minutes after "now".</summary>
    public int MinLeadMinutes { get; set; } = 30;

    /// <summary>Grid step between candidate slot starts, minutes.</summary>
    public int SlotStepMinutes { get; set; } = 30;

    /// <summary>How many calendar days ahead the date picker may look.</summary>
    public int MaxDaysAhead { get; set; } = 14;

    /// <summary>
    /// Demo mode: when no administrator ids are configured, every user may press the admin buttons,
    /// so a single person can test the full flow. Disabled automatically once <see cref="AdminUserIds"/> has entries.
    /// </summary>
    public bool DemoMode { get; set; } = true;

    /// <summary>MAX user ids of administrators who receive booking requests and confirm them.</summary>
    public List<long> AdminUserIds { get; set; } = new();

    /// <summary>Database provider for this demo: "sqlite". "npgsql" documents the production path (see README).</summary>
    public string Provider { get; set; } = "sqlite";

    /// <summary>SQLite file path used when <see cref="ConnectionString"/> is not set.</summary>
    public string DatabasePath { get; set; } = "bookingbot.db";

    /// <summary>Explicit connection string override (e.g. "Data Source=/var/lib/booking/app.db").</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Resolves <see cref="TimeZoneId"/>; throws <see cref="BookingConfigurationException"/> for unknown ids.</summary>
    public TimeZoneInfo GetTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new BookingConfigurationException($"Booking:TimeZoneId '{TimeZoneId}' is not a known time zone.");
        }
    }

    /// <summary>Parses <see cref="OpenTime"/> as minutes since local midnight.</summary>
    public int GetOpenMinutes() => ParseMinutes(OpenTime, nameof(OpenTime));

    /// <summary>Parses <see cref="CloseTime"/> as minutes since local midnight.</summary>
    public int GetCloseMinutes() => ParseMinutes(CloseTime, nameof(CloseTime));

    /// <summary><c>true</c> when the user may press administrator buttons.</summary>
    public bool IsAdmin(long userId) =>
        AdminUserIds.Contains(userId) || (DemoMode && AdminUserIds.Count == 0);

    /// <summary><c>true</c> when admin request cards must be sent to a demo participant (the customer themselves).</summary>
    public bool SendsAdminCardsToCustomersInDemo(long actorUserId) =>
        DemoMode && AdminUserIds.Count == 0;

    /// <summary>Throws when the configuration cannot produce a working schedule.</summary>
    public void Validate()
    {
        _ = GetTimeZone();
        var open = GetOpenMinutes();
        var close = GetCloseMinutes();
        if (open >= close)
        {
            throw new BookingConfigurationException($"Booking:OpenTime ({OpenTime}) must be before Booking:CloseTime ({CloseTime}).");
        }

        if (SlotStepMinutes is < 5 or > 240)
        {
            throw new BookingConfigurationException("Booking:SlotStepMinutes must be between 5 and 240.");
        }

        if (ReminderHoursBefore is < 0 or > 72)
        {
            throw new BookingConfigurationException("Booking:ReminderHoursBefore must be between 0 and 72.");
        }

        if (MinLeadMinutes is < 0 or > 24 * 60)
        {
            throw new BookingConfigurationException("Booking:MinLeadMinutes must be between 0 and 1440.");
        }

        if (MaxDaysAhead is < 1 or > 60)
        {
            throw new BookingConfigurationException("Booking:MaxDaysAhead must be between 1 and 60.");
        }

        if (string.IsNullOrWhiteSpace(BusinessName))
        {
            throw new BookingConfigurationException("Booking:BusinessName must not be empty.");
        }

        if (!string.Equals(Provider, "sqlite", StringComparison.OrdinalIgnoreCase))
        {
            throw new BookingConfigurationException(
                $"Booking:Provider '{Provider}' is not enabled in this demo build. " +
                "SQLite is wired out of the box; see docs/booking-bot.md «Production-заметки» for the one-line " +
                "Postgres switch (add Npgsql.EntityFrameworkCore.PostgreSQL and handle Provider=\"npgsql\").");
        }
    }

    private static int ParseMinutes(string value, string setting)
    {
        var parts = value.Split(':');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], out var hours) || hours is < 0 or > 23 ||
            !int.TryParse(parts[1], out var minutes) || minutes is < 0 or > 59)
        {
            throw new BookingConfigurationException($"Booking:{setting} '{value}' is not a \"HH:mm\" time.");
        }

        return (hours * 60) + minutes;
    }
}

/// <summary>Thrown for unusable booking configuration (bad time zone, inverted hours, …).</summary>
public sealed class BookingConfigurationException(string message) : Exception(message);
