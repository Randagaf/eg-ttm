using System.Globalization;
using System.Net;
using EgTtm.Trader.Contracts;
using EgTtm.TradingPlatform;

namespace EgTtm.Trader;

/// <summary>
/// The trader's daily job (architecture.md "Daily flow of the trader"): for the next delivery day get
/// the market and the forecast, compute E_net, and keep at most one matching position on the platform
/// while the market accepts changes; afterwards collect status, allocation and trades. Every step is
/// stored with its reason (history). Only community totals ever leave the trader.
/// One run at a time.
/// </summary>
public sealed class TraderService(
    ITradingPlatformClient platform,
    IForecastSource forecasts,
    TraderStore store,
    [FromKeyedServices(TraderClock.Key)] TimeProvider clock,
    ILogger<TraderService> logger)
{
    public static readonly TimeZoneInfo Vienna = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");

    private readonly SemaphoreSlim _gate = new(1, 1);

    private DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>Tomorrow in Vienna: the delivery day the day-ahead position is for.</summary>
    public DateOnly NextDeliveryDay => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now, Vienna).DateTime).AddDays(1);

    /// <summary>True from <c>Trader:RunAtLocalTime</c> (Vienna) on.</summary>
    public bool IsPlanningTime(TimeOnly runAt) => TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now, Vienna).DateTime) >= runAt;

    /// <summary>Plans one delivery day (default: the next one) if <paramref name="plan"/>, then refreshes every unfinished day.</summary>
    public async Task<RunResultDto> RunAsync(DateOnly? deliveryDate, bool plan, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var started = Now;
            var touched = new SortedSet<DateOnly>();
            if (plan)
            {
                var day = deliveryDate ?? NextDeliveryDay;
                await PlanAsync(day, cancellationToken);
                touched.Add(day);
            }

            // Results of every unfinished day; a day planned in this run waits for the next one.
            foreach (var state in store.Unfinished().Where(s => !touched.Contains(s.DeliveryDate)))
            {
                await RefreshAsync(state, cancellationToken);
                touched.Add(state.DeliveryDate);
            }

            return new RunResultDto(started, touched.Select(Describe).OfType<DeliveryDayDto>().ToList());
        }
        finally
        {
            _gate.Release();
        }
    }

    public DeliveryDayDto? Describe(DateOnly day) => store.Get(day) is { } state ? ToDto(state) : null;

    public IReadOnlyList<DeliveryDayDto> Describe(DateOnly from, DateOnly to) => store.Range(from, to).Select(ToDto).ToList();

    // ---------------------------------------------------------------- planning

    private async Task PlanAsync(DateOnly day, CancellationToken ct)
    {
        var state = store.Get(day) ?? new DeliveryDayState { DeliveryDate = day, Status = TraderStatus.NoMarket, CreatedAt = Now, UpdatedAt = Now };
        if (state.Status is TraderStatus.Closed or TraderStatus.Settled or TraderStatus.Rejected or TraderStatus.MarketFailed)
        {
            return; // the trade is closed: corrections only go into history and deviation analysis
        }

        TradingMarket market;
        try
        {
            market = await platform.GetMarketAsync(day, ct);
        }
        catch (TradingPlatformException ex) when (ex.StatusCode == HttpStatusCode.NotFound && state.Platform is null)
        {
            Save(state, TraderStatus.NoMarket, "No market for this delivery day on the platform.", "market", $"404 {ex.ErrorCode}");
            return;
        }
        catch (Exception ex) when (IsPlatformFailure(ex))
        {
            Fail(state, ex, "market");
            return;
        }

        state.Market = ToDto(market);

        // An unconfirmed submission first: same key and body, so the platform never books it twice.
        if (state.Pending is not null && await SendPendingAsync(state, ct) == SendOutcome.Stopped)
        {
            return;
        }

        if (market.Status != TradingMarketStatus.OPEN || Now >= market.ClosesAt)
        {
            if (state.Platform is null)
            {
                Save(state, TraderStatus.TooLate, $"The market closed at {market.ClosesAt:O} before a position was sent.", "too late", market.Status.ToString());
            }
            else
            {
                Save(state, state.Status, state.StatusReason, "market closed", "No more changes to the position (correction after close goes only into history).");
                await RefreshAsync(state, ct); // status, rejection or result from the platform
            }

            return;
        }

        Forecast forecast;
        try
        {
            forecast = await forecasts.GetAsync(day, ct);
        }
        catch (ForecastUnavailableException ex)
        {
            if (OpenPosition(state) is null)
            {
                Save(state, TraderStatus.ForecastUnavailable, ex.Message, "forecast unavailable", ex.Message);
            }
            else
            {
                Save(state, state.Status, state.StatusReason, "forecast unavailable", $"{ex.Message} The open position stays as it is.");
            }

            return;
        }

        var planned = PositionPlanner.Plan(forecast);
        state.Forecast = new ForecastDto(forecast.Source, forecast.Version, forecast.ProductionKwh, forecast.ConsumptionKwh, forecast.BasedOn, forecast.RetrievedAt,
            forecast.NetKwh,
            forecast.Ait is { } a ? new AitForecastInfoDto(a.RequestId, a.BacktestMaeNetKwh, a.BacktestDays, a.NetKwhLower, a.NetKwhUpper, a.UncertaintyLevel, a.WeatherSource, a.WeatherFallback) : null,
            forecast.FallbackReason);
        state.NetKwh = planned.NetKwh;
        state.PositionType = planned.Type?.ToString();
        state.QuantityKwh = planned.IsZero ? null : planned.QuantityKwh;

        // Twice at most: after adopting a position the platform already had, decide again.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var open = OpenPosition(state);
            var openType = open?.Type is { } t ? Enum.Parse<TradingPositionType>(t) : (TradingPositionType?)null;
            switch (PositionPlanner.Decide(planned, openType, open?.QuantityKwh))
            {
                case PositionAction.None:
                    KeepAsIs(state, planned);
                    return;
                case PositionAction.Submit:
                    if (await SubmitAsync(state, planned, ct) == SendOutcome.Adopted)
                    {
                        continue;
                    }

                    return;
                case PositionAction.Update:
                    await UpdateAsync(state, planned, ct);
                    return;
                case PositionAction.Cancel:
                    if (await CancelAsync(state, "the forecast now gives 0 kWh", ct))
                    {
                        Save(state, TraderStatus.ZeroPosition, "E_net rounds to 0 kWh: the open position was cancelled, no trade message.", "zero", $"E_net {planned.NetKwh:0.000} kWh");
                    }

                    return;
                case PositionAction.Replace:
                    if (await CancelAsync(state, "the type changes", ct) && await SubmitAsync(state, planned, ct) == SendOutcome.Adopted)
                    {
                        continue;
                    }

                    return;
            }
        }
    }

    private enum SendOutcome
    {
        /// <summary>The platform accepted our submission.</summary>
        Sent,

        /// <summary>The platform already had a position for the day; we took it over (decide again).</summary>
        Adopted,

        /// <summary>Retry later (same key) or a final error: stop this run for the day.</summary>
        Stopped,
    }

    private void KeepAsIs(DeliveryDayState state, PlannedPosition planned)
    {
        if (planned.IsZero)
        {
            Save(state, TraderStatus.ZeroPosition, "E_net rounds to 0 kWh: no trade message.", "zero", $"E_net {planned.NetKwh:0.000} kWh");
        }
        else
        {
            Save(state, TraderStatus.Submitted, null, "unchanged", $"{planned.Type} {planned.QuantityKwh} kWh is already on the platform.");
        }
    }

    /// <summary>Stores the intent with a new idempotency key before anything is sent, then sends it.</summary>
    private Task<SendOutcome> SubmitAsync(DeliveryDayState state, PlannedPosition planned, CancellationToken ct)
    {
        state.Pending = new DeliveryDayState.PendingSubmission(Guid.NewGuid(), planned.Type!.Value.ToString(), planned.QuantityKwh);
        Save(state, TraderStatus.PendingSubmission, "Stored before sending.", "prepared", $"{planned.Type} {planned.QuantityKwh} kWh, idempotency key {state.Pending.IdempotencyKey}");
        return SendPendingAsync(state, ct);
    }

    /// <summary>Sends the stored submission with its key and body.</summary>
    private async Task<SendOutcome> SendPendingAsync(DeliveryDayState state, CancellationToken ct)
    {
        var pending = state.Pending!;
        try
        {
            var position = await platform.SubmitPositionAsync(
                new TradingPositionRequest { DeliveryDate = state.DeliveryDate, Type = Enum.Parse<TradingPositionType>(pending.Type), QuantityKwh = pending.QuantityKwh },
                pending.IdempotencyKey,
                ct);
            state.Pending = null;
            state.LastError = null;
            Adopt(state, position, pending.IdempotencyKey);
            Save(state, TraderStatus.Submitted, null, "submitted", $"position {position.Id} {position.Type} {position.QuantityKwh} kWh");
            return SendOutcome.Sent;
        }
        catch (TradingPlatformException ex) when (IsTransient(ex))
        {
            Fail(state, ex, "submission (retried with the same key)", keepStatus: TraderStatus.PendingSubmission);
            return SendOutcome.Stopped;
        }
        catch (TradingPlatformException ex) when (ex.ErrorCode == "POSITION_ALREADY_EXISTS")
        {
            state.Pending = null;
            state.LastError = Error(ex);
            var existing = (await platform.ListPositionsAsync(new TradingPositionFilters { DeliveryDate = state.DeliveryDate, Status = TradingPositionStatus.OPEN }, ct)).FirstOrDefault();
            if (existing is null)
            {
                Save(state, TraderStatus.Error, "The platform reports a position that we cannot find.", "conflict", ex.Message);
                return SendOutcome.Stopped;
            }

            Adopt(state, existing, null);
            Save(state, TraderStatus.Submitted, null, "adopted", $"the platform already had position {existing.Id}");
            return SendOutcome.Adopted;
        }
        catch (TradingPlatformException ex) when (ex.ErrorCode == "MARKET_CLOSED")
        {
            state.Pending = null;
            state.LastError = Error(ex);
            Save(state, state.Platform is null ? TraderStatus.TooLate : state.Status, "The market closed before the position was accepted.", "too late", ex.Message);
            return SendOutcome.Stopped;
        }
        catch (TradingPlatformException ex)
        {
            state.Pending = null;
            Fail(state, ex, "submission", keepStatus: TraderStatus.Error);
            return SendOutcome.Stopped;
        }
        catch (Exception ex) when (IsPlatformFailure(ex))
        {
            Fail(state, ex, "submission (retried with the same key)", keepStatus: TraderStatus.PendingSubmission);
            return SendOutcome.Stopped;
        }
    }

    private async Task UpdateAsync(DeliveryDayState state, PlannedPosition planned, CancellationToken ct)
    {
        var id = state.Platform!.PositionId!.Value;
        try
        {
            var position = await platform.UpdatePositionAsync(id, new TradingPositionUpdate { QuantityKwh = planned.QuantityKwh }, ct);
            state.LastError = null;
            Adopt(state, position, state.Platform.IdempotencyKey);
            Save(state, TraderStatus.Submitted, null, "updated", $"correction before close: {position.QuantityKwh} kWh");
        }
        catch (TradingPlatformException ex) when (ex.ErrorCode is "MARKET_CLOSED" or "POSITION_NOT_MODIFIABLE")
        {
            state.LastError = Error(ex);
            Save(state, state.Status, state.StatusReason, "correction refused", $"{ex.ErrorCode}: the closed trade stays as it is.");
        }
        catch (Exception ex) when (IsPlatformFailure(ex))
        {
            Fail(state, ex, "update");
        }
    }

    private async Task<bool> CancelAsync(DeliveryDayState state, string why, CancellationToken ct)
    {
        var id = state.Platform!.PositionId!.Value;
        try
        {
            var position = await platform.CancelPositionAsync(id, ct);
            Adopt(state, position, state.Platform.IdempotencyKey);
            Save(state, state.Status, state.StatusReason, "cancelled", $"position {id} cancelled: {why}");
            return true;
        }
        catch (Exception ex) when (IsPlatformFailure(ex))
        {
            Fail(state, ex, "cancel");
            return false;
        }
    }

    // ---------------------------------------------------------------- results

    private async Task RefreshAsync(DeliveryDayState state, CancellationToken ct)
    {
        if (state.Pending is not null && state.Platform is null)
        {
            await SendPendingAsync(state, ct);
        }

        if (state.Platform?.PositionId is not { } id)
        {
            return;
        }

        try
        {
            var market = await platform.GetMarketAsync(state.DeliveryDate, ct);
            var position = await platform.GetPositionAsync(id, ct);
            state.Market = ToDto(market);
            Adopt(state, position, state.Platform.IdempotencyKey);
            var before = state.Status;

            if (position.Status == TradingPositionStatus.REJECTED)
            {
                Save(state, TraderStatus.Rejected, position.RejectionReason ?? "rejected", "rejected", $"rejection reason {position.RejectionReason}");
            }
            else if (position.Status == TradingPositionStatus.CANCELLED)
            {
                // Cancelled by us (zero or type change); nothing to collect.
            }
            else if (market.Status == TradingMarketStatus.SETTLED)
            {
                var allocation = (await platform.ListAllocationsAsync(state.DeliveryDate, cancellationToken: ct)).FirstOrDefault(a => a.PositionId == id);
                var trades = await platform.ListTradesAsync(state.DeliveryDate, new TradingTradeFilters { PositionId = id }, ct);
                state.Settlement = new SettlementDto(
                    allocation?.RequestedKwh ?? position.QuantityKwh,
                    allocation?.AllocatedKwh ?? 0m,
                    (allocation?.RequestedKwh ?? position.QuantityKwh) - (allocation?.AllocatedKwh ?? 0m),
                    allocation?.Reason ?? "NO_ALLOCATION",
                    trades.Sum(t => t.AmountEur),
                    trades.Select(t => new TradeDto(t.Id, t.Direction.ToString(), t.FromReserve, t.QuantityKwh, t.PriceEurPerKwh, t.AmountEur)).ToList());
                Save(state, TraderStatus.Settled, null, "settled",
                    $"allocated {state.Settlement.AllocatedKwh} of {state.Settlement.RequestedKwh} kWh ({state.Settlement.Reason}), {trades.Length} trades, {state.Settlement.AmountEur} EUR");
            }
            else if (market.Status == TradingMarketStatus.FAILED)
            {
                if (before != TraderStatus.MarketFailed)
                {
                    Save(state, TraderStatus.MarketFailed, market.FailureReason, "market failed", market.FailureReason ?? "");
                }
            }
            else if (market.Status == TradingMarketStatus.CLOSED || position.Status == TradingPositionStatus.CLOSED)
            {
                if (before != TraderStatus.Closed)
                {
                    Save(state, TraderStatus.Closed, "Waiting for the settlement.", "closed", $"market {market.Status}, position {position.Status}");
                }
            }
        }
        catch (Exception ex) when (IsPlatformFailure(ex))
        {
            Fail(state, ex, "results");
        }
    }

    // ---------------------------------------------------------------- helpers

    private static PlatformPositionDto? OpenPosition(DeliveryDayState state) =>
        state.Platform is { Status: "OPEN" } p ? p : null;

    private static void Adopt(DeliveryDayState state, TradingPosition position, Guid? key) =>
        state.Platform = new PlatformPositionDto(position.Id, key, position.Status.ToString(), position.RejectionReason, position.QuantityKwh, position.Type.ToString());

    private static MarketStateDto ToDto(TradingMarket market) =>
        new(market.Status.ToString(), market.ClosesAt, market.ClosedAt, market.SettledAt, market.FailureReason);

    private void Save(DeliveryDayState state, string status, string? reason, string @event, string detail)
    {
        state.Status = status;
        state.StatusReason = reason;
        state.UpdatedAt = Now;
        store.Save(state, @event, detail);
        logger.LogInformation("Delivery day {DeliveryDate}: {Event} ({Status}) {Detail}",
            state.DeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), @event, status, detail);
    }

    private void Fail(DeliveryDayState state, Exception ex, string step, string? keepStatus = null)
    {
        state.LastError = Error(ex);
        var reason = $"{step} failed: {state.LastError.Code} {state.LastError.Message}";
        state.Status = keepStatus ?? state.Status;
        state.StatusReason = reason;
        state.UpdatedAt = Now;
        store.Save(state, "error", $"{reason} (request {state.LastError.RequestId})");
        logger.LogWarning("Delivery day {DeliveryDate}: {Step} failed with {Code} (request {RequestId})",
            state.DeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), step, state.LastError.Code, state.LastError.RequestId);
    }

    private ErrorDto Error(Exception ex) => ex switch
    {
        TradingPlatformException p => new ErrorDto(p.ErrorCode ?? $"HTTP_{(int)p.StatusCode}", p.Message + (p.RetryAfter is { } r ? $" (retry after {r} s)" : string.Empty), p.RequestId, Now),
        TaskCanceledException => new ErrorDto("TIMEOUT", "The trading platform did not answer in time.", null, Now),
        _ => new ErrorDto("UNREACHABLE", ex.Message, null, Now),
    };

    /// <summary>5xx and 429: the outcome is unknown or the platform asks to wait; retry later with the same key.</summary>
    private static bool IsTransient(TradingPlatformException ex) =>
        (int)ex.StatusCode >= 500 || ex.StatusCode == HttpStatusCode.TooManyRequests;

    private static bool IsPlatformFailure(Exception ex) =>
        ex is TradingPlatformException or HttpRequestException or TaskCanceledException;

    private DeliveryDayDto ToDto(DeliveryDayState s) =>
        new(s.DeliveryDate, s.Status, s.StatusReason, s.Forecast, s.NetKwh, s.PositionType, s.QuantityKwh, s.Platform, s.Market, s.Settlement, s.LastError,
            s.CreatedAt, s.UpdatedAt, store.History(s.DeliveryDate));
}
