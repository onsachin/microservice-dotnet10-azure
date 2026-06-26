using Moq;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using OrderService.Api.Infrastructure.Caching;
using OrderService.Api.Infrastructure.CosmosDb;
using OrderService.Api.Infrastructure.Resilience;
using OrderService.Api.Models;
using OrderService.Api.Services;

namespace OrderService.Tests;

public class OrderServiceTests
{
    private readonly Mock<IOrderCosmosDbContext> _mockCosmosDb;
    private readonly Mock<IRedisCacheService> _mockCache;
    private readonly Mock<ISagaOrchestrator> _mockSagaOrchestrator;
    private readonly Mock<IPollyPolicies> _mockPolicies;
    private readonly Mock<ILogger<OrderServiceImpl>> _mockLogger;
    private readonly OrderServiceImpl _orderService;

    public OrderServiceTests()
    {
        _mockCosmosDb = new Mock<IOrderCosmosDbContext>();
        _mockCache = new Mock<IRedisCacheService>();
        _mockSagaOrchestrator = new Mock<ISagaOrchestrator>();
        _mockPolicies = new Mock<IPollyPolicies>();
        _mockLogger = new Mock<ILogger<OrderServiceImpl>>();

        SetupPoliciesMock();

        _orderService = new OrderServiceImpl(
            _mockCosmosDb.Object,
            _mockCache.Object,
            _mockSagaOrchestrator.Object,
            _mockPolicies.Object,
            _mockLogger.Object);
    }

    private void SetupPoliciesMock()
    {
        _mockPolicies.Setup(p => p.WrapAllPolicy)
            .Returns(new Api.Infrastructure.Resilience.PollyPolicies(_mockLogger.Object));
    }

    [Fact]
    public async Task CreateOrderAsync_ShouldCreateOrderSuccessfully()
    {
        var request = new CreateOrderRequest
        {
            CustomerId = "customer-123",
            Items = new List<CreateOrderItemRequest>
            {
                new() { ProductId = "product-1", ProductName = "Test Product", Quantity = 2, UnitPrice = 25.00m }
            }
        };

        _mockCosmosDb.Setup(c => c.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Order order, CancellationToken _) => order);

        _mockCache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<Order>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _orderService.CreateOrderAsync(request);

        result.Should().NotBeNull();
        result.CustomerId.Should().Be("customer-123");
        result.Items.Should().HaveCount(1);
        result.TotalAmount.Should().Be(50.00m);
        result.Status.Should().Be(OrderStatus.Pending);

