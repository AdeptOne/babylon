using System.Globalization;

namespace MaxBotKit.Examples.BookingBot.Bot;

/// <summary>
/// Inline keyboard payload grammar. Payloads are the whole navigation state: the bot stays
/// stateless (a stale or duplicate button press can be validated from the payload alone).
/// Ids inside payloads never contain ':' (catalog validation enforces this); "-" means "no id".
/// </summary>
public static class Payloads
{
    public const string Menu = "nav:menu";
    public const string Book = "nav:book";
    public const string Mine = "nav:mine";
    public const string About = "nav:about";

    public const string None = "-";

    public const string DateFormat = "yyyy-MM-dd";

    public static string Service(string serviceId) => $"svc:{serviceId}";

    public static string Master(string serviceId, string masterId) => $"mst:{serviceId}:{masterId}";

    public static string BackToMasters(string serviceId) => $"bm:{serviceId}";

    public static string BackToDates(string serviceId, string masterId, string? rescheduleId) =>
        $"bd:{serviceId}:{masterId}:{Rid(rescheduleId)}";

    public static string Date(DateOnly date, string serviceId, string masterId, string? rescheduleId) =>
        $"d:{date.ToString(DateFormat, CultureInfo.InvariantCulture)}:{serviceId}:{masterId}:{Rid(rescheduleId)}";

    public static string Slot(long startUnix, string serviceId, string masterId, string? rescheduleId) =>
        $"s:{startUnix.ToString(CultureInfo.InvariantCulture)}:{serviceId}:{masterId}:{Rid(rescheduleId)}";

    public static string Confirm(long startUnix, string serviceId, string masterId, string? rescheduleId) =>
        $"ok:{startUnix.ToString(CultureInfo.InvariantCulture)}:{serviceId}:{masterId}:{Rid(rescheduleId)}";

    public static string CancelOwn(string appointmentId) => $"bk:no:{appointmentId}";

    public static string MoveOwn(string appointmentId) => $"bk:mv:{appointmentId}";

    public static string AdminApprove(string appointmentId) => $"adm:ok:{appointmentId}";

    public static string AdminDecline(string appointmentId) => $"adm:no:{appointmentId}";

    /// <summary>Splits <c>"verb:rest..."</c>; returns <c>null</c> when the verb does not match.</summary>
    public static string[]? Match(string? payload, string verb)
    {
        if (payload is null)
        {
            return null;
        }

        var colon = payload.IndexOf(':');
        if (colon < 0)
        {
            return payload == verb ? Array.Empty<string>() : null;
        }

        if (!payload.AsSpan(0, colon).SequenceEqual(verb.AsSpan()))
        {
            return null;
        }

        return payload.Substring(colon + 1).Split(':');
    }

    private static string Rid(string? rescheduleId) => string.IsNullOrEmpty(rescheduleId) ? None : rescheduleId;

    public static string? ReadRid(string rid) => rid == None ? null : rid;
}
