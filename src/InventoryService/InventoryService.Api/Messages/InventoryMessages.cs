namespace InventoryService.Api.Messages;

public abstract class BaseMessage
{
    public string MessageId { get; set; } = Guid.NewGuid().ToString();
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string Source { get; set; } = "InventoryService";
}

public class InventoryReservedMessage : BaseMessage
{
    public string OrderId { get; set; } = string.Empty;
    public string ReservationId { get; set; } = Guid.NewGuid().ToString();
    public string ProductId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public bool Success { get; set; }
    public string? Reason { get; set; }
}

public class InventoryReleasedMessage : BaseMessage
{
    public string OrderId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public bool Success { get; set; }
    public string? Reason { get; set; }
}

public class OrderCreatedMessage
{
    public string OrderId { get; set; } = string.Empty;
    public string CustomerId { get; set; } = string.Empty;
    public List<OrderItemMessage> Items { get; set; } = new();
    public decimal TotalAmount { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
}

public class OrderItemMessage
{
    public string ProductId { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}