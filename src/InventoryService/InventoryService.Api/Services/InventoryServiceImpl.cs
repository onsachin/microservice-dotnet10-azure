using System.Collections.Concurrent;
using InventoryService.Api.Infrastructure.Caching;
using InventoryService.Api.Infrastructure.CosmosDb;
using InventoryService.Api.Infrastructure.Resilience;
using InventoryService.Api.Models;
using Microsoft.Extensions.Logging;

namespace InventoryService.Api.Services;

public class InventoryServiceImpl : IInventoryService
{
    private readonly IInventoryCosmosDbContext _cosmosDb;
    private readonly IRedisCacheService _cache;
    private readonly IBulkheadService _bulkhead;
    private readonly IPollyPolicies _policies;
    private readonly ILogger<InventoryServiceImpl> _logger;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _inventoryLocks = new();

    public InventoryServiceImpl(
        IInventoryCosmosDbContext cosmosDb,
        IRedisCacheService cache,
        IBulkheadService bulkhead,
        IPollyPolicies policies,
        ILogger<InventoryServiceImpl> logger)
    {
        _cosmosDb = cosmosDb;
        _cache = cache;
        _bulkhead = bulkhead;
        _policies = policies;
        _logger = logger;
    }

    public async Task<Inventory> CreateInventoryAsync(Inventory inventory, CancellationToken cancellationToken = default)
    {
        return await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                _logger.LogInformation("Creating inventory for product {ProductId}", inventory.ProductId);

                var existing = await _cosmosDb.GetInventoryAsync(inventory.ProductId, cancellationToken);
                if (existing != null)
                {
                    throw new InvalidOperationException($"Inventory for product {inventory.ProductId} already exists");
                }

                inventory = await _cosmosDb.CreateInventoryAsync(inventory, cancellationToken);
                await _cache.SetAsync(CacheKeys.Inventory(inventory.ProductId), inventory);

                _logger.LogInformation("Inventory created for product {ProductId}", inventory.ProductId);
                return inventory;
            },
            cancellationToken);
    }

    public async Task<Inventory?> GetInventoryAsync(string productId, CancellationToken cancellationToken = default)
    {
        return await _bulkhead.ExecuteQueryAsync(async () =>
        {
            return await PolicyExecutor.ExecuteAsync(
                _policies,
                async () =>
                {
                    var cached = await _cache.GetOrSetAsync(
                        CacheKeys.Inventory(productId),
                        async () => await _cosmosDb.GetInventoryAsync(productId, cancellationToken) ?? new Inventory { ProductId = productId },
                        TimeSpan.FromMinutes(5),
                        cancellationToken);

                    return cached.ProductId == productId ? cached : null;
                },
                cancellationToken);
        }, cancellationToken);
    }

    public async Task<IEnumerable<Inventory>> GetAllInventoryAsync(
        int skip = 0,
        int take = 20,
        CancellationToken cancellationToken = default)
    {
        return await _bulkhead.ExecuteQueryAsync(async () =>
        {
            return await PolicyExecutor.ExecuteAsync(
                _policies,
                async () =>
                {
                    var cached = await _cache.GetAsync<List<Inventory>>(CacheKeys.AllInventory(), cancellationToken);
                    if (cached != null)
                    {
                        _logger.LogDebug("Retrieved all inventory from cache");
                        return cached.Skip(skip).Take(take);
                    }

                    var inventoryItems = await _cosmosDb.GetAllInventoryAsync(skip, take, cancellationToken);
                    var inventoryList = inventoryItems.ToList();

                    await _cache.SetAsync(CacheKeys.AllInventory(), inventoryList, TimeSpan.FromMinutes(2), cancellationToken);

                    return inventoryList;
                },
                cancellationToken);
        }, cancellationToken);
    }

    public async Task<(bool Success, string? Reason)> ReserveInventoryAsync(
        string productId,
        int quantity,
        string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        return await _bulkhead.ExecuteReserveAsync(async () =>
        {
            return await PolicyExecutor.ExecuteAsync(
                _policies,
                async () =>
                {
                    var inventoryLock = _inventoryLocks.GetOrAdd(productId, _ => new SemaphoreSlim(1, 1));
                    await inventoryLock.WaitAsync(cancellationToken);

                    try
                    {
                        _logger.LogInformation(
                            "Reserving {Quantity} units of product {ProductId}. CorrelationId: {CorrelationId}",
                            quantity,
                            productId,
                            correlationId);

                        var inventory = await _cosmosDb.GetInventoryAsync(productId, cancellationToken);
                        
                        if (inventory == null)
                        {
                            _logger.LogWarning("Inventory not found for product {ProductId}", productId);
                            return (false, $"Inventory not found for product {productId}");
                        }

                        if (inventory.AvailableQuantity < quantity)
                        {
                            _logger.LogWarning(
                                "Insufficient inventory for product {ProductId}. Available: {Available}, Requested: {Requested}",
                                productId,
                                inventory.AvailableQuantity,
                                quantity);
                            return (false, $"Insufficient inventory. Available: {inventory.AvailableQuantity}");
                        }

                        await _cosmosDb.ReserveInventoryAsync(productId, quantity, cancellationToken);
                        await _cache.RemoveAsync(CacheKeys.Inventory(productId), cancellationToken);
                        await _cache.RemoveAsync(CacheKeys.AllInventory(), cancellationToken);

                        _logger.LogInformation(
                            "Successfully reserved {Quantity} units of product {ProductId}",
                            quantity,
                            productId);
                        
                        return (true, (string?)null);
                    }
                    finally
                    {
                        inventoryLock.Release();
                        _inventoryLocks.TryRemove(productId, out _);
                    }
                },
                cancellationToken);
        }, cancellationToken);
    }

    public async Task<(bool Success, string? Reason)> ReleaseInventoryAsync(
        string productId,
        int quantity,
        string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        return await _bulkhead.ExecuteReleaseAsync(async () =>
        {
            return await PolicyExecutor.ExecuteAsync(
                _policies,
                async () =>
                {
                    var inventoryLock = _inventoryLocks.GetOrAdd(productId, _ => new SemaphoreSlim(1, 1));
                    await inventoryLock.WaitAsync(cancellationToken);

                    try
                    {
                        _logger.LogInformation(
                            "Releasing {Quantity} units of product {ProductId}. CorrelationId: {CorrelationId}",
                            quantity,
                            productId,
                            correlationId);

                        var inventory = await _cosmosDb.GetInventoryAsync(productId, cancellationToken);
                        
                        if (inventory == null)
                        {
                            _logger.LogWarning("Inventory not found for product {ProductId}", productId);
                            return (false, $"Inventory not found for product {productId}");
                        }

                        await _cosmosDb.ReleaseInventoryAsync(productId, quantity, cancellationToken);
                        await _cache.RemoveAsync(CacheKeys.Inventory(productId), cancellationToken);
                        await _cache.RemoveAsync(CacheKeys.AllInventory(), cancellationToken);

                        _logger.LogInformation(
                            "Successfully released {Quantity} units of product {ProductId}",
                            quantity,
                            productId);
                        
                        return (true, (string?)null);
                    }
                    finally
                    {
                        inventoryLock.Release();
                        _inventoryLocks.TryRemove(productId, out _);
                    }
                },
                cancellationToken);
        }, cancellationToken);
    }

    public async Task<Inventory> AdjustInventoryAsync(
        string productId,
        int quantity,
        string reason,
        CancellationToken cancellationToken = default)
    {
        return await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                var inventoryLock = _inventoryLocks.GetOrAdd(productId, _ => new SemaphoreSlim(1, 1));
                await inventoryLock.WaitAsync(cancellationToken);

                try
                {
                    _logger.LogInformation(
                        "Adjusting inventory for product {ProductId}. Quantity: {Quantity}, Reason: {Reason}",
                        productId,
                        quantity,
                        reason);

                    var inventory = await _cosmosDb.GetInventoryAsync(productId, cancellationToken);
                    
                    if (inventory == null)
                    {
                        throw new InvalidOperationException($"Inventory not found for product {productId}");
                    }

                    inventory.TotalQuantity += quantity;
                    inventory.AvailableQuantity = Math.Max(0, inventory.AvailableQuantity + quantity);
                    
                    if (inventory.AvailableQuantity > inventory.TotalQuantity)
                    {
                        inventory.AvailableQuantity = inventory.TotalQuantity;
                    }

                    inventory = await _cosmosDb.UpdateInventoryAsync(inventory, cancellationToken);
                    await _cache.RemoveAsync(CacheKeys.Inventory(productId), cancellationToken);
                    await _cache.RemoveAsync(CacheKeys.AllInventory(), cancellationToken);

                    _logger.LogInformation(
                        "Inventory adjusted for product {ProductId}. New total: {Total}, Available: {Available}",
                        productId,
                        inventory.TotalQuantity,
                        inventory.AvailableQuantity);
                    
                    return inventory;
                }
                finally
                {
                    inventoryLock.Release();
                    _inventoryLocks.TryRemove(productId, out _);
                }
            },
            cancellationToken);
    }
}