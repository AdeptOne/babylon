using System.Text.Json.Serialization;

namespace MaxBotKit.Protocol;

/// <summary>
/// Inline keyboard button. Use the static factories on this class to build buttons:
/// <see cref="Callback"/>, <see cref="Link"/>, <see cref="RequestGeoLocation"/>,
/// <see cref="RequestContact"/>, <see cref="Clipboard"/> and <see cref="OpenApp"/>.
/// </summary>
public abstract class Button
{
    /// <summary>Button discriminator sent on the wire (e.g. <c>callback</c>).</summary>
    [JsonPropertyName("type")]
    public abstract string Type { get; }

    /// <summary>Visible button text (1–128 characters).</summary>
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    /// <summary><c>true</c> when the button consumes user attention with a modal or external action
    /// (link, geo, contact, mini app). Rows containing such buttons are limited to three per row.</summary>
    [JsonIgnore]
    public virtual bool IsAction => false;

    /// <summary>A button that sends a callback with <paramref name="payload"/> back to the bot.</summary>
    public static CallbackButton Callback(string text, string payload) => new() { Text = text, Payload = payload };

    /// <summary>A button that opens the given URL.</summary>
    public static LinkButton Link(string text, string url) => new() { Text = text, Url = url };

    /// <summary>A button that asks the client to share the current geo location.</summary>
    public static RequestGeoLocationButton RequestGeoLocation(string text, bool quick = false) =>
        new() { Text = text, Quick = quick };

    /// <summary>A button that asks the client to share a contact card.</summary>
    public static RequestContactButton RequestContact(string text) => new() { Text = text };

    /// <summary>A button that copies <paramref name="payload"/> to the clipboard.</summary>
    public static ClipboardButton Clipboard(string text, string payload) => new() { Text = text, Payload = payload };

    /// <summary>A button that opens a mini app owned by another bot.</summary>
    public static OpenAppButton OpenApp(string text, string webApp, string? payload = null, long? contactId = null) =>
        new() { Text = text, WebApp = webApp, Payload = payload, ContactId = contactId };
}

/// <summary>A button that sends a callback payload back to the bot.</summary>
public sealed class CallbackButton : Button
{
    /// <inheritdoc />
    public override string Type => "callback";

    /// <summary>Opaque payload (up to 1024 characters) delivered in <see cref="Callback.Payload"/>.</summary>
    [JsonPropertyName("payload")]
    public string Payload { get; set; } = string.Empty;
}

/// <summary>A button that opens a URL.</summary>
public sealed class LinkButton : Button
{
    /// <inheritdoc />
    public override string Type => "link";

    /// <inheritdoc />
    public override bool IsAction => true;

    /// <summary>Target URL (up to 2048 characters).</summary>
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;
}

/// <summary>A button that makes the client send a message with the user's geo location.</summary>
public sealed class RequestGeoLocationButton : Button
{
    /// <inheritdoc />
    public override string Type => "request_geo_location";

    /// <inheritdoc />
    public override bool IsAction => true;

    /// <summary>When <c>true</c>, the location is sent without an extra confirmation dialog.</summary>
    [JsonPropertyName("quick")]
    public bool Quick { get; set; }
}

/// <summary>A button that makes the client send a message with the user's contact card.</summary>
public sealed class RequestContactButton : Button
{
    /// <inheritdoc />
    public override string Type => "request_contact";

    /// <inheritdoc />
    public override bool IsAction => true;
}

/// <summary>A button that copies its payload to the clipboard.</summary>
public sealed class ClipboardButton : Button
{
    /// <inheritdoc />
    public override string Type => "clipboard";

    /// <summary>Text copied to the clipboard (up to 1024 characters).</summary>
    [JsonPropertyName("payload")]
    public string Payload { get; set; } = string.Empty;
}

/// <summary>A button that opens a mini app.</summary>
public sealed class OpenAppButton : Button
{
    /// <inheritdoc />
    public override string Type => "open_app";

    /// <inheritdoc />
    public override bool IsAction => true;

