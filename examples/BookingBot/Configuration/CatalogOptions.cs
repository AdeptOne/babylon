namespace MaxBotKit.Examples.BookingBot.Configuration;

/// <summary>
/// The service catalog shown by the bot. The demo keeps it in configuration
/// (mock services, no external APIs); production can swap it for a DB table later.
/// Bound from the <c>Catalog</c> configuration section.
/// </summary>
public sealed class CatalogOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Catalog";

    /// <summary>Bookable services.</summary>
    public List<ServiceDefinition> Services { get; set; } = new();

    /// <summary>Masters who perform the services.</summary>
    public List<MasterDefinition> Masters { get; set; } = new();

    /// <summary>Finds a service by id (ordinal).</summary>
    public ServiceDefinition? FindService(string id) =>
        Services.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    /// <summary>Finds a master by id (ordinal).</summary>
    public MasterDefinition? FindMaster(string id) =>
        Masters.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));

    /// <summary>Masters able to perform the given service.</summary>
    public IReadOnlyList<MasterDefinition> MastersFor(ServiceDefinition service) =>
        service.MasterIds
            .Select(FindMaster)
            .Where(m => m is not null)
            .Select(m => m!)
            .ToList();

    /// <summary>Throws when the catalog is empty, contains duplicate/invalid ids or dangling master references.</summary>
    public void Validate()
    {
        if (Services.Count == 0)
        {
            throw InvalidOperationException("Catalog:Services must contain at least one service.");
        }

        if (Masters.Count == 0)
        {
            throw InvalidOperationException("Catalog:Masters must contain at least one master.");
        }

        EnsureUniqueIds(Masters.Select(m => m.Id), "Catalog:Masters");
        EnsureUniqueIds(Services.Select(s => s.Id), "Catalog:Services");

        foreach (var service in Services)
        {
            if (service.DurationMinutes is < 5 or > 480)
            {
                throw InvalidOperationException($"Service '{service.Id}': DurationMinutes must be between 5 and 480.");
            }

            if (service.PriceRub < 0m)
            {
                throw InvalidOperationException($"Service '{service.Id}': PriceRub must not be negative.");
            }

            if (service.MasterIds.Count == 0)
            {
                throw InvalidOperationException($"Service '{service.Id}': MasterIds must list at least one master.");
            }

            foreach (var masterId in service.MasterIds)
            {
                if (FindMaster(masterId) is null)
                {
                    throw InvalidOperationException($"Service '{service.Id}' references unknown master '{masterId}'.");
                }
            }
        }
    }

    private static void EnsureUniqueIds(IEnumerable<string> ids, string setting)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Contains(':') || id.Contains('-'))
            {
                throw InvalidOperationException(
                    $"{setting}: id '{id}' is invalid — use short latin slugs without ':' or '-' (ids travel inside button payloads).");
            }

            if (!seen.Add(id))
            {
                throw InvalidOperationException($"{setting}: duplicate id '{id}'.");
            }
        }
    }

    private static InvalidOperationException InvalidOperationException(string message) => new(message);
}

/// <summary>A bookable service (cut, coloring, oil change, …).</summary>
public sealed class ServiceDefinition
{
    /// <summary>Stable short id used in button payloads (latin slug, no ':' or '-').</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Display title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Emoji shown before the title.</summary>
    public string Emoji { get; set; } = "🧰";

    /// <summary>Price in rubles (display only).</summary>
    public decimal PriceRub { get; set; }

    /// <summary>How long the service takes, minutes.</summary>
    public int DurationMinutes { get; set; } = 30;

    /// <summary>Ids of masters who can perform this service.</summary>
    public List<string> MasterIds { get; set; } = new();

    /// <summary>One-line display form, e.g. "✂️ Стрижка · 45 мин · 1 500 ₽".</summary>
    public string DisplayLine => $"{Emoji} {Title} · {DurationMinutes} мин · {PriceRub:### ##0} ₽";
}

/// <summary>A master (employee) customers can pick.</summary>
public sealed class MasterDefinition
{
    /// <summary>Stable short id used in button payloads.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;
}
