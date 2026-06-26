using System.Text.Json;
using Azure.Messaging.ServiceBus;
using InventoryService.Api.Infrastructure.Resilience;
using InventoryService.Api.Messages;
using InventoryService.Api.Services;
using Microsoft.Extensions.Logging;

namespace InventoryService.Api.Infrastructure.ServiceBus;

public interface IServiceBusConsumer
{
    Task StartProcessingAsync(CancellationToken cancellationToken);
    Task StopProcessingAsync();
}

public class ServiceBusConsumer : IServiceBusConsumer, IAsyncDisposable
{
    private readonly ServiceBusClient _client;
    private readonly ServiceBusProcessor _orderCreatedProcessor;
    private readonly ServiceBusProcessor _inventoryReleasedProcessor;
    private readonly IInventoryService _inventoryService;
    private readonly IServiceBusPublisher _publisher;
    private readonly IPollyPolicies _policies;
    private readonly ILogger<ServiceBusConsumer> _logger;
    private bool _disposed;

    public ServiceBusConsumer(
        ServiceBusClient client,
        IInventoryService inventoryService,
        IServiceBusPublisher publisher,
        IPollyPolicies policies,
        ILogger<ServiceBusConsumer> logger,
        IConfiguration configuration)
    {
        _client = client;
        _inventoryService = inventoryService;
        _publisher = publisher;
        _policies = policies;
        _logger = logger;

        var inventoryTopic = configuration["ServiceBus:InventoryTopic"] ?? "inventory/inventory-events";
        var orderTopic = configuration["ServiceBus:OrderTopic"] ?? "orders/order-events";

        _orderCreatedProcessor = _client.CreateProcessor(
            inventoryTopic,
            "order-created-subscription",
            new ServiceBusProcessorOptions
            {
                AutoCompleteMessages = false,
                MaxConcurrentCalls = 5
            });

        _inventoryReleasedProcessor = _client.CreateProcessor(
            orderTopic,
            "inventory-released-subscription",
            new ServiceBusProcessorOptions
            {
                AutoCompleteMessages = false,
                MaxConcurrentCalls = 5
            });

        _orderCreatedProcessor.ProcessMessageAsync += ProcessOrderCreatedAsync;
        _orderCreatedProcessor.ProcessErrorAsync += ProcessErrorAsync;

        _inventoryReleasedProcessor.ProcessMessageAsync += ProcessInventoryReleasedAsync;
        _inventoryReleasedProcessor.ProcessErrorAsync += ProcessErrorAsync;
    }

