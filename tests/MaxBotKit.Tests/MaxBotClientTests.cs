using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MaxBotKit.Internal;
using MaxBotKit.Protocol;
using Xunit;

namespace MaxBotKit.Tests;

public class MaxBotClientTests
{
    private const string Token = "test-token-123";

    private static MaxBotOptions TestOptions(Action<MaxBotOptions>? configure = null)
    {
        var options = new MaxBotOptions
        {
            BotToken = Token,
            BaseUrl = "https://platform-api2.max.ru",
            Retry = { MaxAttempts = 4, BaseDelay = TimeSpan.FromMilliseconds(1), MaxDelay = TimeSpan.FromMilliseconds(5), UseJitter = false },
            Throttle = { Disabled = true },
        };
        configure?.Invoke(options);
        return options;
    }

    private static (MaxBotClient Client, FakeHttpMessageHandler Handler) CreateClient(
        FakeHttpMessageHandler handler,
        Action<MaxBotOptions>? configure = null)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://platform-api2.max.ru/") };
        return (new MaxBotClient(http, TestOptions(configure)), handler);
    }

    // ---- GET /me ---------------------------------------------------------------------

    [Fact]
    public async Task GetMe_uses_get_verb_path_raw_authorization_header_and_parses_bot_info()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            """{"user_id":42,"first_name":"My Bot","name":"My Bot","username":"my_bot","is_bot":true,"last_activity_time":1737500130100}""");
        var (client, h) = CreateClient(handler);

        var bot = await client.GetMeAsync();

        Assert.Equal(1, h.CallCount);
        var request = h.Requests[0];
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://platform-api2.max.ru/me", request.RequestUri!.GetLeftPart(UriPartial.Path));
        // The kit sends the raw token (no "Bearer" prefix) per the official docs; read the raw header value.
        Assert.True(request.Headers.TryGetValues("Authorization", out var authValues));
        Assert.Equal(Token, authValues.Single());
        Assert.Equal(42, bot.UserId);
        Assert.Equal("my_bot", bot.Username);
        Assert.True(bot.IsBot);
    }

    // ---- POST /messages --------------------------------------------------------------

    [Fact]
    public async Task SendMessage_to_user_puts_user_id_in_query_and_serializes_text_body()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            """{"message":{"sender":{"user_id":1,"first_name":"Bot","is_bot":true},"recipient":{"chat_id":77,"chat_type":"dialog","user_id":77},"timestamp":1,"body":{"mid":"m1","seq":5,"text":"hi"}}}""");
        var (client, h) = CreateClient(handler);

        var result = await client.SendTextToUserAsync(77, "hi");

        var request = h.Requests[0];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("user_id=77", request.RequestUri!.Query.TrimStart('?'));
        var body = JsonDocument.Parse(h.RequestBodies[0]!);
        Assert.Equal("hi", body.RootElement.GetProperty("text").GetString());
        Assert.Equal("m1", result.Message.MessageId);
        Assert.Equal("hi", result.Message.Text);
    }

    [Fact]
    public async Task ReplyAsync_in_dialog_targets_the_sender_user_id_not_the_bot_recipient()
    {
        // Regression (live incident): in real MAX dialog updates recipient.user_id is the BOT
        // (recipient = who the message was sent to). Replying there fails 403 chat.denied;
        // the human counterpart is sender.user_id. Also never address user_id=<dialog chat_id>
        // (that yields 404 error.not.found).
        var handler = new FakeHttpMessageHandler().RespondJson(
            """{"message":{"recipient":{"chat_id":77,"chat_type":"dialog","user_id":42},"timestamp":1,"body":{"mid":"m","seq":1}}}""");
        var (client, h) = CreateClient(handler);

        var incoming = new Message
        {
            Sender = new User { UserId = 555, FirstName = "Human" },
            Recipient = new Recipient { ChatId = 77, ChatType = ChatType.Dialog, UserId = 42 },
            Body = new MessageBody { Mid = "src", Text = "привет" },
        };

        await client.ReplyAsync(incoming, "ответ");

        var request = h.Requests[0];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("user_id=555", request.RequestUri!.Query.TrimStart('?'));
    }

    [Fact]
    public async Task ReplyAsync_in_chat_targets_chat_id()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            """{"message":{"recipient":{"chat_id":9,"chat_type":"chat"},"timestamp":1,"body":{"mid":"m","seq":1}}}""");
        var (client, h) = CreateClient(handler);

        var incoming = new Message
        {
            Sender = new User { UserId = 555, FirstName = "Human" },
            Recipient = new Recipient { ChatId = 9, ChatType = ChatType.Chat },
            Body = new MessageBody { Mid = "src", Text = "hello" },
        };

        await client.ReplyAsync(incoming, "hi");

        Assert.Equal("chat_id=9", h.Requests[0].RequestUri!.Query.TrimStart('?'));
    }

    [Fact]
    public async Task SendMessage_to_chat_uses_chat_id_query_and_serializes_inline_keyboard()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            """{"message":{"recipient":{"chat_id":9,"chat_type":"chat"},"timestamp":1,"body":{"mid":"m2","seq":1}}}""");
        var (client, h) = CreateClient(handler);

        var keyboard = Keyboard.Builder()
            .AddRow(Button.Callback("Да", "yes"), Button.Callback("Нет", "no"))
            .AddRow(Button.Link("Сайт", "https://example.com"))
            .Build();

        await client.SendKeyboardToChatAsync(9, "Выберите", keyboard);

        var request = h.Requests[0];
        Assert.Equal("chat_id=9", request.RequestUri!.Query.TrimStart('?'));
        var body = JsonDocument.Parse(h.RequestBodies[0]!);
        var attachment = body.RootElement.GetProperty("attachments")[0];
        Assert.Equal("inline_keyboard", attachment.GetProperty("type").GetString());
        var buttons = attachment.GetProperty("payload").GetProperty("buttons");
        Assert.Equal(2, buttons.GetArrayLength());
        Assert.Equal(2, buttons[0].GetArrayLength());
        Assert.Equal("callback", buttons[0][0].GetProperty("type").GetString());
        Assert.Equal("yes", buttons[0][0].GetProperty("payload").GetString());
        Assert.Equal("link", buttons[1][0].GetProperty("type").GetString());
        Assert.Equal("https://example.com", buttons[1][0].GetProperty("url").GetString());
    }

    [Fact]
    public async Task SendMessage_with_no_text_and_no_attachment_throws_before_any_http_call()
    {
        var handler = new FakeHttpMessageHandler();
        var (client, h) = CreateClient(handler);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.SendMessageAsync(SendMessageRequest.ToUser(1), new NewMessageBody()));
        Assert.Equal(0, h.CallCount);
    }

    [Fact]
    public async Task SendMessage_disable_link_preview_is_serialized_as_true()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            """{"message":{"recipient":{"chat_id":1,"chat_type":"dialog","user_id":1},"timestamp":1,"body":{"mid":"m","seq":1}}}""");
        var (client, h) = CreateClient(handler);

        await client.SendMessageAsync(
            SendMessageRequest.ToUser(1, disableLinkPreview: true),
            NewMessageBody.FromText("x"));

        Assert.Equal("user_id=1&disable_link_preview=true", h.Requests[0].RequestUri!.Query.TrimStart('?'));
    }

    // ---- POST /answers ---------------------------------------------------------------

    [Fact]
    public async Task AnswerCallback_puts_callback_id_in_query_and_serializes_notification()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("""{"success":true}""");
        var (client, h) = CreateClient(handler);

        var ok = await client.AnswerCallbackAsync("cb-42", CallbackAnswer.Notify("Принято"));

        Assert.True(ok.Success);
        var request = h.Requests[0];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("callback_id=cb-42", request.RequestUri!.Query.TrimStart('?'));
        Assert.Equal("Принято", JsonDocument.Parse(h.RequestBodies[0]!).RootElement.GetProperty("notification").GetString());
    }

    [Fact]
    public async Task AnswerCallback_can_carry_updated_message_with_new_keyboard()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("""{"success":true}""");
        var (client, h) = CreateClient(handler);

        var answer = CallbackAnswer.Edit(new NewMessageBody
        {
            Text = "Счётчик: 1",
            Attachments = new AttachmentRequest[] { new InlineKeyboardAttachmentRequest(Keyboard.Create(new Button[] { Button.Callback("+1", "inc") })) },
        });
        await client.AnswerCallbackAsync("cb-1", answer);

        var body = JsonDocument.Parse(h.RequestBodies[0]!);
        Assert.Equal("Счётчик: 1", body.RootElement.GetProperty("message").GetProperty("text").GetString());
        Assert.DoesNotContain("notification", body.RootElement.ToString());
    }

    // ---- GET /updates ------------------------------------------------------------------

    [Fact]
    public async Task GetUpdates_builds_query_with_limit_timeout_marker_and_types()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("""{"updates":[],"marker":123}""");
        var (client, h) = CreateClient(handler);

        var page = await client.GetUpdatesAsync(new GetUpdatesRequest
        {
            Marker = 100,
            Limit = 50,
            TimeoutSeconds = 10,
            Types = new[] { "message_created", "message_callback" },
        });

        Assert.Equal(123, page.Marker);
        Assert.Empty(page.Updates);
        var query = System.Web.HttpUtility.ParseQueryString(h.Requests[0].RequestUri!.Query);
        Assert.Equal("50", query["limit"]);
        Assert.Equal("10", query["timeout"]);
        Assert.Equal("100", query["marker"]);
        Assert.Equal("message_created,message_callback", query["types"]);
    }

    [Fact]
    public async Task GetUpdates_omits_absent_optional_parameters()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("""{"updates":[]}""");
        var (client, h) = CreateClient(handler, o => o.LongPolling.Types = null);

        await client.GetUpdatesAsync(new GetUpdatesRequest());

        var query = h.Requests[0].RequestUri!.Query;
        Assert.DoesNotContain("marker", query);
        Assert.DoesNotContain("types", query);
    }

    [Fact]
    public async Task GetUpdates_treats_stalled_long_poll_as_empty_page_without_retry()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Respond(async (_, ct) =>
        {
            // Simulate a dead connection: hang until our per-request deadline fires.
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });
        var (client, h) = CreateClient(handler, o =>
        {
            o.LongPolling.TimeoutSeconds = 0;
            o.LongPolling.HttpSlackSeconds = 1;
        });

        var page = await client.GetUpdatesAsync(new GetUpdatesRequest { TimeoutSeconds = 0 });

        Assert.Empty(page.Updates);
        Assert.Null(page.Marker);
        Assert.Equal(1, h.CallCount); // no retries for a stalled long poll
    }

    // ---- error handling & retries --------------------------------------------------------

    [Fact]
    public async Task Unauthorized_throws_maxapi_error_without_retry()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("""{"code":"unauthorized","message":"invalid token"}""", HttpStatusCode.Unauthorized);
        var (client, h) = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<MaxApiException>(() => client.GetMeAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Equal("unauthorized", ex.ErrorCode);
        Assert.False(ex.IsTransient);
        Assert.Equal(1, h.CallCount);
    }

    [Fact]
    public async Task Business_error_in_200_body_throws_without_retry()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("""{"success":false,"code":"chat.denied","message":"Access denied"}""");
        var (client, h) = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<MaxApiException>(() =>
            client.DeleteMessageAsync("mid-1"));

        Assert.Equal("chat.denied", ex.ErrorCode);
        Assert.False(ex.IsTransient);
        Assert.Equal(1, h.CallCount);
    }

    [Fact]
    public async Task Server_error_is_retried_then_throws_after_max_attempts()
    {
        var handler = new FakeHttpMessageHandler().RespondJsonRepeatedly("{}", HttpStatusCode.InternalServerError);
        var (client, h) = CreateClient(handler, o => o.Retry.MaxAttempts = 3);

        await Assert.ThrowsAsync<MaxApiException>(() => client.GetMeAsync());

        Assert.Equal(3, h.CallCount);
    }

    [Fact]
    public async Task Too_many_requests_respects_retry_after_header()
    {
        var handler = new FakeHttpMessageHandler();
        handler.RespondJson("""{"code":"too.many","message":"slow down"}""", r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero), (HttpStatusCode)429);
        handler.RespondJson("""{"user_id":1,"first_name":"B","is_bot":true}""");
        var (client, h) = CreateClient(handler);

        var bot = await client.GetMeAsync();

        Assert.Equal("B", bot.FirstName);
        Assert.Equal(2, h.CallCount);
    }

    [Fact]
    public async Task Network_error_is_retried_then_recovers()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Fail(new HttpRequestException("connect failed"));
        handler.Fail(new HttpRequestException("connect failed"));
        handler.RespondJson("""{"user_id":7,"first_name":"Recovered","is_bot":true}""");
        var (client, h) = CreateClient(handler);

        var bot = await client.GetMeAsync();

        Assert.Equal("Recovered", bot.FirstName);
        Assert.Equal(3, h.CallCount);
    }

    [Fact]
    public async Task Network_error_exhausts_attempts_and_wraps_inner_exception()
    {
        var handler = new FakeHttpMessageHandler().RespondJsonRepeatedly("{}", HttpStatusCode.InternalServerError);
        var (client, h) = CreateClient(handler, o => o.Retry.MaxAttempts = 2);

        var ex = await Assert.ThrowsAsync<MaxApiException>(() => client.GetMeAsync());

        Assert.True(ex.IsTransient);
        Assert.Equal(2, h.CallCount);
    }

    [Fact]
    public async Task Operator_cancellation_propagates_immediately()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Respond(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });
        var (client, _) = CreateClient(handler);
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetMeAsync(cts.Token));
    }

    // ---- throttle ------------------------------------------------------------------------

    [Fact]
    public async Task Throttle_serializes_two_sends_to_the_same_target()
    {
        var handler = new FakeHttpMessageHandler().RespondJsonRepeatedly(
            """{"message":{"recipient":{"chat_id":1,"chat_type":"dialog","user_id":1},"timestamp":1,"body":{"mid":"m","seq":1}}}""");
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://platform-api2.max.ru/") };
        var throttle = new SendThrottle(new ThrottleOptions { MinSendInterval = TimeSpan.FromMilliseconds(150) });
        var client = new MaxBotClient(http, TestOptions(), throttle: throttle);

        var start = DateTimeOffset.UtcNow;
        await client.SendTextToUserAsync(1, "a");
        await client.SendTextToUserAsync(1, "b");
        var elapsed = DateTimeOffset.UtcNow - start;

        Assert.True(elapsed >= TimeSpan.FromMilliseconds(140), $"expected >=140ms spacing, got {elapsed.TotalMilliseconds:F}ms");
    }

    [Fact]
    public async Task Throttle_does_not_serialize_different_targets()
    {
        var handler = new FakeHttpMessageHandler().RespondJsonRepeatedly(
            """{"message":{"recipient":{"chat_id":1,"chat_type":"dialog","user_id":1},"timestamp":1,"body":{"mid":"m","seq":1}}}""");
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://platform-api2.max.ru/") };
        var throttle = new SendThrottle(new ThrottleOptions { MinSendInterval = TimeSpan.FromSeconds(3) });
        var client = new MaxBotClient(http, TestOptions(), throttle: throttle);

        var start = DateTimeOffset.UtcNow;
        await Task.WhenAll(client.SendTextToUserAsync(1, "a"), client.SendTextToUserAsync(2, "b"));
        var elapsed = DateTimeOffset.UtcNow - start;

        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"different targets must not wait for each other ({elapsed.TotalMilliseconds:F}ms)");
    }

    // ---- options validation -----------------------------------------------------------------

    [Fact]
    public void Missing_token_throws_configuration_exception_with_remediation_hint()
    {
        var options = new MaxBotOptions { BotToken = " " };

        var ex = Assert.Throws<MaxBotConfigurationException>(options.Validate);
        Assert.Contains("MAX_BOT_TOKEN", ex.Message);
        Assert.Contains("MaxBot:BotToken", ex.Message);
    }

    [Fact]
    public void Invalid_base_url_throws_configuration_exception()
    {
        var options = new MaxBotOptions { BotToken = "t", BaseUrl = "ftp://nope" };
        Assert.Throws<MaxBotConfigurationException>(options.Validate);
    }
}
