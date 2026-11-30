using System.Globalization;
using MaxBotKit.Dialogs;
using MaxBotKit.Examples.BookingBot.Configuration;
using MaxBotKit.Examples.BookingBot.Data;
using MaxBotKit.Examples.BookingBot.Domain;
using MaxBotKit.Protocol;
using Microsoft.Extensions.Logging;

namespace MaxBotKit.Examples.BookingBot.Bot;

/// <summary>
/// The booking conversation: greeting → service → master → date → slot → confirmation card,
/// admin approval, "my bookings" with one-tap cancel/reschedule. All navigation lives in
/// button payloads, so stale cards degrade gracefully; the dialog state machine only tracks
/// the current stage to answer free-text messages sensibly.
/// </summary>
public sealed class BookingFlow
{
    public const string StateIdle = "idle";
    public const string StateBooking = "booking";

    private const int MaxVisibleSlots = 18;

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private readonly IMaxBotApi _api;
    private readonly IBookingStore _store;
    private readonly DialogStateMachine _dialogs;
    private readonly BookingOptions _booking;
    private readonly CatalogOptions _catalog;
    private readonly TimeProvider _clock;
    private readonly ILogger<BookingFlow> _logger;
    private readonly TimeZoneInfo _tz;
    private readonly ScheduleCalculator.BookingConfigurationSnapshot _schedule;

    public BookingFlow(
        IMaxBotApi api,
        IBookingStore store,
        DialogStateMachine dialogs,
        BookingOptions booking,
        CatalogOptions catalog,
        TimeProvider clock,
        ILogger<BookingFlow> logger)
    {
        _api = api;
        _store = store;
        _dialogs = dialogs;
        _booking = booking;
        _catalog = catalog;
        _clock = clock;
        _logger = logger;
        _tz = booking.GetTimeZone();
        _schedule = new ScheduleCalculator.BookingConfigurationSnapshot(
            _tz, booking.GetOpenMinutes(), booking.GetCloseMinutes(), booking.SlotStepMinutes, booking.MinLeadMinutes, booking.MaxDaysAhead);

        dialogs.Allow(StateIdle, StateBooking);
        dialogs.Allow(StateBooking, StateIdle);
    }

    /// <summary>Attaches all handlers to the kit router.</summary>
    public void RegisterOn(UpdateRouter router)
    {
        router.OnBotStarted(HandleStartedAsync);
        router.OnMessage(HandleMessageAsync);
        router.OnCallback(HandleCallbackAsync);
    }

    // ─── entry points ────────────────────────────────────────────────────────────────────

    private Task HandleStartedAsync(BotStartedUpdate update, CancellationToken ct)
    {
        // ВАЖНО: у bot_started `chat_id` — id ДИАЛОГА, а не пользователя: POST /messages с
        // user_id=chat_id отвечает 404 error.not.found. Приветствие шлём на user.user_id.
        if (update.User.UserId <= 0)
        {
            _logger.LogWarning("BotStarted без user_id (dialog {DialogId}), приветствие пропущено.", update.ChatId);
            return Task.CompletedTask;
        }

        return _api.SendKeyboardToUserAsync(update.User.UserId, GreetingText(), MenuKeyboard(), ct);
    }

