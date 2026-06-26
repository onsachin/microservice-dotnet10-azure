using OrderService.Api.Models;

namespace OrderService.Api.Services;

public interface IOrderService
{
    Task<Order> CreateOrderAsync(CreateOrderRequest request, CancellationToken cancellationToken = default);
    Task<Order?> GetOrderAsync(string orderId, CancellationToken cancellationToken = default);
    Task<IEnumerable<Order>> GetOrdersAsync(string? customerId = null, int skip = 0, int take = 20, CancellationToken cancellationToken = default);
    Task<Order?> CancelOrderAsync(string orderId, CancellationToken cancellationToken = default);
    Task<Order> UpdateOrderAsync(Order order, CancellationToken cancellationToken = default);
}