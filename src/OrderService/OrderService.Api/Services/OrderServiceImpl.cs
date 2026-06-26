using System.Collections.Concurrent;
using OrderService.Api.Infrastructure.Caching;
using OrderService.Api.Infrastructure.CosmosDb;
using OrderService.Api.Infrastructure.Resilience;
using OrderService.Api.Models;
using Microsoft.Extensions.Logging;

namespace OrderService.Api.Services;

public class OrderServiceImpl : IOrderService
{
    private readonly IOrderCosmosDbContext _cosmosDb;
    private readonly IRedisCacheService _cache;
    private readonly ISagaOrchestrator _sagaOrchestrator;
    private readonly IPollyPolicies _policies;
    private readonly ILogger<OrderServiceImpl> _logger;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _orderLocks = new();

    public OrderServiceImpl(
        IOrderCosmosDbContext cosmosDb,
        IRedisCacheService cache,
        ISagaOrchestrator sagaOrchestrator,
        IPollyPolicies policies,
        ILogger<OrderServiceImpl> logger)
    {
        _cosmosDb = cosmosDb;
        _cache = cache;
        _sagaOrchestrator = sagaOrchestrator;
        _policies = policies;
        _logger = logger;
    }

    public async Task<Order> CreateOrderAsync(CreateOrderRequest request, CancellationToken cancellationToken = default)
    {
        return await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                _logger.LogInformation("Creating order for customer {CustomerId}", request.CustomerId);

                var order = new Order
                {
                    Id = Guid.NewGuid().ToString(),
                    CustomerId = request.CustomerId,
                    Items = request.Items.Select(i => new OrderItem
                    {
                        ProductId = i.ProductId,
                        ProductName = i.ProductName,
                        Quantity = i.Quantity,
                        UnitPrice = i.UnitPrice
                    }).ToList(),
                    Status = OrderStatus.Pending,
                    TotalAmount = request.Items.Sum(i => i.Quantity * i.UnitPrice),
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };

                order = await _cosmosDb.CreateOrderAsync(order, cancellationToken);

                await _cache.SetAsync(CacheKeys.Order(order.Id), order, cancellationToken: cancellationToken);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _sagaOrchestrator.StartSagaAsync(order, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Saga execution failed for order {OrderId}", order.Id);
                        await CompensateAsync(order.Id);
                    }
                });

                _logger.LogInformation("Order {OrderId} created successfully", order.Id);
                return order;
            },
            cancellationToken);
    }

    public async Task<Order?> GetOrderAsync(string orderId, CancellationToken cancellationToken = default)
    {
        return await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                var cachedOrder = await _cache.GetAsync<Order>(CacheKeys.Order(orderId), cancellationToken);
                if (cachedOrder != null)
                {
                    _logger.LogDebug("Order {OrderId} retrieved from cache", orderId);
                    return cachedOrder;
                }

                var order = await _cosmosDb.GetOrderAsync(orderId, cancellationToken);
                if (order != null)
                {
                    await _cache.SetAsync(CacheKeys.Order(orderId), order, cancellationToken: cancellationToken);
                    _logger.LogDebug("Order {OrderId} retrieved from database and cached", orderId);
                }

                return order;
            },
            cancellationToken);
    }

    public async Task<IEnumerable<Order>> GetOrdersAsync(
        string? customerId = null,
        int skip = 0,
        int take = 20,
        CancellationToken cancellationToken = default)
    {
        return await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                if (customerId != null)
                {
                    var cachedOrders = await _cache.GetAsync<List<Order>>(
                        CacheKeys.CustomerOrders(customerId),
                        cancellationToken);
                    
                    if (cachedOrders != null)
                    {
                        _logger.LogDebug("Customer orders retrieved from cache for {CustomerId}", customerId);
                        return cachedOrders.Skip(skip).Take(take);
                    }
                }

                var orders = await _cosmosDb.GetOrdersAsync(customerId, skip, take, cancellationToken);
                var ordersList = orders.ToList();

                if (customerId != null)
                {
                    await _cache.SetAsync(
                        CacheKeys.CustomerOrders(customerId),
                        ordersList,
                        cancellationToken: cancellationToken);
                }

                _logger.LogDebug("Retrieved {Count} orders from database", ordersList.Count);
                return ordersList;
            },
            cancellationToken);
    }

    public async Task<Order?> CancelOrderAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var orderLock = _orderLocks.GetOrAdd(orderId, _ => new SemaphoreSlim(1, 1));
        await orderLock.WaitAsync(cancellationToken);

        try
        {
            return await PolicyExecutor.ExecuteAsync(
                _policies,
                async () =>
                {
                    var order = await _cosmosDb.GetOrderAsync(orderId, cancellationToken);
                    if (order == null)
                    {
                        _logger.LogWarning("Order {OrderId} not found for cancellation", orderId);
                        return null;
                    }

                    if (order.Status == OrderStatus.Completed || order.Status == OrderStatus.Cancelled)
                    {
                        _logger.LogWarning(
                            "Cannot cancel order {OrderId} with status {Status}",
                            orderId,
                            order.Status);
                        return order;
                    }

                    order.Status = OrderStatus.Cancelled;
                    order = await _cosmosDb.UpdateOrderAsync(order, cancellationToken);

                    await _cache.RemoveAsync(CacheKeys.Order(orderId), cancellationToken);
                    if (!string.IsNullOrEmpty(order.CustomerId))
                    {
                        await _cache.RemoveAsync(CacheKeys.CustomerOrders(order.CustomerId), cancellationToken);
                    }

                    var sagaState = await _cosmosDb.GetSagaStateByOrderIdAsync(orderId, cancellationToken);
                    if (sagaState != null)
                    {
                        await _sagaOrchestrator.CompensateAsync(sagaState.Id, cancellationToken);
                    }

                    _logger.LogInformation("Order {OrderId} cancelled successfully", orderId);
                    return order;
                },
                cancellationToken);
        }
        finally
        {
            orderLock.Release();
            _orderLocks.TryRemove(orderId, out _);
        }
    }

    public async Task<Order> UpdateOrderAsync(Order order, CancellationToken cancellationToken = default)
    {
        return await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                order.UpdatedAt = DateTime.UtcNow;
                order = await _cosmosDb.UpdateOrderAsync(order, cancellationToken);

                await _cache.RemoveAsync(CacheKeys.Order(order.Id), cancellationToken);
                await _cache.SetAsync(CacheKeys.Order(order.Id), order, cancellationToken: cancellationToken);

                if (!string.IsNullOrEmpty(order.CustomerId))
                {
                    await _cache.RemoveAsync(CacheKeys.CustomerOrders(order.CustomerId), cancellationToken);
                }

                _logger.LogInformation("Order {OrderId} updated successfully", order.Id);
                return order;
            },
            cancellationToken);
    }

    private async Task CompensateAsync(string orderId)
    {
        try
        {
            var sagaState = await _cosmosDb.GetSagaStateByOrderIdAsync(orderId);
            if (sagaState != null)
            {
                await _sagaOrchestrator.CompensateAsync(sagaState.Id);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Compensation failed for order {OrderId}", orderId);
        }
    }
}