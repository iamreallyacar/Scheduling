namespace TireScheduler.Api.Queries.Orders;

// Order progress (domain-model.md section 6): completed quantity over the total quantity of the
// lots of all operations, so lots of different sizes count fairly. The percentage is rounded down
// so that it reads 100 only once every lot is completed.
internal static class OrderProgressRules
{
    public static OrderProgressResponse Measure(IEnumerable<OperationResponse> operations)
    {
        LotResponse[] lots = operations.SelectMany(operation => operation.Lots).ToArray();
        long completedQuantity = lots.Where(lot => lot.Status == LotStatus.Completed).Sum(lot => (long)lot.Quantity);
        // Every order has a lot of quantity 1 or more, so the total is never 0.
        long totalQuantity = lots.Sum(lot => (long)lot.Quantity);
        return new OrderProgressResponse
        {
            CompletedQuantity = (int)Math.Min(completedQuantity, int.MaxValue),
            TotalQuantity = (int)Math.Min(totalQuantity, int.MaxValue),
            PercentComplete = (int)(completedQuantity * 100L / totalQuantity),
        };
    }
}
