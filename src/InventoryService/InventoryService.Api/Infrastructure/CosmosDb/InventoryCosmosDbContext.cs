using Microsoft.Azure.Cosmos;
using InventoryService.Api.Models;
using Microsoft.Extensions.Logging;

namespace InventoryService.Api.Infrastructure.CosmosDb;

public interface IInventoryCosmosDbContext
{
    Task<Inventory?> GetInventoryAsync(string productId, CancellationToken cancellationToken = default);
    Task<Inventory> CreateInventoryAsync(Inventory inventory, CancellationToken cancellationToken = default);
    Task<Inventory> UpdateInventoryAsync(Inventory inventory, CancellationToken cancellationToken = default);
    Task<IEnumerable<Inventory>> GetAllInventoryAsync(int skip = 0, int take = 20, CancellationToken cancellationToken = default);
    Task<Inventory> ReserveInventoryAsync(string productId, int quantity, CancellationToken cancellationToken = default);
    Task<Inventory> ReleaseInventoryAsync(string productId, int quantity, CancellationToken cancellationToken = default);
}

public class InventoryCosmosDbContext : IInventoryCosmosDbContext
{
    private readonly Container _container;
    private readonly ILogger<InventoryCosmosDbContext> _logger;

    public InventoryCosmosDbContext(
        CosmosClient cosmosClient,
        IConfiguration configuration,
        ILogger<InventoryCosmosDbContext> logger)
    {
        var databaseName = configuration["CosmosDb:Database"] ?? "MicroserviceDb";
        _container = cosmosClient.GetContainer(databaseName, "Inventory");
        _logger = logger;
    }

    public async Task<Inventory?> GetInventoryAsync(string productId, CancellationToken cancellationToken = default)
    {
        try
        {
            var queryDefinition = new QueryDefinition(
                "SELECT * FROM i WHERE i.productId = @productId")
                .WithParameter("@productId", productId);

            using var feedIterator = _container.GetItemQueryIterator<Inventory>(queryDefinition);
            
            if (feedIterator.HasMoreResults)
            {
                var response = await feedIterator.ReadNextAsync(cancellationToken);
                var item = response.FirstOrDefault();
                
                if (item != null)
                {
                    _logger.LogDebug("Retrieved inventory for product {ProductId}", productId);
                }
                
                return item;
            }

            return null;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _logger.LogWarning("Inventory for product {ProductId} not found", productId);
            return null;
        }
    }

    public async Task<Inventory> CreateInventoryAsync(Inventory inventory, CancellationToken cancellationToken = default)
    {
        var response = await _container.CreateItemAsync(
            item: inventory,
            partitionKey: new PartitionKey(inventory.ProductId),
            cancellationToken: cancellationToken);
        
        _logger.LogInformation(
            "Created inventory for product {ProductId} with quantity {Quantity}",
            inventory.ProductId,
            inventory.TotalQuantity);
        
        return response.Resource;
    }

    public async Task<Inventory> UpdateInventoryAsync(Inventory inventory, CancellationToken cancellationToken = default)
    {
        inventory.UpdatedAt = DateTime.UtcNow;
        var response = await _container.ReplaceItemAsync(
            item: inventory,
            id: inventory.Id,
            partitionKey: new PartitionKey(inventory.ProductId),
            cancellationToken: cancellationToken);
        
        _logger.LogInformation("Updated inventory for product {ProductId}", inventory.ProductId);
        return response.Resource;
    }

    public async Task<IEnumerable<Inventory>> GetAllInventoryAsync(
        int skip = 0,
        int take = 20,
        CancellationToken cancellationToken = default)
    {
        var queryDefinition = new QueryDefinition(
            "SELECT * FROM i ORDER BY i.productName OFFSET @skip LIMIT @take")
            .WithParameter("@skip", skip)
            .WithParameter("@take", take);

        var inventoryItems = new List<Inventory>();
        using var feedIterator = _container.GetItemQueryIterator<Inventory>(queryDefinition);
        
        while (feedIterator.HasMoreResults)
        {
            var response = await feedIterator.ReadNextAsync(cancellationToken);
            inventoryItems.AddRange(response);
        }

        _logger.LogDebug("Retrieved {Count} inventory items", inventoryItems.Count);
        return inventoryItems;
    }

    public async Task<Inventory> ReserveInventoryAsync(
        string productId,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        var inventory = await GetInventoryAsync(productId, cancellationToken);
        
        if (inventory == null)
        {
            throw new InvalidOperationException($"Inventory for product {productId} not found");
        }

        if (inventory.AvailableQuantity < quantity)
        {
            throw new InvalidOperationException(
                $"Insufficient inventory. Available: {inventory.AvailableQuantity}, Requested: {quantity}");
        }

        var originalAvailable = inventory.AvailableQuantity;
        
        inventory.AvailableQuantity -= quantity;
        inventory.ReservedQuantity += quantity;
        inventory.UpdatedAt = DateTime.UtcNow;

        try
        {
            var response = await _container.ReplaceItemAsync(
                item: inventory,
                id: inventory.Id,
                partitionKey: new PartitionKey(inventory.ProductId),
                cancellationToken: cancellationToken);
            
            _logger.LogInformation(
                "Reserved {Quantity} units of product {ProductId}. Available: {Before} -> {After}",
                quantity,
                productId,
                originalAvailable,
                inventory.AvailableQuantity);
            
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            _logger.LogWarning(
                "Optimistic concurrency conflict when reserving inventory for {ProductId}",
                productId);
            throw new InvalidOperationException("Concurrent inventory update detected. Please retry.");
        }
    }

    public async Task<Inventory> ReleaseInventoryAsync(
        string productId,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        var inventory = await GetInventoryAsync(productId, cancellationToken);
        
        if (inventory == null)
        {
            throw new InvalidOperationException($"Inventory for product {productId} not found");
        }

        var originalReserved = inventory.ReservedQuantity;
        
        inventory.ReservedQuantity = Math.Max(0, inventory.ReservedQuantity - quantity);
        inventory.AvailableQuantity += quantity;
        inventory.UpdatedAt = DateTime.UtcNow;

        var response = await _container.ReplaceItemAsync(
            item: inventory,
            id: inventory.Id,
            partitionKey: new PartitionKey(inventory.ProductId),
            cancellationToken: cancellationToken);
        
        _logger.LogInformation(
            "Released {Quantity} units of product {ProductId}. Reserved: {Before} -> {After}",
            quantity,
            productId,
            originalReserved,
            inventory.ReservedQuantity);
        
        return response.Resource;
    }
}