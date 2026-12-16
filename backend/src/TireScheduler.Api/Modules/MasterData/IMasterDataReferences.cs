namespace TireScheduler.Api.Modules.MasterData;

// Ports: a module above MasterData that keeps ids of master data names the first of its
// rows that uses an item, so the item is not deleted while in use. The answer is
// the name the user knows that row by, for example "order 'SO-1'", or null when nothing uses it.
public interface IProductReferences
{
    Task<string?> FindItemUsingProductAsync(int productId, CancellationToken cancellationToken);
}

public interface IResourceTypeReferences
{
    Task<string?> FindItemUsingResourceTypeAsync(int resourceTypeId, CancellationToken cancellationToken);
}

public interface IResourceReferences
{
    Task<string?> FindItemUsingResourceAsync(int resourceId, CancellationToken cancellationToken);
}

// Port: a resource whose rows above are planned on it by its type cannot change type
//. The answer names the first placement on the resource, or is null when it has none.
public interface IResourcePlacementReferences
{
    Task<string?> FindPlacementOnResourceAsync(int resourceId, CancellationToken cancellationToken);
}
