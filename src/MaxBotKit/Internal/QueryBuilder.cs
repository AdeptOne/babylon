using System.Globalization;
using System.Net;

namespace MaxBotKit.Internal;

/// <summary>
/// Minimal URL query-string builder used by <see cref="MaxBotClient"/>.
/// </summary>
internal sealed class QueryBuilder
{
    private readonly List<string> _parts = new();

    public QueryBuilder Add(string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            _parts.Add($"{WebUtility.UrlEncode(name)}={WebUtility.UrlEncode(value)}");
        }

        return this;
    }

    public QueryBuilder Add(string name, long? value) =>
        value.HasValue ? Add(name, value.Value.ToString(CultureInfo.InvariantCulture)) : this;

    public QueryBuilder Add(string name, int? value) =>
        value.HasValue ? Add(name, value.Value.ToString(CultureInfo.InvariantCulture)) : this;

    public QueryBuilder Add(string name, bool? value) =>
        value.HasValue ? Add(name, value.Value ? "true" : "false") : this;

    public override string ToString() => string.Join("&", _parts);
}