        _mockCosmosDb.Verify(c => c.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetOrderAsync_ShouldReturnCachedOrder_WhenCacheHit()
    {
        var orderId = "order-123";
        var cachedOrder = new Order
        {
            Id = orderId,
            CustomerId = "customer-123",
            Status = OrderStatus.Confirmed
        };

        _mockCache.Setup(c => c.GetAsync<Order>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(cachedOrder);

        var result = await _orderService.GetOrderAsync(orderId);

        result.Should().NotBeNull();
        result!.Id.Should().Be(orderId);
        result.CustomerId.Should().Be("customer-123");

        _mockCosmosDb.Verify(c => c.GetOrderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetOrderAsync_ShouldFetchFromDatabase_WhenCacheMiss()
    {
        var orderId = "order-123";
        var dbOrder = new Order
        {
            Id = orderId,
            CustomerId = "customer-123",
            Status = OrderStatus.Pending
        };

        _mockCache.Setup(c => c.GetAsync<Order>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Order?)null);

        _mockCosmosDb.Setup(c => c.GetOrderAsync(orderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(dbOrder);

        _mockCache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<Order>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _orderService.GetOrderAsync(orderId);

        result.Should().NotBeNull();
        result!.Id.Should().Be(orderId);

        _mockCosmosDb.Verify(c => c.GetOrderAsync(orderId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CancelOrderAsync_ShouldCancelOrderSuccessfully()
    {
        var orderId = "order-123";
        var order = new Order
        {
            Id = orderId,
            CustomerId = "customer-123",
            Status = OrderStatus.Pending
        };

        var sagaState = new SagaState
        {
            Id = "saga-123",
            OrderId = orderId
        };

        _mockCosmosDb.Setup(c => c.GetOrderAsync(orderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        _mockCosmosDb.Setup(c => c.UpdateOrderAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Order o, CancellationToken _) => o);

        _mockCosmosDb.Setup(c => c.GetSagaStateByOrderIdAsync(orderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sagaState);

        _mockCache.Setup(c => c.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mockSagaOrchestrator.Setup(s => s.CompensateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sagaState);

        var result = await _orderService.CancelOrderAsync(orderId);

        result.Should().NotBeNull();
        result!.Status.Should().Be(OrderStatus.Cancelled);

        _mockCosmosDb.Verify(c => c.UpdateOrderAsync(It.Is<Order>(o => o.Status == OrderStatus.Cancelled), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetOrdersAsync_ShouldReturnOrdersWithPagination()
    {
        var customerId = "customer-123";
        var orders = new List<Order>
        {
            new() { Id = "order-1", CustomerId = customerId },
            new() { Id = "order-2", CustomerId = customerId }
        };

        _mockCosmosDb.Setup(c => c.GetOrdersAsync(customerId, 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(orders);

        var result = await _orderService.GetOrdersAsync(customerId, 0, 20);

        result.Should().HaveCount(2);

        _mockCosmosDb.Verify(c => c.GetOrdersAsync(customerId, 0, 20, It.IsAny<CancellationToken>()), Times.Once);
    }
}

public class SagaOrchestratorTests
{
    private readonly Mock<IOrderCosmosDbContext> _mockCosmosDb;
    private readonly Mock<IServiceBusPublisher> _mockPublisher;
    private readonly Mock<IPollyPolicies> _mockPolicies;
    private readonly Mock<ILogger<SagaOrchestrator>> _mockLogger;
    private readonly SagaOrchestrator _sagaOrchestrator;

    public SagaOrchestratorTests()
    {
        _mockCosmosDb = new Mock<IOrderCosmosDbContext>();
        _mockPublisher = new Mock<IServiceBusPublisher>();
        _mockPolicies = new Mock<IPollyPolicies>();
        _mockLogger = new Mock<ILogger<SagaOrchestrator>>();

        SetupPoliciesMock();

        _sagaOrchestrator = new SagaOrchestrator(
            _mockCosmosDb.Object,
            _mockPublisher.Object,
            _mockPolicies.Object,
            _mockLogger.Object);
    }

    private void SetupPoliciesMock()
    {
        _mockPolicies.Setup(p => p.WrapAllPolicy)
            .Returns(new Api.Infrastructure.Resilience.PollyPolicies(_mockLogger.Object));
    }

    [Fact]
    public async Task StartSagaAsync_ShouldCreateSagaAndProcessSteps()
    {
        var order = new Order
        {
            Id = "order-123",
            CustomerId = "customer-123",
            Status = OrderStatus.Pending
        };

        var sagaState = new SagaState
        {
            Id = "saga-123",
            OrderId = order.Id,
            Status = SagaStatus.InProgress
        };

        _mockCosmosDb.Setup(c => c.CreateSagaStateAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SagaState s, CancellationToken _) =>
            {
                s.Id = "saga-123";
                return s;
            });

        _mockCosmosDb.Setup(c => c.GetSagaStateAsync("saga-123", It.IsAny<CancellationToken>()))
            .ReturnsAsync(sagaState);

        _mockCosmosDb.Setup(c => c.GetOrderAsync(order.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        _mockCosmosDb.Setup(c => c.UpdateSagaStateAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SagaState s, CancellationToken _) => s);

        _mockCosmosDb.Setup(c => c.UpdateOrderAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Order o, CancellationToken _) => o);

        _mockPublisher.Setup(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _sagaOrchestrator.StartSagaAsync(order);

        result.Should().NotBeNull();
        result.OrderId.Should().Be(order.Id);

        _mockCosmosDb.Verify(c => c.CreateSagaStateAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompensateAsync_ShouldExecuteCompensationSteps()
    {
        var sagaId = "saga-123";
        var orderId = "order-123";
        var sagaState = new SagaState
        {
            Id = sagaId,
            OrderId = orderId,
            Status = SagaStatus.Failed,
            CurrentStep = 2,
            CompletedSteps = new List<SagaStep>
            {
                new() { StepName = SagaSteps.CreateOrder, Status = SagaStepStatus.Completed },
                new() { StepName = SagaSteps.ReserveInventory, Status = SagaStepStatus.Completed }
            }
        };

        var order = new Order
        {
            Id = orderId,
            CustomerId = "customer-123",
            Status = OrderStatus.Pending
        };

        _mockCosmosDb.Setup(c => c.GetSagaStateAsync(sagaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sagaState);

        _mockCosmosDb.Setup(c => c.GetOrderAsync(orderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        _mockCosmosDb.Setup(c => c.UpdateOrderAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Order o, CancellationToken _) => o);

        _mockCosmosDb.Setup(c => c.UpdateSagaStateAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SagaState s, CancellationToken _) => s);

        _mockPublisher.Setup(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _sagaOrchestrator.CompensateAsync(sagaId);

        result.Should().NotBeNull();
        result.Status.Should().Be(SagaStatus.Compensated);

        _mockCosmosDb.Verify(c => c.UpdateOrderAsync(It.Is<Order>(o => o.Status == OrderStatus.Cancelled), It.IsAny<CancellationToken>()), Times.Once);
    }
}