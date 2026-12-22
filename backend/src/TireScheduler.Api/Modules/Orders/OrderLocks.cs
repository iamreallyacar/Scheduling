using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Database;

namespace TireScheduler.Api.Modules.Orders;

internal sealed class OrderLocks(OrdersDbContext context, RequestTransaction requestTransaction) : IOrderLocks
{
    public async Task<bool> LockOrderAsync(int orderId, CancellationToken cancellationToken)
    {
        requestTransaction.Join(context);
        return await context.LockRowAsync<Order>(orderId, cancellationToken);
    }

    public async Task LockEveryOrderAsync(CancellationToken cancellationToken)
    {
        requestTransaction.Join(context);
        foreach (int orderId in await context.Orders.IgnoreQueryFilters().OrderBy(order => order.Id).Select(order => order.Id).ToListAsync(cancellationToken))
        {
            await context.LockRowAsync<Order>(orderId, cancellationToken);
        }
    }
}
