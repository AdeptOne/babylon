using Microsoft.EntityFrameworkCore;

namespace MaxBotKit.Examples.BookingBot.Data;

/// <summary>
/// The whole persistence surface of the demo vertical: a single <c>appointments</c> table.
/// Created with <c>EnsureCreated</c> in the demo; switch to <c>dotnet ef migrations</c> for production (see README).
/// </summary>
public sealed class BookingDbContext(DbContextOptions<BookingDbContext> options) : DbContext(options)
{
    /// <summary>Bookings.</summary>
    public DbSet<Appointment> Appointments => Set<Appointment>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var appointment = modelBuilder.Entity<Appointment>();
        appointment.ToTable("appointments");
        appointment.HasKey(a => a.Id);
        appointment.Property(a => a.Id).HasMaxLength(32);
        appointment.Property(a => a.CustomerName).HasMaxLength(256);
        appointment.Property(a => a.ServiceId).HasMaxLength(64);
        appointment.Property(a => a.MasterId).HasMaxLength(64);
        appointment.Property(a => a.Status).HasConversion<string>().HasMaxLength(32);
        appointment.HasIndex(a => new { a.Status, a.StartUnix });
        appointment.HasIndex(a => new { a.MasterId, a.StartUnix });
        appointment.HasIndex(a => a.CustomerUserId);
    }
}
