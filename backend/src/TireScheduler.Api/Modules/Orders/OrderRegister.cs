using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Database;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.MasterData;

namespace TireScheduler.Api.Modules.Orders;

// Create, change, cancel and delete orders. Every change of an existing
// order locks its row first, so it runs one after the other with other changes and with
// placements of its lots.
internal sealed class OrderRegister(
    OrdersDbContext context,
    IMasterDataReader masterData,
    IMasterDataLocks masterDataLocks,
    ILotPlacements lotPlacements,
    ILotProgress lotProgress,
    RequestTransaction requestTransaction,
    RequestTimeProvider clock)
{
    private static readonly Dictionary<string, string> FieldByUniqueIndex = new() { [OrdersDbContext.OrderNoIndex] = "orderNo" };

    public async Task<int> CreateAsync(OrderRequest request, CancellationToken cancellationToken)
    {
        int productId = request.ProductId.Validated();
        int quantity = request.Quantity.Validated();

        await using OpenTransaction transaction = await requestTransaction.BeginAsync(context, cancellationToken);
        GeneratedOperations generated = await GenerateAsync(productId, quantity, cancellationToken);

        Order order = new()
        {
            OrderNo = request.OrderNo.Trim(),
            CustomerName = request.CustomerName.Trim(),
            ProductId = productId,
            Quantity = quantity,
            DueDate = request.DueDate.Validated(),
            Priority = request.Priority ?? OrderPriority.Normal,
            CreatedAt = clock.GetUtcNow(),
        };
        order.Operations.AddRange(generated.Operations);
        order.Dependencies.AddRange(generated.Dependencies);
        context.Orders.Add(order);
        // The order is saved with all its rows or not at all.
        await context.SaveChangesRejectingDuplicatesAsync(FieldByUniqueIndex, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return order.Id;
    }

    public async Task UpdateAsync(int orderId, OrderRequest request, CancellationToken cancellationToken)
    {
        int productId = request.ProductId.Validated();
        int quantity = request.Quantity.Validated();

        await using OpenTransaction transaction = await requestTransaction.BeginAsync(context, cancellationToken);
        Order order = await LockAndLoadAsync(orderId, cancellationToken);
        RejectCancelled(order);

        if (productId != order.ProductId || quantity != order.Quantity)
        {
            IReadOnlyCollection<int> lotIds = await LotIdsAsync(orderId, cancellationToken);
            if (await lotPlacements.AnyPlacedInLiveVersionAsync(lotIds, cancellationToken)
                || await lotProgress.AnyStartedAsync(lotIds, cancellationToken))
            {
                throw ApiProblemException.Rejected(
                    StatusCodes.Status409Conflict,
                    ProblemCodes.OrderLocked,
                    "The product and quantity cannot change while a lot of this order is placed or started (A1).");
            }

            // Generated again from the product's current routing. The lots and
            // dependencies go with their operations (cascade), and any scenario placements of
            // the replaced lots leave with them.
            await lotPlacements.RemoveUnstartedAsync(lotIds, cancellationToken);
            GeneratedOperations generated = await GenerateAsync(productId, quantity, cancellationToken);
            await context.Operations.Where(operation => operation.OrderId == orderId).ExecuteDeleteAsync(cancellationToken);
            order.Operations.AddRange(generated.Operations);
            order.Dependencies.AddRange(generated.Dependencies);
            order.ProductId = productId;
            order.Quantity = quantity;
        }

        order.OrderNo = request.OrderNo.Trim();
        order.CustomerName = request.CustomerName.Trim();
        order.DueDate = request.DueDate.Validated();
        order.Priority = request.Priority ?? OrderPriority.Normal;
        await context.SaveChangesRejectingDuplicatesAsync(FieldByUniqueIndex, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // The placements of its lots that have not started leave the schedule in the
    // same transaction, so they stop blocking machines. Every machine is locked
    // before the order, as a working time change does, so the two never take those placement
    // rows in opposite orders.
    public async Task CancelAsync(int orderId, CancellationToken cancellationToken)
    {
        await using OpenTransaction transaction = await requestTransaction.BeginAsync(context, cancellationToken);
        await masterDataLocks.LockEveryResourceAsync(cancellationToken);
        Order order = await LockAndLoadAsync(orderId, cancellationToken);
        RejectCancelled(order);
        IReadOnlyCollection<int> lotIds = await LotIdsAsync(orderId, cancellationToken);
        if (await lotProgress.AnyInProgressAsync(lotIds, cancellationToken))
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status409Conflict,
                ProblemCodes.OrderLotInProgress,
                "This order cannot be cancelled while one of its lots is in progress.");
        }

        order.CancelledAt = clock.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken);
        await lotPlacements.RemoveUnstartedAsync(lotIds, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Only a Pending order with no placement and no progress, for orders entered by mistake.
    public async Task DeleteAsync(int orderId, CancellationToken cancellationToken)
    {
        await using OpenTransaction transaction = await requestTransaction.BeginAsync(context, cancellationToken);
        Order order = await LockAndLoadAsync(orderId, cancellationToken);
        IReadOnlyCollection<int> lotIds = await LotIdsAsync(orderId, cancellationToken);
        if (order.CancelledAt is not null
            || await lotPlacements.AnyPlacedInLiveVersionAsync(lotIds, cancellationToken)
            || await lotProgress.AnyStartedAsync(lotIds, cancellationToken))
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status409Conflict,
                ProblemCodes.OrderNotDeletable,
                "Only a pending order with no placed or started lot can be deleted. Cancel this order instead.");
        }

        order.IsDeleted = true;
        await context.SaveChangesAsync(cancellationToken);
        await lotPlacements.RemoveUnstartedAsync(lotIds, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Holds the product row until the order is saved, so the product cannot be deleted and its
    // routing cannot be replaced while the operations are generated from it.
    private async Task<GeneratedOperations> GenerateAsync(int productId, int quantity, CancellationToken cancellationToken)
    {
        if (!await masterDataLocks.LockProductAsync(productId, cancellationToken))
        {
            throw ApiProblemException.ValidationFailed("productId", "This product does not exist.");
        }

        ProductRouting routing = await masterData.FindProductRoutingAsync(productId, cancellationToken)
            ?? throw new InvalidOperationException($"Product {productId} is locked but its routing read found no product.");
        if (routing.Stages.Count == 0)
        {
            // Without stages there is nothing to schedule.
            throw ApiProblemException.ValidationFailed("productId", "This product has no routing yet, so no operations can be generated for it.");
        }

        return OperationGenerator.Generate(routing, quantity);
    }

    // Holds the order row until the transaction ends. A soft-deleted order is not found.
    private async Task<Order> LockAndLoadAsync(int orderId, CancellationToken cancellationToken)
    {
        bool isLocked = await context.LockRowAsync<Order>(orderId, cancellationToken);
        Order? order = isLocked ? await context.Orders.SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken) : null;
        return order ?? throw ApiProblemException.NotFound("This order");
    }

    private async Task<IReadOnlyCollection<int>> LotIdsAsync(int orderId, CancellationToken cancellationToken) =>
        await context.Operations
            .Where(operation => operation.OrderId == orderId)
            .SelectMany(operation => operation.Lots)
            .Select(lot => lot.Id)
            .ToListAsync(cancellationToken);

    private static void RejectCancelled(Order order)
    {
        if (order.CancelledAt is not null)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.OrderCancelled, "This order is cancelled and cannot change any more.");
        }
    }
}
