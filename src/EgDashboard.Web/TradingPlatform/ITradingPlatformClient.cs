namespace EgDashboard.Web.TradingPlatform;

public interface ITradingPlatformClient
{
    Task<TradingIdentity> GetIdentityAsync(CancellationToken cancellationToken = default);

    Task<TradingEnergyCommunity> GetEnergyCommunityAsync(
        Guid energyCommunityId,
        CancellationToken cancellationToken = default);

    Task<TradingEnergyCommunity> UpdateEnergyCommunityAsync(
        Guid energyCommunityId,
        TradingEnergyCommunityUpdate profile,
        CancellationToken cancellationToken = default);

    Task<TradingMarket[]> ListMarketsAsync(
        TradingMarketStatus? status = null,
        CancellationToken cancellationToken = default);

    Task<TradingMarket> GetMarketAsync(DateOnly deliveryDate, CancellationToken cancellationToken = default);

    Task<TradingPosition> SubmitPositionAsync(
        TradingPositionRequest position,
        Guid idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<TradingPosition[]> ListPositionsAsync(
        TradingPositionFilters? filters = null,
        CancellationToken cancellationToken = default);

    Task<TradingPosition> GetPositionAsync(Guid positionId, CancellationToken cancellationToken = default);

    Task<TradingPosition> UpdatePositionAsync(
        Guid positionId,
        TradingPositionUpdate position,
        CancellationToken cancellationToken = default);

    Task<TradingPosition> CancelPositionAsync(Guid positionId, CancellationToken cancellationToken = default);

    Task<TradingAllocation[]> ListAllocationsAsync(
        DateOnly deliveryDate,
        TradingAllocationFilters? filters = null,
        CancellationToken cancellationToken = default);

    Task<TradingTrade[]> ListTradesAsync(
        DateOnly deliveryDate,
        TradingTradeFilters? filters = null,
        CancellationToken cancellationToken = default);
}