    private async Task HandleMessageAsync(MessageCreatedUpdate update, CancellationToken ct)
    {
        var message = update.Message;
        // В диалоге MAX recipient.user_id — это сам БОТ (получатель входящего сообщения),
        // человек — sender.user_id; отправка на recipient.user_id даёт 403 chat.denied.
        var userId = message.DialogUserId ?? message.Recipient.ChatId;
        if (userId is null or 0)
        {
            _logger.LogWarning("Message without a user/chat id, ignoring (mid {Mid}).", message.MessageId);
            return;
        }

        var text = (message.Text ?? string.Empty).Trim();
        var displayName = message.Sender?.DisplayName ?? "гость";

        if (text.StartsWith("/start", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("/menu", StringComparison.OrdinalIgnoreCase))
        {
            await _api.SendKeyboardToUserAsync(userId.Value, GreetingText(), MenuKeyboard(), ct);
            return;
        }

        if (text.StartsWith("/book", StringComparison.OrdinalIgnoreCase))
        {
            await _dialogs.TryTransitionAsync(Key(userId.Value), StateBooking, ct);
            await _api.SendKeyboardToUserAsync(userId.Value, ServicesText(), ServicesKeyboard(), ct);
            return;
        }

        if (text.StartsWith("/my", StringComparison.OrdinalIgnoreCase))
        {
            await SendMyBookingsAsync(userId.Value, ct);
            return;
        }

        if (text.StartsWith("/cancel", StringComparison.OrdinalIgnoreCase))
        {
            await CancelLatestAsync(userId.Value, displayName, ct);
            return;
        }

        if (text.StartsWith("/about", StringComparison.OrdinalIgnoreCase))
        {
            await _api.SendKeyboardToUserAsync(userId.Value, AboutText(), MenuKeyboard(), ct);
            return;
        }

        if (text.StartsWith("/help", StringComparison.OrdinalIgnoreCase))
        {
            await _api.SendKeyboardToUserAsync(userId.Value, HelpText(), MenuKeyboard(), ct);
            return;
        }

        var state = await _dialogs.GetStateAsync(Key(userId.Value), ct);
        if (state == StateBooking)
        {
            await _api.SendKeyboardToUserAsync(
                userId.Value,
                "Давайте так: выберите вариант кнопкой — так быстрее и точнее 🙂",
                MenuKeyboard(),
                ct);
            return;
        }

        await _api.SendKeyboardToUserAsync(userId.Value, GreetingText(), MenuKeyboard(), ct);
    }

    private async Task HandleCallbackAsync(MessageCallbackUpdate update, CancellationToken ct)
    {
        var callbackId = update.Callback.CallbackId;
        var payload = update.Callback.Payload;
        var user = update.Callback.User;

        try
        {
            await DispatchCallbackAsync(callbackId, payload, user, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Callback {Payload} failed.", payload);
            try
            {
                await _api.AnswerCallbackAsync(callbackId, CallbackAnswer.Notify("Что-то пошло не так 😔 Попробуйте ещё раз."), ct);
            }
            catch (Exception inner)
            {
                _logger.LogWarning(inner, "Could not even answer callback {CallbackId}.", callbackId);
            }
        }
    }

    private async Task DispatchCallbackAsync(string callbackId, string? payload, User user, CancellationToken ct)
    {
        var key = Key(user.UserId);

        if (Payloads.Match(payload, "nav") is { Length: 1 } nav)
        {
            switch (nav[0])
            {
                case "book":
                    await _dialogs.TryTransitionAsync(key, StateBooking, ct);
                    await AnswerEditAsync(callbackId, ServicesText(), ServicesKeyboard(), "Отлично! 👇", ct);
                    return;
                case "mine":
                    await AnswerAsync(callbackId, notification: null, ct);
                    await SendMyBookingsAsync(user.UserId, ct);
                    return;
                case "about":
                    await AnswerEditAsync(callbackId, AboutText(), MenuKeyboard(), null, ct);
                    return;
                default: // "menu"
                    await _dialogs.TryTransitionAsync(key, StateIdle, ct);
                    await AnswerEditAsync(callbackId, GreetingText(), MenuKeyboard(), null, ct);
                    return;
            }
        }

        if (Payloads.Match(payload, "svc") is { Length: 1 } svc)
        {
            var service = _catalog.FindService(svc[0]);
            if (service is null)
            {
                await StaleButtonAsync(callbackId, ct);
                return;
            }

            await _dialogs.TryTransitionAsync(key, StateBooking, ct);
            await AnswerEditAsync(callbackId, MastersText(service), MastersKeyboard(service), null, ct);
            return;
        }

        if (Payloads.Match(payload, "bm") is { Length: 1 } bm)
        {
            var service = _catalog.FindService(bm[0]);
            if (service is null)
            {
                await StaleButtonAsync(callbackId, ct);
                return;
            }

            await _dialogs.TryTransitionAsync(key, StateBooking, ct);
            await AnswerEditAsync(callbackId, MastersText(service), MastersKeyboard(service), null, ct);
            return;
        }

        if (Payloads.Match(payload, "mst") is { Length: 2 } mst)
        {
            var service = _catalog.FindService(mst[0]);
            var master = _catalog.FindMaster(mst[1]);
            if (service is null || master is null)
            {
                await StaleButtonAsync(callbackId, ct);
                return;
            }

            await _dialogs.TryTransitionAsync(key, StateBooking, ct);
            await AnswerDatesAsync(callbackId, service, master, null, ct);
            return;
        }

        if (Payloads.Match(payload, "bd") is { Length: 3 } bd)
        {
            var service = _catalog.FindService(bd[0]);
            var master = _catalog.FindMaster(bd[1]);
            var rid = Payloads.ReadRid(bd[2]);
            if (service is null || master is null)
            {
                await StaleButtonAsync(callbackId, ct);
                return;
            }

            await _dialogs.TryTransitionAsync(key, StateBooking, ct);
            await AnswerDatesAsync(callbackId, service, master, rid, ct);
            return;
        }

        if (Payloads.Match(payload, "d") is { Length: 4 } d)
        {
            var service = _catalog.FindService(d[1]);
            var master = _catalog.FindMaster(d[2]);
            var rid = Payloads.ReadRid(d[3]);
            if (service is null || master is null ||
                !DateOnly.TryParseExact(d[0], Payloads.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                await StaleButtonAsync(callbackId, ct);
                return;
            }

            await _dialogs.TryTransitionAsync(key, StateBooking, ct);
            var slots = await GetFreeSlotsAsync(master, service, date, rid, ct);
            if (slots.Count == 0)
            {
                await AnswerAsync(callbackId, "В этот день свободных окон нет 🙏 Выберите другой.", ct);
                return;
            }

            await AnswerEditAsync(callbackId, SlotsText(service, master, date), SlotsKeyboard(service, master, date, slots, rid), null, ct);
            return;
        }

        if (Payloads.Match(payload, "s") is { Length: 4 } s)
        {
            if (!long.TryParse(s[0], NumberStyles.None, CultureInfo.InvariantCulture, out var startUnix))
            {
                await StaleButtonAsync(callbackId, ct);
                return;
            }

            var service = _catalog.FindService(s[1]);
            var master = _catalog.FindMaster(s[2]);
            var rid = Payloads.ReadRid(s[3]);
            if (service is null || master is null)
            {
                await StaleButtonAsync(callbackId, ct);
                return;
            }

            if (await IsSlotFreeAsync(master, service, startUnix, rid, ct))
            {
                await AnswerEditAsync(callbackId, ConfirmText(service, master, startUnix), ConfirmKeyboard(service, master, startUnix, rid), null, ct);
            }
            else
            {
                await ReshuffleSlotsAsync(callbackId, service, master, startUnix, rid, "Этот слот только что заняли 😔 Выберите другой:", ct);
            }

            return;
        }

        if (Payloads.Match(payload, "ok") is { Length: 4 } ok)
        {
            if (!long.TryParse(ok[0], NumberStyles.None, CultureInfo.InvariantCulture, out var startUnix))
            {
                await StaleButtonAsync(callbackId, ct);
                return;
            }

            await ConfirmBookingAsync(callbackId, startUnix, ok[1], ok[2], Payloads.ReadRid(ok[3]), user, ct);
            return;
        }

        if (Payloads.Match(payload, "bk") is { Length: 2 } bk)
        {
            var appointment = await _store.FindAsync(bk[1], ct);
            if (appointment is null)
            {
                await AnswerAsync(callbackId, "Запись не найдена — она могла быть уже отменена.", ct);
                return;
            }

            if (appointment.CustomerUserId != user.UserId)
            {
                await AnswerAsync(callbackId, "Это чужая запись 🙈", ct);
                return;
            }

            if (bk[0] == "no")
            {
                await CancelBookingCoreAsync(appointment, user.DisplayName, "отменено клиентом", notifyAdmin: true, ct);
                var service = _catalog.FindService(appointment.ServiceId);
                var master = _catalog.FindMaster(appointment.MasterId);
                await AnswerEditAsync(
                    callbackId,
                    $"❌ Запись отменена\n\n{SummaryLine(service, master, appointment)}\n\n{BookingTexts.Nudge(_booking)}",
                    MenuKeyboard(),
                    "Запись отменена",
                    ct);
                return;
            }

            if (bk[0] == "mv")
            {
                if (!TryMoveable(appointment, out var moveError))
                {
                    await AnswerAsync(callbackId, moveError, ct);
                    return;
                }

                var service = _catalog.FindService(appointment.ServiceId);
                var master = _catalog.FindMaster(appointment.MasterId);
                if (service is null || master is null)
                {
                    await StaleButtonAsync(callbackId, ct);
                    return;
                }

                await _dialogs.TryTransitionAsync(key, StateBooking, ct);
                await AnswerDatesAsync(callbackId, service, master, appointment.Id, ct, "Переносим ✏️ Выберите новую дату:");
                return;
            }

            await StaleButtonAsync(callbackId, ct);
            return;
        }

        if (Payloads.Match(payload, "adm") is { Length: 2 } adm)
        {
            if (!_booking.IsAdmin(user.UserId))
            {
                await AnswerAsync(callbackId, "🔒 Эта кнопка только для администратора.", ct);
                return;
            }

            var appointment = await _store.FindAsync(adm[1], ct);
            if (appointment is null)
            {
                await AnswerAsync(callbackId, "Заявка не найдена.", ct);
                return;
            }

            if (appointment.Status != AppointmentStatus.PendingReview)
            {
                await AnswerAsync(callbackId, "Заявка уже обработана 😉", ct);
                return;
            }

            var service = _catalog.FindService(appointment.ServiceId);
            var master = _catalog.FindMaster(appointment.MasterId);
            var summary = SummaryLine(service, master, appointment);
            var who = $"👤 {appointment.CustomerName}";

            if (adm[0] == "ok")
            {
                appointment.Status = AppointmentStatus.Confirmed;
                appointment.ReminderSent = false;
                await _store.SaveAsync(appointment, ct);

                await AnswerEditAsync(callbackId, $"✅ Подтверждено\n\n{summary}\n{who}", MenuKeyboard(), "Готово ✅", ct);
                await _api.SendKeyboardToUserAsync(
                    appointment.CustomerUserId,
                    $"✅ Запись подтверждена!\n\n{summary}\n\n{ReminderNote()}",
                    BookingCardKeyboard(appointment.Id),
                    ct);
                return;
            }

            appointment.Status = AppointmentStatus.Declined;
            appointment.Note = "отклонено администратором";
            await _store.SaveAsync(appointment, ct);

            await AnswerEditAsync(callbackId, $"⛔ Отклонено\n\n{summary}\n{who}", MenuKeyboard(), "Отклонено", ct);
            await _api.SendKeyboardToUserAsync(
                appointment.CustomerUserId,
                $"⛔ Не удалось подтвердить запись:\n\n{summary}\n\nВыберите другое время — /book",
                MenuKeyboard(),
                ct);
            return;
        }

        await StaleButtonAsync(callbackId, ct);
    }

    // ─── booking completion / cancel / move ──────────────────────────────────────────────

    private async Task ConfirmBookingAsync(string callbackId, long startUnix, string serviceId, string masterId, string? rid, User user, CancellationToken ct)
    {
        var service = _catalog.FindService(serviceId);
        var master = _catalog.FindMaster(masterId);
        if (service is null || master is null)
        {
            await StaleButtonAsync(callbackId, ct);
            return;
        }

        var nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
        var leadUnix = startUnix - nowUnix;
        if (leadUnix < (_booking.MinLeadMinutes * 60L) - 60)
        {
            await ReshuffleSlotsAsync(callbackId, service, master, startUnix, rid, "Это время уже слишком близко к текущему 🙏 Выберите другое:", ct);
            return;
        }

        if (!await IsSlotFreeAsync(master, service, startUnix, rid, ct))
        {
            await ReshuffleSlotsAsync(callbackId, service, master, startUnix, rid, "Слот только что заняли 😔 Выберите другой:", ct);
            return;
        }

        var isMove = rid is not null;
        Appointment appointment;

        if (rid is null)
        {
            var active = await _store.ListActiveForCustomerAsync(user.UserId, nowUnix, ct);
            if (active.Any(a => a.StartUnix == startUnix && a.ServiceId == serviceId))
            {
                await AnswerAsync(callbackId, "У вас уже есть запись на это время 😉", ct);
                return;
            }

            appointment = new Appointment
            {
                CustomerUserId = user.UserId,
                CustomerName = user.DisplayName,
                ServiceId = service.Id,
                MasterId = master.Id,
                StartUnix = startUnix,
                DurationMinutes = service.DurationMinutes,
                CreatedAtUnix = nowUnix,
                Status = AppointmentStatus.PendingReview,
            };
            await _store.AddAsync(appointment, ct);
        }
        else
        {
            var existing = await _store.FindAsync(rid, ct);
            if (existing is null)
            {
                await AnswerAsync(callbackId, "Переносимая запись не найдена 😔 Создайте новую: /book", ct);
                return;
            }

            if (existing.CustomerUserId != user.UserId)
            {
                await AnswerAsync(callbackId, "Это чужая запись 🙈", ct);
                return;
            }

            if (existing.Status is not (AppointmentStatus.PendingReview or AppointmentStatus.Confirmed))
            {
                await AnswerAsync(callbackId, "Эту запись нельзя перенести — создайте новую: /book", ct);
                return;
            }

            existing.StartUnix = startUnix;
            existing.DurationMinutes = service.DurationMinutes;
            existing.Status = AppointmentStatus.PendingReview;
            existing.ReminderSent = false;
            existing.Note = null;
            appointment = existing;
            await _store.SaveAsync(appointment, ct);
        }

        await _dialogs.TryTransitionAsync(Key(user.UserId), StateIdle, ct);
        await SendAdminCardsAsync(appointment, service, master, isMove, ct);

        var header = isMove ? "✏️ Заявка на перенос отправлена!" : "⏳ Заявка отправлена!";
        var body = $"{SummaryLine(service, master, appointment)}\n👤 {appointment.CustomerName}";
        var tail = _booking.AdminUserIds.Count > 0 || _booking.DemoMode
            ? "Администратор подтвердит запись — следите за чатом."
            : "Запись создана, но подтверждать некому: настройте Booking:AdminUserIds.";

        await AnswerEditAsync(
            callbackId,
            $"{header}\n\n{body}\n\n{tail}\n\n{ReminderNote()}",
            AfterSentKeyboard(),
            isMove ? "Перенос запрошен ✅" : "Заявка отправлена ✅",
            ct);
    }

    private async Task CancelLatestAsync(long userId, string displayName, CancellationToken ct)
    {
        var active = await _store.ListActiveForCustomerAsync(userId, _clock.GetUtcNow().ToUnixTimeSeconds(), ct);
        if (active.Count == 0)
        {
            await _api.SendKeyboardToUserAsync(userId, "Активных записей нет — /book создаст новую 🗓", MenuKeyboard(), ct);
            return;
        }

        if (active.Count > 1)
        {
            await _api.SendTextToUserAsync(userId, $"Активных записей: {active.Count}. Отмените нужную кнопкой «Отменить» 👇", ct);
            await SendMyBookingsCoreAsync(userId, active, ct);
            return;
        }

        var appointment = active[0];
        await CancelBookingCoreAsync(appointment, displayName, "отменено клиентом", notifyAdmin: true, ct);
        var service = _catalog.FindService(appointment.ServiceId);
        var master = _catalog.FindMaster(appointment.MasterId);
        await _api.SendKeyboardToUserAsync(
            userId,
            $"❌ Запись отменена\n\n{SummaryLine(service, master, appointment)}\n\n{BookingTexts.Nudge(_booking)}",
            MenuKeyboard(),
            ct);
    }

    private async Task CancelBookingCoreAsync(Appointment appointment, string actorName, string note, bool notifyAdmin, CancellationToken ct)
    {
        if (appointment.Status is not (AppointmentStatus.PendingReview or AppointmentStatus.Confirmed))
        {
            return;
        }

        appointment.Status = AppointmentStatus.Cancelled;
        appointment.Note = $"{note} ({actorName})";
        await _store.SaveAsync(appointment, ct);

        if (!notifyAdmin)
        {
            return;
        }

        var service = _catalog.FindService(appointment.ServiceId);
        var master = _catalog.FindMaster(appointment.MasterId);
        var text = $"🚫 Отмена записи\n\n{SummaryLine(service, master, appointment)}\n👤 {appointment.CustomerName}";
        foreach (var adminId in _booking.AdminUserIds)
        {
            await _api.SendTextToUserAsync(adminId, text, ct);
        }

        if (_booking.AdminUserIds.Count == 0 && _booking.SendsAdminCardsToCustomersInDemo(appointment.CustomerUserId))
        {
            await _api.SendTextToUserAsync(appointment.CustomerUserId, "🚫 (демо-режим) " + text, ct);
        }
    }

    private static bool TryMoveable(Appointment appointment, out string error)
    {
        if (appointment.Status is AppointmentStatus.PendingReview or AppointmentStatus.Confirmed)
        {
            error = string.Empty;
            return true;
        }

        error = "Эту запись уже нельзя перенести — создайте новую: /book";
        return false;
    }

    // ─── admin cards ─────────────────────────────────────────────────────────────────────

    private async Task SendAdminCardsAsync(Appointment appointment, ServiceDefinition service, MasterDefinition master, bool isMove, CancellationToken ct)
    {
        var summary = SummaryLine(service, master, appointment);
        var header = isMove ? "🔁 Заявка на перенос" : "🆕 Новая заявка";
        var text = $"{header} — {_booking.BusinessName}\n\n{summary}\n👤 {appointment.CustomerName}";

        var targets = _booking.AdminUserIds.Count > 0
            ? _booking.AdminUserIds
            : _booking.DemoMode
                ? new List<long> { appointment.CustomerUserId }
                : new List<long>();

        if (targets.Count == 0)
        {
            _logger.LogWarning("Никто не подтверждает заявки: добавьте id в Booking:AdminUserIds или включите Booking:DemoMode.");
            return;
        }

        foreach (var target in targets)
        {
            var card = target == appointment.CustomerUserId && _booking.AdminUserIds.Count == 0
                ? text + "\n\n🧪 Демо-режим: вы сейчас и клиент, и администратор — подтвердите заявку кнопкой."
                : text;
            await _api.SendKeyboardToUserAsync(target, card, AdminKeyboard(appointment.Id), ct);
        }
    }

    // ─── my bookings ─────────────────────────────────────────────────────────────────────

    private async Task SendMyBookingsAsync(long userId, CancellationToken ct)
    {
        var active = await _store.ListActiveForCustomerAsync(userId, _clock.GetUtcNow().ToUnixTimeSeconds(), ct);
        if (active.Count == 0)
        {
            await _api.SendKeyboardToUserAsync(userId, "Активных записей нет.\n\n" + BookingTexts.Nudge(_booking), MenuKeyboard(), ct);
            return;
        }

        await SendMyBookingsCoreAsync(userId, active, ct);
    }

    private async Task SendMyBookingsCoreAsync(long userId, IReadOnlyList<Appointment> appointments, CancellationToken ct)
    {
        foreach (var appointment in appointments)
        {
            var service = _catalog.FindService(appointment.ServiceId);
            var master = _catalog.FindMaster(appointment.MasterId);
            var status = appointment.Status switch
            {
                AppointmentStatus.PendingReview => "⏳ Ждёт подтверждения",
                AppointmentStatus.Confirmed => "✅ Подтверждена",
                _ => string.Empty,
            };
            var text = $"{status}\n{SummaryLine(service, master, appointment)}";
            await _api.SendKeyboardToUserAsync(userId, text, BookingCardKeyboard(appointment.Id), ct);
        }
    }

    // ─── helpers ─────────────────────────────────────────────────────────────────────────

    private async Task<IReadOnlyList<long>> GetFreeSlotsAsync(MasterDefinition master, ServiceDefinition service, DateOnly date, string? excludeId, CancellationToken ct)
    {
        var (dayStart, dayEnd) = LocalDayUnixRange(date);
        var busy = await _store.GetBusyRangesAsync(master.Id, dayStart, dayEnd, excludeId, ct);
        return ScheduleCalculator.GenerateSlots(
            date, _schedule.OpenMinute, _schedule.CloseMinute, _schedule.SlotStepMinutes,
            service.DurationMinutes, busy, _clock.GetUtcNow(), _tz, _schedule.MinLeadMinutes);
    }

    private async Task<bool> IsSlotFreeAsync(MasterDefinition master, ServiceDefinition service, long startUnix, string? excludeId, CancellationToken ct)
    {
        var (dayStart, dayEnd) = LocalDayUnixRange(ScheduleCalculator.ToLocalDate(startUnix, _tz));
        var busy = await _store.GetBusyRangesAsync(master.Id, dayStart, dayEnd, excludeId, ct);
        return !ScheduleCalculator.OverlapsAny(startUnix, startUnix + (service.DurationMinutes * 60L), busy);
    }

    private async Task ReshuffleSlotsAsync(string callbackId, ServiceDefinition service, MasterDefinition master, long aroundUnix, string? rid, string message, CancellationToken ct)
    {
        var date = ScheduleCalculator.ToLocalDate(aroundUnix, _tz);
        var slots = await GetFreeSlotsAsync(master, service, date, rid, ct);
        if (slots.Count == 0)
        {
            await AnswerDatesAsync(callbackId, service, master, rid, ct, message + "\nВ этот день свободных окон нет 🙏 Выберите другую дату:");
            return;
        }

        await AnswerEditAsync(callbackId, message + "\n\n" + SlotsText(service, master, date), SlotsKeyboard(service, master, date, slots, rid), null, ct);
    }

    private async Task AnswerDatesAsync(string callbackId, ServiceDefinition service, MasterDefinition master, string? rid, CancellationToken ct, string? header = null)
    {
        var days = await ScheduleCalculator.GetOpenDaysAsync(master.Id, service.DurationMinutes, _schedule, _store, _clock, 3, ct);
        if (days.Count == 0)
        {
            await AnswerEditAsync(callbackId, $"В ближайшие {_booking.MaxDaysAhead} дней свободных окон у мастера «{master.Name}» нет 🙏", MenuKeyboard(), "Окон нет", ct);
            return;
        }

        await AnswerEditAsync(callbackId, DatesText(service, master, header), DatesKeyboard(service, master, days, rid), null, ct);
    }

    private (long Start, long End) LocalDayUnixRange(DateOnly date)
    {
        var start = ScheduleCalculator.ToUtc(date, 0, _tz);
        return (start, start + (24 * 3600));
    }

    private Task AnswerAsync(string callbackId, string? notification, CancellationToken ct) =>
        _api.AnswerCallbackAsync(callbackId, CallbackAnswer.Notify(notification ?? "Готово"), ct);

    private Task AnswerEditAsync(string callbackId, string text, Keyboard keyboard, string? notification, CancellationToken ct) =>
        _api.AnswerCallbackAsync(
            callbackId,
            new CallbackAnswer
            {
                Notification = notification,
                Message = NewMessageBody.WithKeyboard(text, keyboard),
            },
            ct);

    private async Task StaleButtonAsync(string callbackId, CancellationToken ct)
    {
        await _api.AnswerCallbackAsync(callbackId, CallbackAnswer.Notify("Кнопка устарела — напишите /start 🙂"), ct);
    }

    // ─── texts ───────────────────────────────────────────────────────────────────────────

    private string GreetingText() => BookingTexts.Greeting(_booking);

    private string ServicesText() => "Что выбираем? 👇";

    private string MastersText(ServiceDefinition service) =>
        $"{service.DisplayLine}\n\nКого из мастеров?";

    private string DatesText(ServiceDefinition service, MasterDefinition master, string? header) =>
        $"{header ?? "Когда удобно?"}\n\n{service.Emoji} {service.Title} · 👤 {master.Name}\n⏰ Часовой пояс: {_booking.TimeZoneId}";

    private string SlotsText(ServiceDefinition service, MasterDefinition master, DateOnly date) =>
        $"{service.Emoji} {service.Title} · 👤 {master.Name}\n📅 {FormatDate(date)} · свободные окна (время {_booking.TimeZoneId}):";

    private string ConfirmText(ServiceDefinition service, MasterDefinition master, long startUnix) =>
        $"💈 {_booking.BusinessName} — проверьте запись\n\n{service.Emoji} {service.Title}\n👤 Мастер: {master.Name}\n📅 {FormatDateTime(startUnix)}\n⏱ {service.DurationMinutes} мин · {service.PriceRub.ToString("N0", Ru)} ₽\n\nВсё верно?";

    private string ReminderNote() =>
        _booking.ReminderHoursBefore > 0 ? $"⏰ Напоминание придёт за {BookingTexts.HoursWord(_booking.ReminderHoursBefore)} до визита." : string.Empty;

    private string SummaryLine(ServiceDefinition? service, MasterDefinition? master, Appointment appointment)
    {
        var title = service is null ? appointment.ServiceId : $"{service.Emoji} {service.Title}";
        var masterName = master?.Name ?? appointment.MasterId;
        return $"{title} · 👤 {masterName}\n📅 {FormatDateTime(appointment.StartUnix)}";
    }

    private string AboutText() => $"💈 {_booking.BusinessName}\n\n{_booking.About}";

    private string HelpText() =>
        "Команды:\n" +
        "/book — записаться\n" +
        "/my — мои записи\n" +
        "/cancel — отменить последнюю запись\n" +
        "/about — о заведении\n" +
        "/menu — главное меню\n\n" +
        "Запись и перенос — кнопками прямо в чате; напомним о визите заранее.";

    private string FormatDateTime(long unix) => ScheduleCalculator.ToLocal(unix, _tz).ToString("ddd, d MMM · HH:mm", Ru);

    private string FormatDate(DateOnly date) => date.ToString("ddd, d MMM", Ru);

    private string FormatDayButton(DateOnly date)
    {
        var today = ScheduleCalculator.ToLocalDate(_clock.GetUtcNow().ToUnixTimeSeconds(), _tz);
        var diff = date.DayNumber - today.DayNumber;
        var prefix = diff switch
        {
            0 => "Сегодня",
            1 => "Завтра",
            2 => "Послезавтра",
            _ => string.Empty,
        };
        var label = date.ToString("d MMM", Ru);
        return prefix.Length > 0 ? $"📅 {prefix}, {label}" : $"📅 {label}";
    }

    // ─── keyboards ───────────────────────────────────────────────────────────────────────

    private static Keyboard MenuKeyboard() => Keyboard.Builder()
        .AddRow(Button.Callback("🗓 Записаться", Payloads.Book), Button.Callback("📋 Мои записи", Payloads.Mine))
        .AddRow(Button.Callback("ℹ️ О нас", Payloads.About))
        .Build();

    private Keyboard ServicesKeyboard()
    {
        var builder = Keyboard.Builder();
        foreach (var service in _catalog.Services)
        {
            builder.AddRow(Button.Callback($"{service.Emoji} {service.Title} — {service.PriceRub.ToString("N0", Ru)} ₽", Payloads.Service(service.Id)));
        }

        builder.AddRow(Button.Callback("✖️ Отмена", Payloads.Menu));
        return builder.Build();
    }

    private Keyboard MastersKeyboard(ServiceDefinition service)
    {
        var builder = Keyboard.Builder();
        foreach (var master in _catalog.MastersFor(service))
        {
            builder.AddRow(Button.Callback($"👤 {master.Name}", Payloads.Master(service.Id, master.Id)));
        }

        builder.AddRow(Button.Callback("⬅️ Назад", Payloads.Menu));
        return builder.Build();
    }

    private Keyboard DatesKeyboard(ServiceDefinition service, MasterDefinition master, IReadOnlyList<DateOnly> days, string? rid)
    {
        var builder = Keyboard.Builder();
        foreach (var day in days)
        {
            builder.AddRow(Button.Callback(FormatDayButton(day), Payloads.Date(day, service.Id, master.Id, rid)));
        }

        builder.AddRow(Button.Callback("⬅️ Назад", Payloads.BackToMasters(service.Id)), Button.Callback("✖️ Отмена", Payloads.Menu));
        return builder.Build();
    }

    private Keyboard SlotsKeyboard(ServiceDefinition service, MasterDefinition master, DateOnly date, IReadOnlyList<long> slots, string? rid)
    {
        var builder = Keyboard.Builder();
        foreach (var chunk in slots.Take(MaxVisibleSlots).Chunk(3))
        {
            var row = chunk.Select(start => Button.Callback(FormatSlotTime(start), Payloads.Slot(start, service.Id, master.Id, rid))).ToArray();
            builder.AddRow(row);
        }

        builder.AddRow(Button.Callback("⬅️ Другой день", Payloads.BackToDates(service.Id, master.Id, rid)), Button.Callback("✖️ Отмена", Payloads.Menu));
        return builder.Build();
    }

    private string FormatSlotTime(long unix) => ScheduleCalculator.ToLocal(unix, _tz).ToString("HH:mm", Ru);

    private static Keyboard ConfirmKeyboard(ServiceDefinition service, MasterDefinition master, long startUnix, string? rid) =>
        Keyboard.Builder()
            .AddRow(Button.Callback("✅ Подтвердить запись", Payloads.Confirm(startUnix, service.Id, master.Id, rid)))
            .AddRow(Button.Callback("⬅️ Другое время", Payloads.BackToDates(service.Id, master.Id, rid)))
            .Build();

    private static Keyboard AdminKeyboard(string appointmentId) =>
        Keyboard.Builder()
            .AddRow(Button.Callback("✅ Подтвердить", Payloads.AdminApprove(appointmentId)), Button.Callback("⛔ Отклонить", Payloads.AdminDecline(appointmentId)))
            .Build();

    private static Keyboard BookingCardKeyboard(string appointmentId) =>
        Keyboard.Builder()
            .AddRow(Button.Callback("📅 Перенести", Payloads.MoveOwn(appointmentId)), Button.Callback("❌ Отменить", Payloads.CancelOwn(appointmentId)))
            .Build();

    private static Keyboard AfterSentKeyboard() =>
        Keyboard.Builder()
            .AddRow(Button.Callback("🗓 Новая запись", Payloads.Book), Button.Callback("📋 Мои записи", Payloads.Mine))
            .Build();

    private static string Key(long userId) => $"user:{userId}";
}

/// <summary>Human-readable static texts.</summary>
public static class BookingTexts
{
    public static string Greeting(BookingOptions booking) =>
        $"💈 {booking.BusinessName} — онлайн-запись\n\n" +
        $"Выберите услугу, мастера и время — администратор подтвердит запись, а мы напомним о визите.\n\nС чего начнём? 👇";

    public static string Nudge(BookingOptions booking) => "Хотите записаться снова? — /book";

    public static string HoursWord(int hours) => hours switch
    {
        1 => "час",
        2 => "2 часа",
        3 => "3 часа",
        4 => "4 часа",
        _ => $"{hours} ч.",
    };
}
