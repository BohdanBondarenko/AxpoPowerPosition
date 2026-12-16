using PowerPosition.Core.Domain;

namespace PowerPosition.Core.Abstractions;

public interface IPositionWriter
{
    /// <returns>Where the position was written, for logging.</returns>
    Task<string> WriteAsync(DateTimeOffset extractTime, IReadOnlyList<HourlyPosition> position, CancellationToken cancellationToken);
}
