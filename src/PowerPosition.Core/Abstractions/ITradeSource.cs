using PowerPosition.Core.Domain;

namespace PowerPosition.Core.Abstractions;

public interface ITradeSource
{
    Task<IReadOnlyList<Trade>> GetTradesAsync(DateOnly tradingDate, CancellationToken cancellationToken);
}
