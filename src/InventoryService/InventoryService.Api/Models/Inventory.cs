using System.Text.Json.Serialization;

namespace InventoryService.Api.Models;

public class Inventory
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string ProductId { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public int AvailableQuantity { get; set; }
    public int ReservedQuantity { get; set; }
    public int TotalQuantity { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    
    [JsonPropertyName("_etag")]
    public string? ETag { get; set; }
    
    public string PartitionKey => ProductId;
}

public class ReserveInventoryRequest
{
    public string OrderId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string? CorrelationId { get; set; }
}

public class ReleaseInventoryRequest
{
    public string OrderId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string? CorrelationId { get; set; }
}

public class AdjustInventoryRequest
{
    public int Quantity { get; set; }
    public string Reason { get; set; } = string.Empty;
}