using System.Text.Json;
using MaxBotKit.Protocol;
using Xunit;

namespace MaxBotKit.Tests;

/// <summary>
/// Wire-contract tests: JSON shapes taken from the public MAX Bot API documentation
/// (dev.max.ru / OpenAPI schema) must round-trip through the kit's models.
/// </summary>
public class JsonContractTests
{
    private static T Round<T>(string json) => JsonSerializer.Deserialize<T>(json, MaxJson.Options)!;

    [Fact]
    public void UpdateList_parses_message_created_with_sender_recipient_and_locale()
    {
        const string json = """
        {
          "updates": [
            {
              "update_type": "message_created",
              "timestamp": 1737500130100,
              "message": {
                "sender": { "user_id": 99, "first_name": "Ivan", "last_name": "Petrov", "is_bot": false },
                "recipient": { "chat_id": 555, "chat_type": "dialog", "user_id": 99 },
                "timestamp": 1737500130000,
                "body": { "mid": "1234567890", "seq": 42, "text": "Привет, бот!" }
              },
              "user_locale": "ru-RU"
            }
          ],
          "marker": 150154
        }
        """;

        var page = Round<UpdateList>(json);

        var update = Assert.IsType<MessageCreatedUpdate>(page.Updates[0]);
        Assert.Equal(UpdateType.MessageCreated, update.UpdateType);
        Assert.Equal("message_created", update.UpdateTypeName);
        Assert.Equal(1737500130100, update.Timestamp);
        Assert.Equal("Привет, бот!", update.Message.Text);
        Assert.Equal("Ivan Petrov", update.Message.Sender!.DisplayName);
        Assert.Equal(ChatType.Dialog, update.Message.Recipient.ChatType);
        Assert.Equal(99, update.Message.Recipient.UserId);
        Assert.Equal(555, update.Message.ChatOrUserId);
        Assert.Equal("ru-RU", update.UserLocale);
        Assert.Equal(150154, page.Marker);
    }

    [Fact]
    public void UpdateList_parses_message_callback_with_button_payload()
    {
        const string json = """
        {
          "updates": [
            {
              "update_type": "message_callback",
              "timestamp": 2,
              "callback": {
                "timestamp": 1,
                "callback_id": "7000000000001",
                "payload": "counter:inc",
                "user": { "user_id": 5, "first_name": "Petra", "is_bot": false }
              },
              "message": {
                "recipient": { "chat_id": 5, "chat_type": "dialog", "user_id": 5 },
                "timestamp": 0,
                "body": {
                  "mid": "m-1", "seq": 7, "text": "Нажми кнопку",
                  "attachments": [
                    { "type": "inline_keyboard", "payload": { "buttons": [ [ { "type": "callback", "text": "+1", "payload": "counter:inc" } ] ] } }
                  ]
                }
              }
            }
          ]
        }
        """;

        var page = Round<UpdateList>(json);

        var update = Assert.IsType<MessageCallbackUpdate>(page.Updates[0]);
        Assert.Equal("7000000000001", update.Callback.CallbackId);
        Assert.Equal("counter:inc", update.Callback.Payload);
        Assert.Equal("Petra", update.Callback.User.FirstName);
        var keyboard = Assert.IsType<InlineKeyboardAttachment>(update.Message!.Body!.Attachments![0]);
        var button = Assert.IsType<CallbackButton>(keyboard.Keyboard!.Buttons[0][0]);
        Assert.Equal("+1", button.Text);
        Assert.Equal("counter:inc", button.Payload);
        Assert.Null(page.Marker);
    }

    [Fact]
    public void UpdateList_keeps_null_message_on_callback_when_original_deleted()
    {
        const string json = """
        {
          "updates": [
            { "update_type": "message_callback", "timestamp": 3,
              "callback": { "timestamp": 2, "callback_id": "cb", "user": { "user_id": 1, "first_name": "X", "is_bot": false } },
              "message": null }
          ]
        }
        """;

        var update = Assert.IsType<MessageCallbackUpdate>(Round<UpdateList>(json).Updates[0]);
        Assert.Null(update.Message);
        Assert.Null(update.Callback.Payload);
    }

    [Fact]
    public void UpdateList_maps_unknown_update_types_to_placeholder()
    {
        const string json = """
        {
          "updates": [
            { "update_type": "rocket_launched", "timestamp": 9 }
          ],
          "marker": 7
        }
        """;

        var update = Assert.IsType<UnknownUpdate>(Round<UpdateList>(json).Updates[0]);
        Assert.Equal(UpdateType.Unknown, update.UpdateType);
        Assert.Equal("rocket_launched", update.UpdateTypeName);
        Assert.Equal(9, update.Timestamp);
    }

