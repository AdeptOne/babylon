using System.Net;
using System.Text;

namespace MaxBotKit.Tests;

/// <summary>
/// A fake HTTP transport: no sockets are ever opened. Scripts canned responses per call
/// and records every request for assertions.
/// </summary>
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _responses = new();

    public List<HttpRequestMessage> Requests { get; } = new();

    public List<string?> RequestBodies { get; } = new();

    public int CallCount => Requests.Count;

    /// <summary>Enqueues a JSON response.</summary>
    public FakeHttpMessageHandler RespondJson(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        Respond(_ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }));

    /// <summary>Enqueues a JSON response with extra headers.</summary>
    public FakeHttpMessageHandler RespondJson(
        string json,
        Action<HttpResponseMessage> configure,
        HttpStatusCode status = HttpStatusCode.OK) =>
        Respond(_ =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            configure(response);
            return Task.FromResult(response);
        });

    /// <summary>Enqueues a custom response factory.</summary>
    public FakeHttpMessageHandler Respond(Func<HttpRequestMessage, Task<HttpResponseMessage>> factory)
    {
        _responses.Enqueue((request, _) => factory(request));
        return this;
    }

    /// <summary>Enqueues a factory that can observe the cancellation token (timeouts, delays).</summary>
    public FakeHttpMessageHandler Respond(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> factory)
    {
        _responses.Enqueue(factory);
        return this;
    }

    /// <summary>Enqueues a transport failure.</summary>
    public FakeHttpMessageHandler Fail(Exception exception) =>
        Respond(_ => Task.FromException<HttpResponseMessage>(exception));

    /// <summary>Repeats the given response for all remaining calls.</summary>
    public FakeHttpMessageHandler RespondJsonRepeatedly(string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        _responses.Enqueue((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }));
        _repeatLast = true;
        return this;
    }

    private bool _repeatLast;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        RequestBodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));

        if (_responses.Count == 0)
        {
            throw new InvalidOperationException($"FakeHttpMessageHandler has no scripted response for call #{CallCount} ({request.Method} {request.RequestUri}).");
        }

        var factory = _repeatLast ? _responses.Peek() : _responses.Dequeue();
        return await factory(request, cancellationToken);
    }
}
