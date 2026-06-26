using Moq;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using InventoryService.Api.Infrastructure.Caching;
using InventoryService.Api.Infrastructure.CosmosDb;
using InventoryService.Api.Infrastructure.Resilience;
using InventoryService.Api.Models;
using InventoryService.Api.Services;

namespace InventoryService.Tests;

public class InventoryServiceTests
{
    private readonly Mock<IInventoryCosmosDbContext> _mockCosmosDb;
    private readonly Mock<IRedisCacheService> _mockCache;
    private readonly Mock<IBulkheadService> _mockBulkhead;
    private readonly Mock<IPollyPolicies> _mockPolicies;
    private readonly Mock<ILogger<InventoryServiceImpl>> _mockLogger;
    private readonly InventoryServiceImpl _inventoryService;

    public InventoryServiceTests()
    {
        _mockCosmosDb = new Mock<IInventoryCosmosDbContext>();
        _mockCache = new Mock<IRedisCacheService>();
        _mockBulkhead = new Mock<IBulkheadService>();
        _mockPolicies = new Mock<IPollyPolicies>();
        _mockLogger = new Mock<ILogger<InventoryServiceImpl>>();

        SetupBulkheadMock();
        SetupPoliciesMock();

        _inventoryService = new InventoryServiceImpl(
            _mockCosmosDb.Object,
            _mockCache.Object,
            _mockBulkhead.Object,
            _mockPolicies.Object,
            _mockLogger.Object);
    }

    private void SetupBulkheadMock()
    {
        _mockBulkhead.Setup(b => b.ExecuteQueryAsync(It.IsAny<Func<Task<object>>>(), It.IsAny<CancellationToken>()))
            .Returns<Func<Task<object>>, CancellationToken>((func, _) => func());
        
        _mockBulkhead.Setup(b => b.ExecuteReserveAsync(It.IsAny<Func<Task<object>>>(), It.IsAny<CancellationToken>()))
            .Returns<Func<Task<object>>, CancellationToken>((func, _) => func());
        
        _mockBulkhead.Setup(b => b.ExecuteReleaseAsync(It.IsAny<Func<Task<object>>>(), It.IsAny<CancellationToken>()))
            .Returns<Func<Task<object>>, CancellationToken>((func, _) => func());
    }

    private void SetupPoliciesMock()
    {
        _mockPolicies.Setup(p => p.WrapAllPolicy)
            .Returns(new Api.Infrastructure.Resilience.PollyPolicies(_mockLogger.Object));
    }

