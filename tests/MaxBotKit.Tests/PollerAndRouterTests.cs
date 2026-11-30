using MaxBotKit.Protocol;
using Xunit;

namespace MaxBotKit.Tests;

/// <summary>In-memory fake of the REST surface for poller/router tests.</summary>
public sealed class FakeBotApi : IMaxBotApi
{
    private readonly Queue<UpdateList> _pages = new();

    public List<Update> Handled { get; } = new();

    public List<GetUpdatesRequest> Requests { get; } = new();

    public Func<int, Exception?>? FailOnCall { get; set; }

    public Func<Update, Task>? OnRoute { get; set; }

    public int GetUpdatesCallCount { get; private set; }

    public void EnqueuePage(params Update[] updates) => EnqueuePage(new UpdateList { Updates = updates });

    public void EnqueuePage(UpdateList page) => _pages.Enqueue(page);

    public Task<UpdateList> GetUpdatesAsync(GetUpdatesRequest request, CancellationToken cancellationToken = default)
    {
        GetUpdatesCallCount++;
        Requests.Add(request);
        if (FailOnCall?.Invoke(GetUpdatesCallCount) is { } failure)
        {
            throw failure;
        }

        return Task.FromResult(_pages.Count > 0 ? _pages.Dequeue() : new UpdateList { Updates = Array.Empty<Update>() });
    }

    public Task<BotInfo> GetMeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new BotInfo());

    public Task<SendMessageResult> SendMessageAsync(SendMessageRequest request, NewMessageBody body, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SendMessageResult());

    public Task<OperationResult> EditMessageAsync(string messageId, NewMessageBody body, CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationResult { Success = true });

    public Task<OperationResult> DeleteMessageAsync(string messageId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationResult { Success = true });

    public Task<OperationResult> AnswerCallbackAsync(string callbackId, CallbackAnswer answer, CancellationToken cancellationToken = default) =>
        Task.FromResult(new OperationResult { Success = true });
}

public class PollerAndRouterTests
{
    private static MessageCreatedUpdate MessageUpdate(string text) => new()
    {
        UpdateType = UpdateType.MessageCreated,
        UpdateTypeName = "message_created",
        Message = new Message
        {
            Recipient = new Recipient { ChatId = 1, ChatType = ChatType.Dialog, UserId = 1 },
            Body = new MessageBody { Mid = text, Seq = 1, Text = text },
        },
    };

    private static MaxBotOptions FastOptions() => new()
    {
        BotToken = "t",
        LongPolling = { ErrorBackoff = TimeSpan.FromMilliseconds(1), MaxErrorBackoff = TimeSpan.FromMilliseconds(5) },
    };

    [Fact]
    public async Task Poller_delivers_updates_in_order_and_advances_marker()
    {
        var api = new FakeBotApi();
        api.EnqueuePage(new UpdateList { Updates = new Update[] { MessageUpdate("one") }, Marker = 10 });
        api.EnqueuePage(new UpdateList { Updates = new Update[] { MessageUpdate("two") }, Marker = 11 });

        var router = new UpdateRouter();
        router.OnMessage(u => api.Handled.Add(u));
        var poller = new MaxBotPoller(api, router, FastOptions());

        using var cts = new CancellationTokenSource();
        // Stop the loop on the third call: cancel via the real token after two pages were drained.
        api.FailOnCall = call =>
        {
            if (call == 3)
            {
                cts.Cancel();
            }

            return null;
        };

        await poller.RunAsync(cts.Token);

        Assert.Equal(new[] { "one", "two" }, api.Handled.Select(u => ((MessageCreatedUpdate)u).Message.Text));
        // Requests: null marker → 10 → 11 (marker advanced from previous page).
        Assert.Equal(new long?[] { null, 10, 11 }, api.Requests.Select(r => r.Marker));
    }

