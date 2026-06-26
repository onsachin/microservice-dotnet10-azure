using Microsoft.AspNetCore.Mvc;
using InventoryService.Api.Models;
using InventoryService.Api.Services;
using System.Diagnostics;

namespace InventoryService.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class InventoryController : ControllerBase
{
    private readonly IInventoryService _inventoryService;
    private readonly IBulkheadService _bulkheadService;
    private readonly ILogger<InventoryController> _logger;

    public InventoryController(
        IInventoryService inventoryService,
        IBulkheadService bulkheadService,
        ILogger<InventoryController> logger)
    {
        _inventoryService = inventoryService;
        _bulkheadService = bulkheadService;
        _logger = logger;
    }

    [HttpPost]
    [ProducesResponseType(typeof(Inventory), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateInventory(
        [FromBody] Inventory inventory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(inventory.ProductId))
        {
            return BadRequest("ProductId is required");
        }

        if (inventory.TotalQuantity < 0)
        {
            return BadRequest("TotalQuantity cannot be negative");
        }

        var activity = Activity.Current;
        var correlationId = activity?.TraceId.ToString() ?? Guid.NewGuid().ToString();
        
        _logger.LogInformation(
            "Creating inventory for product {ProductId} with quantity {Quantity}. CorrelationId: {CorrelationId}",
            inventory.ProductId,
            inventory.TotalQuantity,
            correlationId);

        try
        {
            var createdInventory = await _inventoryService.CreateInventoryAsync(inventory, cancellationToken);
            
            Response.Headers["X-Correlation-ID"] = correlationId;
            
            return CreatedAtAction(
                nameof(GetInventory),
                new { productId = createdInventory.ProductId },
                createdInventory);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Failed to create inventory for product {ProductId}", inventory.ProductId);
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("{productId}")]
    [ProducesResponseType(typeof(Inventory), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInventory(string productId, CancellationToken cancellationToken)
    {
        var activity = Activity.Current;
        _logger.LogInformation(
            "Getting inventory for product {ProductId}. TraceId: {TraceId}",
            productId,
            activity?.TraceId);

        var inventory = await _inventoryService.GetInventoryAsync(productId, cancellationToken);
        
        if (inventory == null)
        {
            return NotFound($"Inventory for product {productId} not found");
        }

        return Ok(inventory);
    }

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<Inventory>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAllInventory(
        [FromQuery] int skip = 0,
        [FromQuery] int take = 20,
        CancellationToken cancellationToken = default)
    {
        if (take > 100)
        {
            take = 100;
        }

        _logger.LogInformation("Getting all inventory, skip: {Skip}, take: {Take}", skip, take);

        var inventoryItems = await _inventoryService.GetAllInventoryAsync(skip, take, cancellationToken);
        
        return Ok(inventoryItems);
    }

    [HttpPost("reserve")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReserveInventory(
        [FromBody] ReserveInventoryRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.ProductId))
        {
            return BadRequest("ProductId is required");
        }

        if (request.Quantity <= 0)
        {
            return BadRequest("Quantity must be positive");
        }

        var correlationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString();
        
        _logger.LogInformation(
            "Reserving {Quantity} units of product {ProductId} for order {OrderId}. CorrelationId: {CorrelationId}",
            request.Quantity,
            request.ProductId,
            request.OrderId,
            correlationId);

        var (success, reason) = await _inventoryService.ReserveInventoryAsync(
            request.ProductId,
            request.Quantity,
            correlationId,
            cancellationToken);

        Response.Headers["X-Correlation-ID"] = correlationId;

        if (!success)
        {
            return BadRequest(new { Success = false, Reason = reason });
        }

        return Ok(new { Success = true, Message = "Inventory reserved successfully" });
    }

    [HttpPost("release")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReleaseInventory(
        [FromBody] ReleaseInventoryRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.ProductId))
        {
            return BadRequest("ProductId is required");
        }

        if (request.Quantity <= 0)
        {
            return BadRequest("Quantity must be positive");
        }

        var correlationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString();
        
        _logger.LogInformation(
            "Releasing {Quantity} units of product {ProductId} for order {OrderId}. CorrelationId: {CorrelationId}",
            request.Quantity,
            request.ProductId,
            request.OrderId,
            correlationId);

        var (success, reason) = await _inventoryService.ReleaseInventoryAsync(
            request.ProductId,
            request.Quantity,
            correlationId,
            cancellationToken);

        Response.Headers["X-Correlation-ID"] = correlationId;

        if (!success)
        {
            return BadRequest(new { Success = false, Reason = reason });
        }

        return Ok(new { Success = true, Message = "Inventory released successfully" });
    }

    [HttpPut("{productId}/adjust")]
    [ProducesResponseType(typeof(Inventory), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AdjustInventory(
        string productId,
        [FromBody] AdjustInventoryRequest request,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Adjusting inventory for product {ProductId}. Quantity: {Quantity}, Reason: {Reason}",
            productId,
            request.Quantity,
            request.Reason);

        try
        {
            var inventory = await _inventoryService.AdjustInventoryAsync(
                productId,
                request.Quantity,
                request.Reason,
                cancellationToken);
            
            return Ok(inventory);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Failed to adjust inventory for product {ProductId}", productId);
            return NotFound(ex.Message);
        }
    }

    [HttpGet("bulkhead-status")]
    [ProducesResponseType(typeof(BulkheadStatus), StatusCodes.Status200OK)]
    public IActionResult GetBulkheadStatus()
    {
        var status = _bulkheadService.GetStatus();
        return Ok(status);
    }
}