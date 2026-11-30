using MaxBotKit.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MaxBotKit;

/// <summary>
/// Routes inbound <see cref="Update"/> objects to registered handlers, similar to a
/// lightweight router. Handlers are matched by update type and run in registration order.
/// </summary>
public sealed class UpdateRouter
{
    private readonly Dictionary<UpdateType, List<Func<Update, CancellationToken, Task>>> _handlers = new();
    private readonly List<Func<Update, CancellationToken, Task>> _anyHandlers = new();
    private readonly ILogger _logger;

    /// <summary>Creates the router.</summary>
    public UpdateRouter(ILoggerFactory? loggerFactory = null)
    {
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<UpdateRouter>();
    }

    /// <summary>Registers a handler for a concrete update CLR type.</summary>
    public UpdateRouter On<TUpdate>(Func<TUpdate, CancellationToken, Task> handler)
        where TUpdate : Update
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AddCore(typeof(TUpdate), (update, ct) => handler((TUpdate)update, ct));
    }

    /// <summary>Registers a synchronous handler for a concrete update CLR type.</summary>
    public UpdateRouter On<TUpdate>(Action<TUpdate> handler)
        where TUpdate : Update
    {
        ArgumentNullException.ThrowIfNull(handler);
        return On<TUpdate>((update, _) =>
        {
            handler(update);
            return Task.CompletedTask;
        });
    }

    /// <summary>Registers an async handler that does not need the cancellation token.</summary>
    public UpdateRouter On<TUpdate>(Func<TUpdate, Task> handler)
        where TUpdate : Update
    {
        ArgumentNullException.ThrowIfNull(handler);
        return On<TUpdate>((update, _) => handler(update));
    }

    /// <summary>Registers a handler for new messages (any chat).</summary>
    public UpdateRouter OnMessage(Func<MessageCreatedUpdate, CancellationToken, Task> handler) => On(handler);

    /// <summary>Registers a handler for new messages (any chat).</summary>
    public UpdateRouter OnMessage(Func<MessageCreatedUpdate, Task> handler) => On(handler);

    /// <summary>Registers a handler for new messages (any chat).</summary>
    public UpdateRouter OnMessage(Action<MessageCreatedUpdate> handler) => On(handler);

    /// <summary>Alias of <see cref="OnMessage(Func{MessageCreatedUpdate, CancellationToken, Task})"/>.</summary>
    public UpdateRouter OnMessageCreated(Func<MessageCreatedUpdate, CancellationToken, Task> handler) => On(handler);

    /// <summary>Alias of <see cref="OnMessage(Func{MessageCreatedUpdate, Task})"/>.</summary>
    public UpdateRouter OnMessageCreated(Func<MessageCreatedUpdate, Task> handler) => On(handler);

    /// <summary>Registers a handler for inline keyboard button presses.</summary>
    public UpdateRouter OnCallback(Func<MessageCallbackUpdate, CancellationToken, Task> handler) => On(handler);

    /// <summary>Registers a handler for inline keyboard button presses.</summary>
    public UpdateRouter OnCallback(Func<MessageCallbackUpdate, Task> handler) => On(handler);

    /// <summary>Registers a handler for the <c>Start</c> button press.</summary>
    public UpdateRouter OnBotStarted(Func<BotStartedUpdate, CancellationToken, Task> handler) => On(handler);

    /// <summary>Registers a handler that observes every update before typed handlers run.</summary>
    public UpdateRouter OnAny(Func<Update, CancellationToken, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _anyHandlers.Add(handler);
        return this;
    }

    /// <summary>Dispatches one update to all matching handlers.</summary>
    /// <remarks>
    /// A handler that throws is logged and skipped so one bad update cannot stop the pipeline;
    /// the exception is also rethrown as an <see cref="AggregateException"/> when
    /// <paramref name="throwOnHandlerError"/> is <c>true</c> (used by tests).
    /// </remarks>
    public async Task RouteAsync(Update update, CancellationToken cancellationToken = default, bool throwOnHandlerError = false)
    {
        ArgumentNullException.ThrowIfNull(update);

        var errors = new List<Exception>();

        foreach (var handler in _anyHandlers)
        {
            await RunAsync(handler, "any", update, cancellationToken, errors, throwOnHandlerError);
        }

        if (update.UpdateType == UpdateType.Unknown)
        {
            _logger.LogDebug("Ignoring update of unknown type {UpdateType}.", update.UpdateTypeName);
        }
        else if (_handlers.TryGetValue(update.UpdateType, out var typed))
        {
            // Guard against schema/type mismatch (e.g. server sends message payload we mapped elsewhere).
            foreach (var handler in typed)
            {
                await RunAsync(handler, update.UpdateType.ToString(), update, cancellationToken, errors, throwOnHandlerError);
            }
        }

        if (errors.Count == 1)
        {
            throw errors[0];
        }

        if (errors.Count > 1)
        {
            throw new AggregateException("One or more update handlers failed.", errors);
        }
    }

    private UpdateRouter AddCore(Type updateClrType, Func<Update, CancellationToken, Task> handler)
    {
        var updateType = TypeOfType(updateClrType);
        if (!_handlers.TryGetValue(updateType, out var list))
        {
            list = new List<Func<Update, CancellationToken, Task>>();
            _handlers[updateType] = list;
        }

        list.Add((update, ct) => update.GetType() == updateClrType
            ? handler(update, ct)
            : Task.CompletedTask);
        return this;
    }

    private async Task RunAsync(
        Func<Update, CancellationToken, Task> handler,
        string name,
        Update update,
        CancellationToken cancellationToken,
        List<Exception> errors,
        bool throwOnHandlerError)
    {
        try
        {
            await handler(update, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update handler for {UpdateType} failed.", name);
            if (throwOnHandlerError)
            {
                errors.Add(ex);
            }
        }
    }

    private static UpdateType TypeOfType(Type clrType)
    {
        if (clrType == typeof(MessageCreatedUpdate)) return UpdateType.MessageCreated;
        if (clrType == typeof(MessageCallbackUpdate)) return UpdateType.MessageCallback;
        if (clrType == typeof(MessageEditedUpdate)) return UpdateType.MessageEdited;
        if (clrType == typeof(MessageRemovedUpdate)) return UpdateType.MessageRemoved;
        if (clrType == typeof(BotStartedUpdate)) return UpdateType.BotStarted;
        if (clrType == typeof(BotStoppedUpdate)) return UpdateType.BotStopped;
        if (clrType == typeof(ChatTitleChangedUpdate)) return UpdateType.ChatTitleChanged;
        if (clrType == typeof(UnknownUpdate)) return UpdateType.Unknown;
        return UpdateType.Unknown;
    }
}
