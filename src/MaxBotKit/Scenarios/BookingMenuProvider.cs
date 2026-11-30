namespace MaxBotKit.Scenarios;

/// <summary>A bookable master.</summary>
/// <param name="Id">Master id (slug).</param>
/// <param name="Name">Display label for the button.</param>
public sealed record BookingMaster(string Id, string Name);

/// <summary>A free time slot.</summary>
/// <param name="Date">Slot date (yyyy-MM-dd).</param>
/// <param name="Time">Slot start time label (HH:mm).</param>
/// <param name="StartUnix">Slot start, unix seconds (feeds <c>startUnix</c> and the reminder math).</param>
public sealed record BookingSlot(string Date, string Time, long StartUnix);

/// <summary>
/// Data behind the built-in <c>booking</c> menu provider. The kit stays storage-agnostic: the
/// product host implements this over its catalog/schedule (the BookingBot vertical does it over
/// EF; tests use an in-memory fixture) — same data the vertical shows, no duplication of stores.
/// </summary>
public interface IBookingDataProvider
{
    /// <summary>Masters for a service.</summary>
    Task<IReadOnlyList<BookingMaster>> GetMastersAsync(string serviceId, CancellationToken cancellationToken = default);

    /// <summary>Upcoming dates with at least one free slot for a master.</summary>
    Task<IReadOnlyList<string>> GetFreeDatesAsync(string serviceId, string masterId, int count, CancellationToken cancellationToken = default);

    /// <summary>Free slots of a master on a date.</summary>
    Task<IReadOnlyList<BookingSlot>> GetFreeSlotsAsync(string masterId, string date, CancellationToken cancellationToken = default);
}

/// <summary>
/// The built-in <c>booking</c> <see cref="IMenuSourceProvider"/> — the reference implementation of
/// the §11 example's dynamic menus (§10). Actions and the session-variable contract follow §7.4:
/// <c>dates</c> writes <c>date</c>; <c>slots</c> writes <c>date</c>, <c>time</c>, <c>slotUnix</c>.
/// Taken slots are never offered; a "back" row is added by the scenario author via
/// <c>rowsTail</c>, not by the provider.
/// </summary>
public sealed class BookingMenuProvider : IMenuSourceProvider
{
    private readonly IBookingDataProvider _data;

    /// <summary>Wraps a host data source.</summary>
    public BookingMenuProvider(IBookingDataProvider data) => _data = data ?? throw new ArgumentNullException(nameof(data));

    /// <inheritdoc />
    public string Name => "booking";

    /// <inheritdoc />
    public async Task<IReadOnlyList<MenuButton>> ResolveAsync(MenuSourceSpec source, ScenarioSession session, CancellationToken cancellationToken = default)
    {
        switch (source.Action)
        {
            case "masters":
                {
                    var service = Require(source, "service");
                    var masters = await _data.GetMastersAsync(service, cancellationToken).ConfigureAwait(false);
                    return masters
                        .Select(m => new MenuButton
                        {
                            Text = $"👤 {m.Name}",
                            Save = new Dictionary<string, string?>(StringComparer.Ordinal) { ["masterId"] = m.Id },
                        })
                        .ToList();
                }

            case "dates":
                {
                    var service = Require(source, "service");
                    var master = Require(source, "master");
                    var dates = await _data.GetFreeDatesAsync(service, master, count: 14, cancellationToken).ConfigureAwait(false);
                    return dates
                        .Select(d => new MenuButton
                        {
                            Text = FormatDate(d),
                            Save = new Dictionary<string, string?>(StringComparer.Ordinal) { ["date"] = d },
                        })
                        .ToList();
                }

            case "slots":
                {
                    var master = Require(source, "master");
                    var date = Require(source, "date");
                    var slots = await _data.GetFreeSlotsAsync(master, date, cancellationToken).ConfigureAwait(false);
                    return slots
                        .Select(s => new MenuButton
                        {
                            Text = $"🕒 {s.Time}",
                            // slots contract writes date/time/slotUnix before transition (§7.4).
                            Save = new Dictionary<string, string?>(StringComparer.Ordinal)
                            {
                                ["date"] = s.Date,
                                ["time"] = s.Time,
                                ["slotUnix"] = s.StartUnix.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            },
                        })
                        .ToList();
                }

            default:
                return Array.Empty<MenuButton>();
        }
    }

    private static string Require(MenuSourceSpec source, string arg) =>
        source.ArgsTemplate.TryGetValue(arg, out var value) && value.Length > 0
            ? value
            : throw new InvalidOperationException($"booking source \"{source.Action}\" is missing rendered arg \"{arg}\"");

    private static string FormatDate(string isoDate)
    {
        if (!DateOnly.TryParseExact(isoDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, default, out var date))
        {
            return isoDate;
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return date == today ? "Сегодня"
            : date == today.AddDays(1) ? "Завтра"
            : date.ToString("dd.MM (ddd)", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
    }
}