    /// <summary>Public username (or link) of the bot that owns the mini app.</summary>
    [JsonPropertyName("web_app")]
    public string WebApp { get; set; } = string.Empty;

    /// <summary>Launch parameter passed to the mini app (up to 512 characters).</summary>
    [JsonPropertyName("payload")]
    public string? Payload { get; set; }

    /// <summary>Identifier of the bot that owns the mini app.</summary>
    [JsonPropertyName("contact_id")]
    public long? ContactId { get; set; }
}

/// <summary>A button shape that is not understood by this library version.</summary>
public sealed class UnknownButton : Button
{
    /// <inheritdoc />
    public override string Type { get; }

    /// <summary>Creates the placeholder for an unrecognized discriminator.</summary>
    public UnknownButton(string type)
    {
        Type = type;
    }
}

/// <summary>
/// Inline keyboard: a two-dimensional array of buttons with MAX platform limits enforced
/// (max 7 buttons per row, max 3 rows when the row contains action buttons, max 30 rows).
/// </summary>
public sealed class Keyboard
{
    /// <summary>Maximum buttons per row.</summary>
    public const int MaxButtonsPerRow = 7;

    /// <summary>Maximum buttons per row when the row contains action buttons.</summary>
    public const int MaxActionButtonsPerRow = 3;

    /// <summary>Maximum rows.</summary>
    public const int MaxRows = 30;

    /// <summary>Rows of buttons.</summary>
    [JsonPropertyName("buttons")]
    public IReadOnlyList<IReadOnlyList<Button>> Buttons { get; }

    private Keyboard(IReadOnlyList<IReadOnlyList<Button>> rows)
    {
        Validate(rows);
        Buttons = rows;
    }

    private Keyboard(IReadOnlyList<IReadOnlyList<Button>> rows, bool validate)
    {
        if (validate)
        {
            Validate(rows);
        }

        Buttons = rows;
    }

    /// <summary>
    /// Builds a keyboard from server-provided rows without enforcing outgoing limits:
    /// messages received by the bot may contain keyboards that predate or bypass client rules,
    /// and reading them must never throw.
    /// </summary>
    internal static Keyboard FromServerRows(IReadOnlyList<IReadOnlyList<Button>> rows) => new(rows, validate: false);

    /// <summary>Creates a keyboard from rows of buttons, validating platform limits.</summary>
    public static Keyboard Create(params IReadOnlyList<Button>[] rows) => new(rows);

    /// <summary>Creates a fluent builder.</summary>
    public static KeyboardBuilder Builder() => new();

    private static void Validate(IReadOnlyList<IReadOnlyList<Button>> rows)
    {
        if (rows.Count > MaxRows)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), $"A keyboard may contain at most {MaxRows} rows (got {rows.Count}).");
        }

        foreach (var row in rows)
        {
            if (row.Count == 0)
            {
                throw new ArgumentException("A keyboard row must contain at least one button.", nameof(rows));
            }

            var limit = row.Any(b => b.IsAction) ? MaxActionButtonsPerRow : MaxButtonsPerRow;
            if (row.Count > limit)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(rows),
                    $"A keyboard row may contain at most {limit} button(s) of this composition (got {row.Count}).");
            }

            foreach (var button in row)
            {
                if (string.IsNullOrEmpty(button.Text) || button.Text.Length > 128)
                {
                    throw new ArgumentOutOfRangeException(nameof(rows), "Button text must be between 1 and 128 characters.");
                }
            }
        }
    }
}

/// <summary>Fluent builder for <see cref="Keyboard"/>.</summary>
public sealed class KeyboardBuilder
{
    private readonly List<IReadOnlyList<Button>> _rows = new();

    /// <summary>Appends a row built from the given buttons.</summary>
    public KeyboardBuilder AddRow(params Button[] buttons)
    {
        _rows.Add(buttons);
        return this;
    }

    /// <summary>Appends a one-button row.</summary>
    public KeyboardBuilder Add(Button button) => AddRow(button);

    /// <summary>Builds and validates the keyboard.</summary>
    public Keyboard Build() => Keyboard.Create(_rows.ToArray());
}