    public async Task StartProcessingAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting Service Bus message processing");
        await _orderCreatedProcessor.StartProcessingAsync(cancellationToken);
        await _inventoryReleasedProcessor.StartProcessingAsync(cancellationToken);
    }

    public async Task StopProcessingAsync()
    {
        _logger.LogInformation("Stopping Service Bus message processing");
        await _orderCreatedProcessor.StopProcessingAsync();
        await _inventoryReleasedProcessor.StopProcessingAsync();
    }

    private async Task ProcessOrderCreatedAsync(ProcessMessageEventArgs args)
    {
        var correlationId = args.Message.CorrelationId;
        
        try
        {
            _logger.LogInformation(
                "Processing OrderCreated message. CorrelationId: {CorrelationId}",
                correlationId);

            var body = args.Message.Body.ToString();
            var orderCreatedMessage = JsonSerializer.Deserialize<OrderCreatedMessage>(body);

            if (orderCreatedMessage == null)
            {
                _logger.LogWarning("Failed to deserialize OrderCreated message");
                await args.AbandonMessageAsync(args.Message);
                return;
            }

            foreach (var item in orderCreatedMessage.Items)
            {
                await PolicyExecutor.ExecuteWithBulkheadAsync(
                    _policies,
                    async () =>
                    {
                        var result = await _inventoryService.ReserveInventoryAsync(
                            item.ProductId,
                            item.Quantity,
                            orderCreatedMessage.CorrelationId);

                        var responseMessage = new InventoryReservedMessage
                        {
                            OrderId = orderCreatedMessage.OrderId,
                            ProductId = item.ProductId,
                            Quantity = item.Quantity,
                            Success = result.Success,
                            Reason = result.Reason,
                            CorrelationId = orderCreatedMessage.CorrelationId
                        };

                        await _publisher.PublishInventoryReservedAsync(responseMessage);
                    });
            }

            await args.CompleteMessageAsync(args.Message);
            
            _logger.LogInformation(
                "OrderCreated message processed successfully. CorrelationId: {CorrelationId}",
                correlationId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing OrderCreated message. CorrelationId: {CorrelationId}", correlationId);
            await args.AbandonMessageAsync(args.Message);
        }
    }

    private async Task ProcessInventoryReleasedAsync(ProcessMessageEventArgs args)
    {
        var correlationId = args.Message.CorrelationId;
        
        try
        {
            _logger.LogInformation(
                "Processing InventoryReleased message. CorrelationId: {CorrelationId}",
                correlationId);

            var body = args.Message.Body.ToString();
            var releasedMessage = JsonSerializer.Deserialize<InventoryReleasedMessage>(body);

            if (releasedMessage == null)
            {
                _logger.LogWarning("Failed to deserialize InventoryReleased message");
                await args.AbandonMessageAsync(args.Message);
                return;
            }

            await PolicyExecutor.ExecuteWithBulkheadAsync(
                _policies,
                async () =>
                {
                    await _inventoryService.ReleaseInventoryAsync(
                        releasedMessage.ProductId,
                        releasedMessage.Quantity,
                        correlationId);
                });

            await args.CompleteMessageAsync(args.Message);
            
            _logger.LogInformation(
                "InventoryReleased message processed successfully. CorrelationId: {CorrelationId}",
                correlationId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing InventoryReleased message. CorrelationId: {CorrelationId}", correlationId);
            await args.AbandonMessageAsync(args.Message);
        }
    }

    private Task ProcessErrorAsync(ProcessErrorEventArgs args)
    {
        _logger.LogError(
            args.Exception,
            "Service Bus error. Entity: {Entity}, ErrorSource: {ErrorSource}",
            args.EntityPath,
            args.ErrorSource);
        
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        
        await _orderCreatedProcessor.DisposeAsync();
        await _inventoryReleasedProcessor.DisposeAsync();
        _disposed = true;
    }
}

public interface IServiceBusPublisher
{
    Task PublishInventoryReservedAsync(InventoryReservedMessage message, CancellationToken cancellationToken = default);
    Task PublishInventoryReleasedAsync(InventoryReleasedMessage message, CancellationToken cancellationToken = default);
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

    public async Task PublishInventoryReservedAsync(InventoryReservedMessage message, CancellationToken cancellationToken = default)
    {
        await PublishAsync(_orderTopicSender, message, message.CorrelationId, cancellationToken);
    }

    public async Task PublishInventoryReleasedAsync(InventoryReleasedMessage message, CancellationToken cancellationToken = default)
    {
        await PublishAsync(_inventoryTopicSender, message, message.CorrelationId, cancellationToken);
    }

    private async Task PublishAsync<T>(
        ServiceBusSender sender,
        T message,
        string correlationId,
        CancellationToken cancellationToken) where T : class
    {
        await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                var serviceBusMessage = new ServiceBusMessage
                {
                    Body = new BinaryData(JsonSerializer.Serialize(message, _jsonOptions)),
                    CorrelationId = correlationId,
                    ContentType = "application/json",
                    MessageId = Guid.NewGuid().ToString(),
                    Subject = typeof(T).Name,
                    ApplicationProperties =
                    {
                        ["Source"] = "InventoryService",
                        ["Timestamp"] = DateTime.UtcNow.ToString("O"),
                        ["Version"] = "1.0"
                    }
                };

                await sender.SendMessageAsync(serviceBusMessage, cancellationToken);
                
                _logger.LogInformation(
                    "Published {MessageType} with correlation ID {CorrelationId}",
                    typeof(T).Name,
                    correlationId);
            },
            cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        
        await _orderTopicSender.DisposeAsync();
        await _inventoryTopicSender.DisposeAsync();
        _disposed = true;
    }
}