using Microsoft.EntityFrameworkCore;

namespace MaxBotKit.Examples.BookingBot.Data;

/// <summary>
/// Booking persistence used by the bot flow and the reminder scheduler.
/// Swap this implementation (SQLite today, PostgreSQL tomorrow) without touching the bot.
/// </summary>
public interface IBookingStore
{
    /// <summary>Creates the schema when missing (demo initializer).</summary>
    Task EnsureCreatedAsync(CancellationToken cancellationToken = default);

    /// <summary>Finds a booking by id.</summary>
    Task<Appointment?> FindAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Bookings of a customer that are still meaningful: pending/confirmed and not finished yet, soonest first.</summary>
    Task<IReadOnlyList<Appointment>> ListActiveForCustomerAsync(long customerUserId, long nowUnix, CancellationToken cancellationToken = default);

    /// <summary>Busy intervals of a master within [fromUnix, toUnix) — pending and confirmed bookings block a slot.</summary>
    Task<IReadOnlyList<(long StartUnix, long EndUnix)>> GetBusyRangesAsync(string masterId, long fromUnix, long toUnix, string? excludeId = null, CancellationToken cancellationToken = default);

    /// <summary>Inserts a new booking.</summary>
    Task AddAsync(Appointment appointment, CancellationToken cancellationToken = default);

    /// <summary>Persists changes to a tracked/detached entity.</summary>
    Task SaveAsync(Appointment appointment, CancellationToken cancellationToken = default);

    /// <summary>Confirmed bookings whose reminder is due: not sent yet, due time reached, appointment not started yet.</summary>
    Task<IReadOnlyList<Appointment>> GetDueRemindersAsync(long nowUnix, long leadSeconds, int take = 50, CancellationToken cancellationToken = default);

    /// <summary>Confirmed bookings that ended more than half an hour ago (auto-complete candidates).</summary>
    Task<IReadOnlyList<Appointment>> GetStaleConfirmedAsync(long nowUnix, int take = 50, CancellationToken cancellationToken = default);
}

/// <summary>EF Core implementation over <see cref="IDbContextFactory{TContext}"/> (safe for concurrent use).</summary>
public sealed class EfBookingStore(IDbContextFactory<BookingDbContext> factory) : IBookingStore
{
    /// <inheritdoc />
    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.Database.EnsureCreatedAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Appointment?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.Appointments.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Appointment>> ListActiveForCustomerAsync(long customerUserId, long nowUnix, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var items = await db.Appointments
            .Where(a => a.CustomerUserId == customerUserId
                        && (a.Status == AppointmentStatus.PendingReview || a.Status == AppointmentStatus.Confirmed)
                        && a.StartUnix + (a.DurationMinutes * 60L) >= nowUnix)
            .OrderBy(a => a.StartUnix)
            .ToListAsync(cancellationToken);
        return items;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(long StartUnix, long EndUnix)>> GetBusyRangesAsync(string masterId, long fromUnix, long toUnix, string? excludeId = null, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var items = await db.Appointments
            .Where(a => a.MasterId == masterId
                        && (a.Status == AppointmentStatus.PendingReview || a.Status == AppointmentStatus.Confirmed)
                        && a.StartUnix < toUnix
                        && a.StartUnix + (a.DurationMinutes * 60L) > fromUnix
                        && (excludeId == null || a.Id != excludeId))
            .OrderBy(a => a.StartUnix)
            .ToListAsync(cancellationToken);
        return items.Select(a => (a.StartUnix, a.EndUnix)).ToList();
    }

    /// <inheritdoc />
    public async Task AddAsync(Appointment appointment, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task SaveAsync(Appointment appointment, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Appointments.Update(appointment);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Appointment>> GetDueRemindersAsync(long nowUnix, long leadSeconds, int take = 50, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var items = await db.Appointments
            .Where(a => a.Status == AppointmentStatus.Confirmed
                        && !a.ReminderSent
                        && a.StartUnix > nowUnix
                        && (a.StartUnix - leadSeconds) <= nowUnix)
            .OrderBy(a => a.StartUnix)
            .Take(take)
            .ToListAsync(cancellationToken);
        return items;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Appointment>> GetStaleConfirmedAsync(long nowUnix, int take = 50, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var items = await db.Appointments
            .Where(a => a.Status == AppointmentStatus.Confirmed
                        && a.StartUnix + (a.DurationMinutes * 60L) + 1800 < nowUnix)
            .OrderBy(a => a.StartUnix)
            .Take(take)
            .ToListAsync(cancellationToken);
        return items;
    }
}
