using System.Text.Json;
using System.Text.Json.Serialization;
using MaxBotKit.Protocol.Json;

namespace MaxBotKit.Protocol;

/// <summary>
/// Shared <see cref="JsonSerializerOptions"/> used for every MAX Bot API payload.
/// </summary>
public static class MaxJson
{
    /// <summary>
    /// Default serializer options: nulls are omitted, polymorphic
    /// <see cref="Update"/> / <see cref="Button"/> / <see cref="Attachment"/> hierarchies
    /// are handled by dedicated converters that tolerate unknown discriminator values.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = false,
            Converters =
            {
                new UpdateJsonConverter(),
                new ButtonJsonConverter(),
                new AttachmentJsonConverter(),
                new LowercaseEnumJsonConverter<ChatType>(),
                new LowercaseEnumJsonConverter<MessageLinkType>(),
            },
        };
        return options;
    }
}
