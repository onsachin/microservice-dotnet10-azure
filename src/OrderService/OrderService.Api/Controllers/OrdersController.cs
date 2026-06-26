using Microsoft.AspNetCore.Mvc;
using OrderService.Api.Models;
using OrderService.Api.Services;
using System.Diagnostics;

namespace OrderService.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class OrdersController : ControllerBase
{
    private readonly IOrderService _orderService;
    private readonly ISagaOrchestrator _sagaOrchestrator;
    private readonly ILogger<OrdersController> _logger;

    public OrdersController(
        IOrderService orderService,
        ISagaOrchestrator sagaOrchestrator,
        ILogger<OrdersController> logger)
    {
        _orderService = orderService;
        _sagaOrchestrator = sagaOrchestrator;
        _logger = logger;
    }

    [HttpPost]
    [ProducesResponseType(typeof(Order), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateOrder(
        [FromBody] CreateOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.CustomerId))
        {
            return BadRequest("CustomerId is required");
        }

        if (request.Items == null || request.Items.Count == 0)
        {
            return BadRequest("At least one item is required");
        }

        foreach (var item in request.Items)
        {
            if (string.IsNullOrEmpty(item.ProductId) || item.Quantity <= 0)
            {
                return BadRequest("Invalid item: ProductId is required and Quantity must be positive");
            }
        }

        var activity = Activity.Current;
        var correlationId = activity?.TraceId.ToString() ?? Guid.NewGuid().ToString();
        
        _logger.LogInformation(
            "Creating order for customer {CustomerId} with {ItemCount} items. CorrelationId: {CorrelationId}",
            request.CustomerId,
            request.Items.Count,
            correlationId);

        var order = await _orderService.CreateOrderAsync(request, cancellationToken);

        Response.Headers["X-Correlation-ID"] = correlationId;
        Response.Headers["X-Order-Id"] = order.Id;

        return CreatedAtAction(
            nameof(GetOrder),
            new { id = order.Id },
            order);
    }

    [HttpGet("{id}")]
    [ProducesResponseType(typeof(Order), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetOrder(string id, CancellationToken cancellationToken)
    {
        var activity = Activity.Current;
        _logger.LogInformation(
            "Getting order {OrderId}. TraceId: {TraceId}",
            id,
            activity?.TraceId);

        var order = await _orderService.GetOrderAsync(id, cancellationToken);
        
        if (order == null)
        {
            return NotFound($"Order {id} not found");
        }

        return Ok(order);
    }

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<Order>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOrders(
        [FromQuery] string? customerId = null,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 20,
        CancellationToken cancellationToken = default)
    {
        if (take > 100)
        {
            take = 100;
        }

        _logger.LogInformation(
            "Getting orders for customer {CustomerId}, skip: {Skip}, take: {Take}",
            customerId ?? "all",
            skip,
            take);

        var orders = await _orderService.GetOrdersAsync(customerId, skip, take, cancellationToken);
        
        return Ok(orders);
    }

    [HttpPut("{id}/cancel")]
    [ProducesResponseType(typeof(Order), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CancelOrder(string id, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Cancelling order {OrderId}", id);

        var order = await _orderService.CancelOrderAsync(id, cancellationToken);
        
        if (order == null)
        {
            return NotFound($"Order {id} not found");
        }

        return Ok(order);
    }

    [HttpGet("{id}/saga")]
    [ProducesResponseType(typeof(SagaState), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSagaState(string id, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Getting saga state for order {OrderId}", id);

        var sagaState = await _sagaOrchestrator.GetSagaStateAsync(id, cancellationToken);
        
        if (sagaState == null)
        {
            return NotFound($"Saga state for order {id} not found");
        }

        return Ok(sagaState);
    }
}