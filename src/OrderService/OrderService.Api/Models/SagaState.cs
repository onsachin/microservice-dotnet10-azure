using System.Text.Json.Serialization;

namespace OrderService.Api.Models;

public class SagaState
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string OrderId { get; set; } = string.Empty;
    public SagaStatus Status { get; set; } = SagaStatus.NotStarted;
    public int CurrentStep { get; set; }
    public List<SagaStep> CompletedSteps { get; set; } = new();
    public List<SagaStep> CompensationSteps { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? ErrorMessage { get; set; }
    public int RetryCount { get; set; }
    
    [JsonPropertyName("_etag")]
    public string? ETag { get; set; }
    
    public string PartitionKey => OrderId;
}

public class SagaStep
{
    public int StepOrder { get; set; }
    public string StepName { get; set; } = string.Empty;
    public SagaStepStatus Status { get; set; }
    public DateTime ExecutedAt { get; set; }
    public DateTime? CompensatedAt { get; set; }
    public string? ErrorMessage { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SagaStatus
{
    NotStarted = 0,
    InProgress = 1,
    Completed = 2,
    Compensating = 3,
    Compensated = 4,
    Failed = 5
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SagaStepStatus
{
    Pending = 0,
    Executing = 1,
    Completed = 2,
    Compensating = 3,
    Compensated = 4,
    Failed = 5
}

public static class SagaSteps
{
    public const string CreateOrder = "CreateOrder";
    public const string ReserveInventory = "ReserveInventory";
    public const string ConfirmOrder = "ConfirmOrder";
    public const string CancelReservation = "CancelReservation";
    public const string RollbackOrder = "RollbackOrder";
}