    [Fact]
    public void BotStarted_and_message_removed_updates_parse_their_fields()
    {
        const string json = """
        {
          "updates": [
            { "update_type": "bot_started", "timestamp": 1, "chat_id": 11,
              "user": { "user_id": 12, "first_name": "Start", "is_bot": false },
              "payload": "ref=ads", "user_locale": "ru" },
            { "update_type": "message_removed", "timestamp": 2, "message_id": "42", "chat_id": 11, "user_id": 12 }
          ]
        }
        """;

        var updates = Round<UpdateList>(json).Updates;

        var started = Assert.IsType<BotStartedUpdate>(updates[0]);
        Assert.Equal(11, started.ChatId);
        Assert.Equal("ref=ads", started.Payload);

        var removed = Assert.IsType<MessageRemovedUpdate>(updates[1]);
        Assert.Equal("42", removed.MessageId);
        Assert.Equal(12, removed.UserId);
    }

    [Fact]
    public void Unknown_buttons_in_received_messages_are_preserved_as_placeholders()
    {
        const string json = """
        { "recipient": { "chat_id": 1, "chat_type": "chat" }, "timestamp": 1,
          "body": { "mid": "1", "seq": 1, "attachments": [
            { "type": "inline_keyboard", "payload": { "buttons": [
                [ { "type": "hologram", "text": "Wow" }, { "type": "link", "text": "Site", "url": "https://x.ru" } ] ] } }
          ] } }
        """;

        var message = Round<Message>(json);
        var keyboard = Assert.IsType<InlineKeyboardAttachment>(message.Body!.Attachments![0]).Keyboard!;

        var unknown = Assert.IsType<UnknownButton>(keyboard.Buttons[0][0]);
        Assert.Equal("hologram", unknown.Type);
        Assert.Equal("Wow", unknown.Text);
        Assert.IsType<LinkButton>(keyboard.Buttons[0][1]);
    }

    [Fact]
    public void Received_keyboards_never_throw_even_when_violating_outgoing_limits()
    {
        // Four link buttons in one row breaks the *outgoing* rule of three; inbound parsing
        // must still succeed so one odd message cannot kill the polling loop.
        const string json = """
        { "recipient": { "chat_id": 1, "chat_type": "chat" }, "timestamp": 1,
          "body": { "mid": "1", "seq": 1, "attachments": [
            { "type": "inline_keyboard", "payload": { "buttons": [
                [ { "type": "link", "text": "a", "url": "https://a.ru" },
                  { "type": "link", "text": "b", "url": "https://b.ru" },
                  { "type": "link", "text": "c", "url": "https://c.ru" },
                  { "type": "link", "text": "d", "url": "https://d.ru" } ] ] } }
          ] } }
        """;

        var message = Round<Message>(json);
        var keyboard = Assert.IsType<InlineKeyboardAttachment>(message.Body!.Attachments![0]).Keyboard!;
        Assert.Equal(4, keyboard.Buttons[0].Count);
    }

    [Fact]
    public void Keyboard_serialization_matches_wire_shape()
    {
        var keyboard = Keyboard.Builder()
            .AddRow(Button.Callback("A", "a"), Button.Callback("B", "b"))
            .AddRow(Button.RequestGeoLocation("Геолокация", quick: true))
            .Build();

        var json = JsonSerializer.Serialize(keyboard, MaxJson.Options);
        using var doc = JsonDocument.Parse(json);
        var rows = doc.RootElement.GetProperty("buttons");

        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal("callback", rows[0][0].GetProperty("type").GetString());
        Assert.True(rows[1][0].GetProperty("quick").GetBoolean());
        Assert.Equal("request_geo_location", rows[1][0].GetProperty("type").GetString());
    }

    [Fact]
    public void Null_optional_fields_are_omitted_from_serialized_bodies()
    {
        var body = new NewMessageBody { Text = "t", Notify = false };

        var json = JsonSerializer.Serialize(body, MaxJson.Options);

        Assert.DoesNotContain("attachments", json);
        Assert.DoesNotContain("format", json);
        Assert.Contains("\"notify\":false", json);
    }

    [Fact]
    public void Keyboard_validates_platform_limits()
    {
        // 8 plain buttons in a row — over the limit of 7.
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            Keyboard.Create(Enumerable.Repeat<Button>(Button.Callback("x", "x"), 8).ToArray()));

        // 4 action buttons in a row — over the limit of 3.
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            Keyboard.Create(Enumerable.Repeat<Button>(Button.Link("x", "https://e.com"), 4).ToArray()));

        // 31 rows.
        var row = new Button[] { Button.Callback("x", "x") };
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            Keyboard.Create(Enumerable.Repeat<IReadOnlyList<Button>>(row, 31).ToArray()));
    }

    [Fact]
    public void Linked_message_parses_reply_type_case_insensitively()
    {
        const string json = """
        { "recipient": { "chat_id": 1, "chat_type": "chat" }, "timestamp": 1,
          "body": { "mid": "1", "seq": 1 },
          "link": { "type": "REPLY", "chat_id": 1, "message": { "mid": "0", "seq": 0 } } }
        """;

        var message = Round<Message>(json);
        Assert.Equal(MessageLinkType.Reply, message.Link!.Type);
    }
}