    [Fact]
    public async Task Poller_survives_handler_exception_and_keeps_advancing()
    {
        var api = new FakeBotApi();
        api.EnqueuePage(new UpdateList { Updates = new Update[] { MessageUpdate("boom"), MessageUpdate("ok") }, Marker = 5 });

        var seen = new List<string?>();
        var router = new UpdateRouter();
        router.OnMessage((u, _) =>
        {
            seen.Add(u.Message.Text);
            if (u.Message.Text == "boom")
            {
                throw new InvalidOperationException("handler exploded");
            }

            return Task.CompletedTask;
        });
        var poller = new MaxBotPoller(api, router, FastOptions());

        using var cts = new CancellationTokenSource();
        api.FailOnCall = call =>
        {
            if (call == 2)
            {
                cts.Cancel();
            }

            return null;
        };
        await poller.RunAsync(cts.Token);

        Assert.Equal(new[] { "boom", "ok" }, seen);
    }

    [Fact]
    public async Task Poller_backs_off_after_api_error_and_recovers_without_losing_marker()
    {
        var api = new FakeBotApi();
        api.EnqueuePage(new UpdateList { Updates = new Update[] { MessageUpdate("late") }, Marker = 3 });

        var router = new UpdateRouter();
        router.OnMessage(u => api.Handled.Add(u));
        var poller = new MaxBotPoller(api, router, FastOptions());

        using var cts = new CancellationTokenSource();
        api.FailOnCall = call =>
        {
            if (call == 3)
            {
                cts.Cancel();
            }

            return call == 1
                ? new MaxApiException("boom", System.Net.HttpStatusCode.InternalServerError, isTransient: true)
                : null;
        };

        await poller.RunAsync(cts.Token);

        // call1: failed (marker still null), call2: redelivered from null marker and got marker 3,
        // call3: correctly resumes from marker 3 (loop cancelled just before it returned).
        Assert.Equal(new long?[] { null, null, 3 }, api.Requests.Select(r => r.Marker));
        Assert.Single(api.Handled);
    }

    [Fact]
    public async Task Poller_stops_on_authentication_error()
    {
        var api = new FakeBotApi();
        var router = new UpdateRouter();
        var poller = new MaxBotPoller(api, router, FastOptions());

        api.FailOnCall = _ => new MaxApiException("unauthorized", System.Net.HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<MaxApiException>(() => poller.RunAsync(default));
        Assert.Equal(1, api.GetUpdatesCallCount);
    }

    [Fact]
    public async Task Router_dispatches_typed_handlers_in_registration_order()
    {
        var log = new List<string>();
        var router = new UpdateRouter();
        router.OnMessageCreated((u, _) => { log.Add("first:" + u.Message.Text); return Task.CompletedTask; });
        router.OnMessageCreated((u, _) => { log.Add("second:" + u.Message.Text); return Task.CompletedTask; });
        router.OnCallback((u, _) => { log.Add("callback:" + u.Callback.Payload); return Task.CompletedTask; });

        await router.RouteAsync(MessageUpdate("hi"));
        await router.RouteAsync(new MessageCallbackUpdate
        {
            UpdateType = UpdateType.MessageCallback,
            Callback = new Callback { CallbackId = "c", Payload = "ping" },
        });

        Assert.Equal(new[] { "first:hi", "second:hi", "callback:ping" }, log);
    }

    [Fact]
    public async Task Router_swallows_handler_errors_by_default_and_can_rethrow()
    {
        var router = new UpdateRouter();
        router.OnMessage((_, _) => throw new InvalidOperationException("bad"));

        // Default: logged and swallowed so the polling loop stays alive.
        await router.RouteAsync(MessageUpdate("x"));

        // Opt-in: surfaces the error (used by strict hosts/tests).
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            router.RouteAsync(MessageUpdate("x"), throwOnHandlerError: true));
    }

    [Fact]
    public async Task Router_ignores_unknown_updates_without_failing()
    {
        var router = new UpdateRouter();
        var called = false;
        router.OnMessage((_, _) => { called = true; return Task.CompletedTask; });

        await router.RouteAsync(new UnknownUpdate { UpdateTypeName = "future_event" });

        Assert.False(called);
    }

    [Fact]
    public async Task Router_any_observer_sees_everything_including_unknown()
    {
        var seen = 0;
        var router = new UpdateRouter();
        router.OnAny((_, _) => { seen++; return Task.CompletedTask; });

        await router.RouteAsync(new UnknownUpdate { UpdateTypeName = "future_event" });
        await router.RouteAsync(MessageUpdate("y"));

        Assert.Equal(2, seen);
    }
}
