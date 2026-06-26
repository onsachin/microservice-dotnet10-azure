using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using OrderService.Api.Models;
using Microsoft.Extensions.Logging;

namespace OrderService.Api.Infrastructure.CosmosDb;

public interface IOrderCosmosDbContext
{
    Task<Order?> GetOrderAsync(string orderId, CancellationToken cancellationToken = default);
    Task<Order> CreateOrderAsync(Order order, CancellationToken cancellationToken = default);
    Task<Order> UpdateOrderAsync(Order order, CancellationToken cancellationToken = default);
    Task<IEnumerable<Order>> GetOrdersAsync(string? customerId = null, int skip = 0, int take = 20, CancellationToken cancellationToken = default);
    Task<SagaState?> GetSagaStateAsync(string sagaId, CancellationToken cancellationToken = default);
    Task<SagaState?> GetSagaStateByOrderIdAsync(string orderId, CancellationToken cancellationToken = default);
    Task<SagaState> CreateSagaStateAsync(SagaState sagaState, CancellationToken cancellationToken = default);
    Task<SagaState> UpdateSagaStateAsync(SagaState sagaState, CancellationToken cancellationToken = default);
}

public class OrderCosmosDbContext : IOrderCosmosDbContext
{
    private readonly Container _ordersContainer;
    private readonly Container _sagaStateContainer;
    private readonly ILogger<OrderCosmosDbContext> _logger;
    private readonly PartitionKey _ordersPartitionKey = new("/customerId");
    private readonly PartitionKey _sagaPartitionKey = new("/orderId");

    public OrderCosmosDbContext(
        CosmosClient cosmosClient,
        IConfiguration configuration,
        ILogger<OrderCosmosDbContext> logger)
    {
        var databaseName = configuration["CosmosDb:Database"] ?? "MicroserviceDb";
        _ordersContainer = cosmosClient.GetContainer(databaseName, "Orders");
        _sagaStateContainer = cosmosClient.GetContainer(databaseName, "SagaState");
        _logger = logger;
    }

    public async Task<Order?> GetOrderAsync(string orderId, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _ordersContainer.ReadItemAsync<Order>(
                id: orderId,
                partitionKey: GetOrderPartitionKey(orderId),
                cancellationToken: cancellationToken);
            
            _logger.LogDebug("Retrieved order {OrderId}", orderId);
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _logger.LogWarning("Order {OrderId} not found", orderId);
            return null;
        }
    }

    public async Task<Order> CreateOrderAsync(Order order, CancellationToken cancellationToken = default)
    {
        var response = await _ordersContainer.CreateItemAsync(
            item: order,
            partitionKey: new PartitionKey(order.CustomerId),
            cancellationToken: cancellationToken);
        
        _logger.LogInformation("Created order {OrderId} for customer {CustomerId}", order.Id, order.CustomerId);
        return response.Resource;
    }

    public async Task<Order> UpdateOrderAsync(Order order, CancellationToken cancellationToken = default)
    {
        order.UpdatedAt = DateTime.UtcNow;
        var response = await _ordersContainer.ReplaceItemAsync(
            item: order,
            id: order.Id,
            partitionKey: new PartitionKey(order.CustomerId),
            cancellationToken: cancellationToken);
        
        _logger.LogInformation("Updated order {OrderId}", order.Id);
        return response.Resource;
    }

    public async Task<IEnumerable<Order>> GetOrdersAsync(
        string? customerId = null,
        int skip = 0,
        int take = 20,
        CancellationToken cancellationToken = default)
    {
        var queryDefinition = new QueryDefinition(
            customerId != null
                ? "SELECT * FROM o WHERE o.customerId = @customerId ORDER BY o.createdAt DESC OFFSET @skip LIMIT @take"
                : "SELECT * FROM o ORDER BY o.createdAt DESC OFFSET @skip LIMIT @take");
        
        if (customerId != null)
        {
            queryDefinition.WithParameter("@customerId", customerId);
        }
        queryDefinition
            .WithParameter("@skip", skip)
            .WithParameter("@take", take);

        var orders = new List<Order>();
        using var feedIterator = _ordersContainer.GetItemQueryIterator<Order>(queryDefinition);
        
        while (feedIterator.HasMoreResults)
        {
            var response = await feedIterator.ReadNextAsync(cancellationToken);
            orders.AddRange(response);
        }

        return orders;
    }

    public async Task<SagaState?> GetSagaStateAsync(string sagaId, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _sagaStateContainer.ReadItemAsync<SagaState>(
                id: sagaId,
                partitionKey: new PartitionKey(sagaId),
                cancellationToken: cancellationToken);
            
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<SagaState?> GetSagaStateByOrderIdAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var queryDefinition = new QueryDefinition(
            "SELECT * FROM s WHERE s.orderId = @orderId")
            .WithParameter("@orderId", orderId);

        using var feedIterator = _sagaStateContainer.GetItemQueryIterator<SagaState>(queryDefinition);
        
        if (feedIterator.HasMoreResults)
        {
            var response = await feedIterator.ReadNextAsync(cancellationToken);
            return response.FirstOrDefault();
        }

        return null;
    }

    public async Task<SagaState> CreateSagaStateAsync(SagaState sagaState, CancellationToken cancellationToken = default)
    {
        var response = await _sagaStateContainer.CreateItemAsync(
            item: sagaState,
            partitionKey: new PartitionKey(sagaState.OrderId),
            cancellationToken: cancellationToken);
        
        _logger.LogInformation("Created saga state {SagaId} for order {OrderId}", sagaState.Id, sagaState.OrderId);
        return response.Resource;
    }

    public async Task<SagaState> UpdateSagaStateAsync(SagaState sagaState, CancellationToken cancellationToken = default)
    {
        sagaState.UpdatedAt = DateTime.UtcNow;
        var response = await _sagaStateContainer.ReplaceItemAsync(
            item: sagaState,
            id: sagaState.Id,
            partitionKey: new PartitionKey(sagaState.OrderId),
            cancellationToken: cancellationToken);
        
        _logger.LogInformation("Updated saga state {SagaId}", sagaState.Id);
        return response.Resource;
    }

    private static PartitionKey GetOrderPartitionKey(string orderId)
    {
        return new PartitionKey(orderId);
    }
}