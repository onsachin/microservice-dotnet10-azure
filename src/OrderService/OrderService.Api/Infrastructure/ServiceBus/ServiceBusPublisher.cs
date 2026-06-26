using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using OrderService.Api.Infrastructure.Resilience;

namespace OrderService.Api.Infrastructure.ServiceBus;

public interface IServiceBusPublisher
{
    Task PublishOrderCreatedAsync<T>(string topicName, T message, CancellationToken cancellationToken = default) where T : class;
    Task PublishAsync<T>(string topicName, T message, string correlationId, CancellationToken cancellationToken = default) where T : class;
}

public class ServiceBusPublisher : IServiceBusPublisher, IAsyncDisposable
{
    private readonly ServiceBusClient _client;
    private readonly ServiceBusSender _orderTopicSender;
    private readonly ServiceBusSender _inventoryTopicSender;
    private readonly IPollyPolicies _policies;
    private readonly ILogger<ServiceBusPublisher> _logger;
    private readonly JsonSerializerOptions _jsonOptions;
    private bool _disposed;

    public ServiceBusPublisher(
        ServiceBusClient client,
        IPollyPolicies policies,
        ILogger<ServiceBusPublisher> logger,
        IConfiguration configuration)
    {
        _client = client;
        _policies = policies;
        _logger = logger;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        var orderTopic = configuration["ServiceBus:OrderTopic"] ?? "orders/order-events";
        var inventoryTopic = configuration["ServiceBus:InventoryTopic"] ?? "inventory/inventory-events";

        _orderTopicSender = _client.CreateSender(orderTopic);
        _inventoryTopicSender = _client.CreateSender(inventoryTopic);
    }

    public async Task PublishOrderCreatedAsync<T>(string topicName, T message, CancellationToken cancellationToken = default) where T : class
    {
        await PublishAsync(topicName, message, Guid.NewGuid().ToString(), cancellationToken);
    }

    public async Task PublishAsync<T>(
        string topicName,
        T message,
        string correlationId,
        CancellationToken cancellationToken = default) where T : class
    {
        await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                var serviceBusMessage = CreateServiceBusMessage(message, correlationId);
                var sender = GetSender(topicName);

                await sender.SendMessageAsync(serviceBusMessage, cancellationToken);
                
                _logger.LogInformation(
                    "Published message to topic {TopicName} with correlation ID {CorrelationId}",
                    topicName,
                    correlationId);
            },
            cancellationToken);
    }

    private ServiceBusMessage CreateServiceBusMessage<T>(T message, string correlationId) where T : class
    {
        var body = JsonSerializer.Serialize(message, _jsonOptions);
        var serviceBusMessage = new ServiceBusMessage
        {
            Body = new BinaryData(body),
            CorrelationId = correlationId,
            ContentType = "application/json",
            MessageId = Guid.NewGuid().ToString(),
            Subject = typeof(T).Name,
            ApplicationProperties =
            {
                ["Source"] = "OrderService",
                ["Timestamp"] = DateTime.UtcNow.ToString("O"),
                ["Version"] = "1.0"
            }
        };

        return serviceBusMessage;
    }

    private ServiceBusSender GetSender(string topicName)
    {
        return topicName.Contains("inventory", StringComparison.OrdinalIgnoreCase)
            ? _inventoryTopicSender
            : _orderTopicSender;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        
        await _orderTopicSender.DisposeAsync();
        await _inventoryTopicSender.DisposeAsync();
        _disposed = true;
    }
}

public static class ServiceBusTopics
{
    public const string OrderEvents = "orders/order-events";
    public const string InventoryEvents = "inventory/inventory-events";
}