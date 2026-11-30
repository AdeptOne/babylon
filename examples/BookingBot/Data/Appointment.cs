namespace MaxBotKit.Examples.BookingBot.Data;

/// <summary>Lifecycle of a booking.</summary>
public enum AppointmentStatus
{
    /// <summary>Created by a customer, waiting for administrator confirmation.</summary>
    PendingReview = 0,

    /// <summary>Confirmed by an administrator; reminders fire for such bookings.</summary>
    Confirmed = 1,

    /// <summary>Cancelled by the customer (or an administrator).</summary>
    Cancelled = 2,

    /// <summary>Declined by an administrator.</summary>
    Declined = 3,

    /// <summary>The appointment time has passed (auto-completed by the scheduler).</summary>
    Completed = 4,
}

/// <summary>
/// A single booking. All times are stored as <see cref="long"/> Unix seconds (UTC) —
/// provider-agnostic (SQLite today, PostgreSQL tomorrow) with no DateTime/Kind surprises.
/// </summary>
public sealed class Appointment
{
    /// <summary>Stable identifier (guid, no dashes) used in button payloads.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>MAX user id of the customer.</summary>
    public long CustomerUserId { get; set; }

    /// <summary>Customer display name at booking time.</summary>
    public string CustomerName { get; set; } = string.Empty;

    /// <summary>Service id from the catalog.</summary>
    public string ServiceId { get; set; } = string.Empty;

    /// <summary>Master id from the catalog.</summary>
    public string MasterId { get; set; } = string.Empty;

    /// <summary>Appointment start, Unix seconds UTC.</summary>
    public long StartUnix { get; set; }

    /// <summary>Duration snapshot (services can change price/duration later; bookings keep what was booked).</summary>
    public int DurationMinutes { get; set; }

    /// <summary>Current lifecycle status.</summary>
    public AppointmentStatus Status { get; set; } = AppointmentStatus.PendingReview;

    /// <summary>Creation time, Unix seconds UTC.</summary>
    public long CreatedAtUnix { get; set; }

    /// <summary>Whether the pre-appointment reminder was already sent (idempotency flag).</summary>
    public bool ReminderSent { get; set; }

    /// <summary>Optional human-readable note (cancellation reason, etc.).</summary>
    public string? Note { get; set; }

    /// <summary>End of the appointment in Unix seconds UTC.</summary>
    public long EndUnix => StartUnix + (DurationMinutes * 60L);

    /// <summary>True while the booking still occupies the master's calendar.</summary>
    public static bool OccupiesSlot(AppointmentStatus status) =>
        status is AppointmentStatus.PendingReview or AppointmentStatus.Confirmed;
}