    [Fact]
    public async Task CreateInventoryAsync_ShouldCreateInventorySuccessfully()
    {
        var inventory = new Inventory
        {
            ProductId = "product-123",
            ProductName = "Test Product",
            TotalQuantity = 100,
            AvailableQuantity = 100,
            ReservedQuantity = 0
        };

        _mockCosmosDb.Setup(c => c.GetInventoryAsync(inventory.ProductId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Inventory?)null);

        _mockCosmosDb.Setup(c => c.CreateInventoryAsync(It.IsAny<Inventory>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Inventory i, CancellationToken _) => i);

        _mockCache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<Inventory>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _inventoryService.CreateInventoryAsync(inventory);

        result.Should().NotBeNull();
        result.ProductId.Should().Be("product-123");
        result.TotalQuantity.Should().Be(100);
        result.AvailableQuantity.Should().Be(100);

        _mockCosmosDb.Verify(c => c.CreateInventoryAsync(It.IsAny<Inventory>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReserveInventoryAsync_ShouldReserveInventorySuccessfully()
    {
        var productId = "product-123";
        var quantity = 10;
        
        var inventory = new Inventory
        {
            ProductId = productId,
            ProductName = "Test Product",
            TotalQuantity = 100,
            AvailableQuantity = 100,
            ReservedQuantity = 0
        };

        _mockCosmosDb.Setup(c => c.GetInventoryAsync(productId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(inventory);

        _mockCosmosDb.Setup(c => c.ReserveInventoryAsync(productId, quantity, It.IsAny<CancellationToken>()))
            .ReturnsAsync(inventory);

        _mockCache.Setup(c => c.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var (success, reason) = await _inventoryService.ReserveInventoryAsync(productId, quantity);

        success.Should().BeTrue();
        reason.Should().BeNull();

        _mockCosmosDb.Verify(c => c.ReserveInventoryAsync(productId, quantity, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReserveInventoryAsync_ShouldFail_WhenInsufficientInventory()
    {
        var productId = "product-123";
        var quantity = 150;
        
        var inventory = new Inventory
        {
            ProductId = productId,
            ProductName = "Test Product",
            TotalQuantity = 100,
            AvailableQuantity = 50,
            ReservedQuantity = 50
        };

        _mockCosmosDb.Setup(c => c.GetInventoryAsync(productId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(inventory);

        var (success, reason) = await _inventoryService.ReserveInventoryAsync(productId, quantity);

        success.Should().BeFalse();
        reason.Should().Contain("Insufficient inventory");
    }

    [Fact]
    public async Task ReserveInventoryAsync_ShouldFail_WhenInventoryNotFound()
    {
        var productId = "nonexistent-product";

        _mockCosmosDb.Setup(c => c.GetInventoryAsync(productId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Inventory?)null);

        var (success, reason) = await _inventoryService.ReserveInventoryAsync(productId, 10);

        success.Should().BeFalse();
        reason.Should().Contain("not found");
    }

    [Fact]
    public async Task ReleaseInventoryAsync_ShouldReleaseInventorySuccessfully()
    {
        var productId = "product-123";
        var quantity = 10;
        
        var inventory = new Inventory
        {
            ProductId = productId,
            ProductName = "Test Product",
            TotalQuantity = 100,
            AvailableQuantity = 90,
            ReservedQuantity = 10
        };

        _mockCosmosDb.Setup(c => c.GetInventoryAsync(productId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(inventory);

        _mockCosmosDb.Setup(c => c.ReleaseInventoryAsync(productId, quantity, It.IsAny<CancellationToken>()))
            .ReturnsAsync(inventory);

        _mockCache.Setup(c => c.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var (success, reason) = await _inventoryService.ReleaseInventoryAsync(productId, quantity);

        success.Should().BeTrue();
        reason.Should().BeNull();

        _mockCosmosDb.Verify(c => c.ReleaseInventoryAsync(productId, quantity, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AdjustInventoryAsync_ShouldAdjustInventorySuccessfully()
    {
        var productId = "product-123";
        var quantity = 50;
        var reason = "Stock replenishment";
        
        var inventory = new Inventory
        {
            ProductId = productId,
            ProductName = "Test Product",
            TotalQuantity = 100,
            AvailableQuantity = 100,
            ReservedQuantity = 0
        };

        var adjustedInventory = new Inventory
        {
            ProductId = productId,
            ProductName = "Test Product",
            TotalQuantity = 150,
            AvailableQuantity = 150,
            ReservedQuantity = 0
        };

        _mockCosmosDb.Setup(c => c.GetInventoryAsync(productId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(inventory);

        _mockCosmosDb.Setup(c => c.UpdateInventoryAsync(It.IsAny<Inventory>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(adjustedInventory);

        _mockCache.Setup(c => c.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _inventoryService.AdjustInventoryAsync(productId, quantity, reason);

        result.Should().NotBeNull();
        result.TotalQuantity.Should().Be(150);
        result.AvailableQuantity.Should().Be(150);

        _mockCosmosDb.Verify(c => c.UpdateInventoryAsync(It.IsAny<Inventory>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetInventoryAsync_ShouldReturnCachedInventory_WhenCacheHit()
    {
        var productId = "product-123";
        var cachedInventory = new Inventory
        {
            ProductId = productId,
            ProductName = "Cached Product",
            TotalQuantity = 100,
            AvailableQuantity = 100
        };

        _mockCache.Setup(c => c.GetOrSetAsync(
            It.IsAny<string>(), 
            It.IsAny<Func<Task<Inventory>>>(), 
            It.IsAny<TimeSpan?>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(cachedInventory);

        var result = await _inventoryService.GetInventoryAsync(productId);

        result.Should().NotBeNull();
        result!.ProductId.Should().Be(productId);
        result.ProductName.Should().Be("Cached Product");

        _mockCosmosDb.Verify(c => c.GetInventoryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}

public class BulkheadServiceTests
{
    private readonly Mock<ILogger<BulkheadService>> _mockLogger;
    private readonly BulkheadService _bulkheadService;

    public BulkheadServiceTests()
    {
        _mockLogger = new Mock<ILogger<BulkheadService>>();
        _bulkheadService = new BulkheadService(_mockLogger.Object);
    }

    [Fact]
    public async Task ExecuteQueryAsync_ShouldAllowMultipleConcurrentOperations()
    {
        var tasks = new List<Task<int>>();
        var results = new ConcurrentBag<int>();

        for (int i = 0; i < 5; i++)
        {
            var taskIndex = i;
            tasks.Add(_bulkheadService.ExecuteQueryAsync(async () =>
            {
                await Task.Delay(50);
                results.Add(taskIndex);
                return taskIndex;
            }));
        }

        var results_array = await Task.WhenAll(tasks);

        results_array.Should().HaveCount(5);
        results.Should().HaveCount(5);
    }

    [Fact]
    public async Task ExecuteReserveAsync_ShouldRespectMaxParallelism()
    {
        var maxParallel = 5;
        var startCount = new Counter();
        var completedCount = new Counter();

        async Task<int> SlowOperation()
        {
            startCount.Increment();
            await Task.Delay(100);
            completedCount.Increment();
            return 1;
        }

        var tasks = new List<Task<int>>();
        for (int i = 0; i < maxParallel + 2; i++)
        {
            try
            {
                var task = _bulkheadService.ExecuteReserveAsync(SlowOperation);
                tasks.Add(task);
            }
            catch (BulkheadRejectedException)
            {
            }
        }

        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
        }

        completedCount.Value.Should().BeLessThanOrEqualTo(maxParallel);
    }

    [Fact]
    public void GetStatus_ShouldReturnCurrentBulkheadStatus()
    {
        var status = _bulkheadService.GetStatus();

        status.Should().NotBeNull();
        status.ReserveMaxParallelism.Should().Be(5);
        status.ReleaseMaxParallelism.Should().Be(10);
        status.QueryMaxParallelism.Should().Be(20);
    }

    private class Counter
    {
        private int _value;
        public int Value => _value;
        public void Increment() => Interlocked.Increment(ref _value);
    }
}