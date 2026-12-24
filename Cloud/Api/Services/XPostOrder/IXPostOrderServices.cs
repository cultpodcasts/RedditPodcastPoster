using Api.Models;

namespace Api.Services.XPostOrder;

public interface IXPostOrderGetService
{
    Task<XPostOrderGetResult> GetAsync(CancellationToken cancellationToken);
}

public interface IXPostQueueGetService
{
    Task<XPostQueueGetResult> GetAsync(CancellationToken cancellationToken);
}

public interface IXPostOrderUpdateService
{
    Task<XPostOrderUpdateResult> UpdateAsync(
        IReadOnlyList<XPostOrderItemRef> items,
        CancellationToken cancellationToken);
}
