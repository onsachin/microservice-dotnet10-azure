namespace OrderService.Api.Messages;

public abstract class BaseMessage
{
    public string MessageId { get; set; } = Guid.NewGuid().ToString();
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string Source { get; set; } = "OrderService";
}

public class OrderCreatedMessage : BaseMessage
{
    public string OrderId { get; set; } = string.Empty;
    public string CustomerId { get; set; } = string.Empty;
    public List<OrderItemMessage> Items { get; set; } = new();
    public decimal TotalAmount { get; set; }
}

public class OrderItemMessage
{
    public string ProductId { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public class OrderConfirmedMessage : BaseMessage
{
    public string OrderId { get; set; } = string.Empty;
    public string CustomerId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? Reason { get; set; }
}

public class OrderCancelledMessage : BaseMessage
{
    public string OrderId { get; set; } = string.Empty;
    public string CustomerId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public class SagaTimeoutMessage : BaseMessage
{
    public string SagaId { get; set; } = string.Empty;
    public string OrderId { get; set; } = string.Empty;
}