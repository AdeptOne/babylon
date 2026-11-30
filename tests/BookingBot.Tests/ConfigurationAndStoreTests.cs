using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MaxBotKit.Examples.BookingBot.Tests;

public class ConfigurationValidationTests
{
    [Fact]
    public void Booking_options_reject_inverted_working_hours()
    {
        var options = new BookingOptions { OpenTime = "20:00", CloseTime = "09:00", TimeZoneId = "UTC" };
        var ex = Assert.Throws<BookingConfigurationException>(() => options.Validate());
        Assert.Contains("OpenTime", ex.Message);
    }

    [Fact]
    public void Booking_options_reject_unknown_time_zone()
    {
        var options = new BookingOptions { TimeZoneId = "Mars/Olympus" };
        Assert.Throws<BookingConfigurationException>(() => options.Validate());
    }

    [Fact]
    public void Booking_options_reject_npgsql_without_the_extra_package()
    {
        var options = new BookingOptions { Provider = "npgsql", TimeZoneId = "UTC" };
        var ex = Assert.Throws<BookingConfigurationException>(() => options.Validate());
        Assert.Contains("Npgsql", ex.Message);
    }

    [Theory]
    [InlineData("09:65")]
    [InlineData("24:00")]
    [InlineData("9-10")]
    public void Booking_options_reject_malformed_times(string bad)
    {
        var options = new BookingOptions { OpenTime = bad, TimeZoneId = "UTC" };
        Assert.Throws<BookingConfigurationException>(() => options.Validate());
    }

    [Fact]
    public void Default_options_are_valid()
    {
        var options = new BookingOptions { TimeZoneId = "UTC" };
        options.Validate(); // must not throw
    }

    [Fact]
    public void Catalog_rejects_service_with_unknown_master()
    {
        var catalog = new CatalogOptions
        {
            Masters = { new MasterDefinition { Id = "anna", Name = "Анна" } },
            Services = { new ServiceDefinition { Id = "cut", Title = "Cut", MasterIds = { "ghost" } } },
        };
        var ex = Assert.Throws<InvalidOperationException>(() => catalog.Validate());
        Assert.Contains("ghost", ex.Message);
    }

    [Fact]
    public void Catalog_rejects_ids_with_colon_breaking_payload_grammar()
    {
        var catalog = new CatalogOptions
        {
            Masters = { new MasterDefinition { Id = "big:boss", Name = "?" } },
            Services = { new ServiceDefinition { Id = "cut", Title = "Cut", MasterIds = { "big:boss" } } },
        };
        Assert.Throws<InvalidOperationException>(() => catalog.Validate());
    }

    [Fact]
    public void Catalog_rejects_duplicate_ids()
    {
        var catalog = new CatalogOptions
        {
            Masters = { new MasterDefinition { Id = "a", Name = "1" }, new MasterDefinition { Id = "a", Name = "2" } },
            Services = { new ServiceDefinition { Id = "cut", Title = "Cut", MasterIds = { "a" } } },
        };
        Assert.Throws<InvalidOperationException>(() => catalog.Validate());
    }

    [Fact]
    public void Demo_mode_grants_admin_rights_only_while_no_admins_configured()
    {
        var options = new BookingOptions { DemoMode = true };
        Assert.True(options.IsAdmin(123));

        options.AdminUserIds = new List<long> { 999 };
        Assert.True(options.IsAdmin(999));
        Assert.False(options.IsAdmin(123));

        options.DemoMode = false;
        Assert.False(options.IsAdmin(123));
    }
}

public class StoreTests
{
    [Fact]
    public async Task Bookings_survive_a_new_store_instance_restart_simulation()
    {
        await using var app = await TestApp.CreateAsync();
        var appointment = await app.BookAndConfirmAsync();

        // A brand-new store over the same connection sees the booking (like a process restart).
        var reloaded = await app.Store.FindAsync(appointment.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(AppointmentStatus.Confirmed, reloaded.Status);
        Assert.Equal("haircut", reloaded.ServiceId);
        Assert.Equal(appointment.StartUnix, reloaded.StartUnix);
    }

    [Fact]
    public async Task GetBusyRanges_excludes_the_named_booking_only()
    {
        await using var app = await TestApp.CreateAsync();
        var mine = await app.SeedAsync(startUnix: TestApp.BaseNow.ToUnixTimeSeconds() + 3600);
        var theirs = await app.SeedAsync(startUnix: TestApp.BaseNow.ToUnixTimeSeconds() + 7200, customerUserId: TestApp.OtherUserId);

        var dayStart = TestApp.BaseNow.ToUnixTimeSeconds() - 3600;
        var dayEnd = dayStart + 86400;

        var all = await app.Store.GetBusyRangesAsync("anna", dayStart, dayEnd);
        Assert.Equal(2, all.Count);

        var withoutMine = await app.Store.GetBusyRangesAsync("anna", dayStart, dayEnd, excludeId: mine.Id);
        Assert.Equal(new[] { theirs.StartUnix }, withoutMine.Select(r => r.StartUnix));
    }

    [Fact]
    public async Task Cancelled_bookings_do_not_block_slots()
    {
        await using var app = await TestApp.CreateAsync();
        await app.SeedAsync(status: AppointmentStatus.Cancelled, startUnix: TestApp.BaseNow.ToUnixTimeSeconds() + 3600);

        var busy = await app.Store.GetBusyRangesAsync("anna", TestApp.BaseNow.ToUnixTimeSeconds() - 60, TestApp.BaseNow.ToUnixTimeSeconds() + 86400);
        Assert.Empty(busy);
    }
}
