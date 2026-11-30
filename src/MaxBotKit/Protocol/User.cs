using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol;

/// <summary>A MAX user or bot.</summary>
public class User
{
    /// <summary>User (or bot) identifier.</summary>
    [JsonPropertyName("user_id")]
    public long UserId { get; set; }

    /// <summary>Display name.</summary>
    [JsonPropertyName("first_name")]
    public string FirstName { get; set; } = string.Empty;

    /// <summary>Display surname. Not returned for bots.</summary>
    [JsonPropertyName("last_name")]
    public string? LastName { get; set; }

    /// <summary>Public username. Not returned for regular users when inaccessible.</summary>
    [JsonPropertyName("username")]
    public string? Username { get; set; }

    /// <summary><c>true</c> when the account is a bot.</summary>
    [JsonPropertyName("is_bot")]
    public bool IsBot { get; set; }

    /// <summary>Last activity time in Unix milliseconds; may be absent or stale.</summary>
    [JsonPropertyName("last_activity_time")]
    public long? LastActivityTime { get; set; }

    /// <summary>Best-effort display name ("First Last").</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(LastName) ? FirstName : $"{FirstName} {LastName}";
}

/// <summary>A user with optional profile photo information.</summary>
public class UserWithPhoto : User
{
    /// <summary>Profile description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Avatar URL (small).</summary>
    [JsonPropertyName("avatar_url")]
    public string? AvatarUrl { get; set; }

    /// <summary>Avatar URL (large).</summary>
    [JsonPropertyName("full_avatar_url")]
    public string? FullAvatarUrl { get; set; }
}

/// <summary>Information about the current bot returned by <c>GET /me</c>.</summary>
public class BotInfo : UserWithPhoto
{
    /// <summary>Commands registered for the bot.</summary>
    [JsonPropertyName("commands")]
    public IReadOnlyList<BotCommand>? Commands { get; set; }
}

/// <summary>A bot command entry.</summary>
public sealed class BotCommand
{
    /// <summary>Command name without the leading slash.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Human-readable description shown in the client.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;
}
