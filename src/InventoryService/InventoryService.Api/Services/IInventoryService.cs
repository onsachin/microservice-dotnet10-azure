using InventoryService.Api.Models;

namespace InventoryService.Api.Services;

public interface IInventoryService
{
    Task<Inventory> CreateInventoryAsync(Inventory inventory, CancellationToken cancellationToken = default);
    Task<Inventory?> GetInventoryAsync(string productId, CancellationToken cancellationToken = default);
    Task<IEnumerable<Inventory>> GetAllInventoryAsync(int skip = 0, int take = 20, CancellationToken cancellationToken = default);
    Task<(bool Success, string? Reason)> ReserveInventoryAsync(string productId, int quantity, string? correlationId = null, CancellationToken cancellationToken = default);
    Task<(bool Success, string? Reason)> ReleaseInventoryAsync(string productId, int quantity, string? correlationId = null, CancellationToken cancellationToken = default);
    Task<Inventory> AdjustInventoryAsync(string productId, int quantity, string reason, CancellationToken cancellationToken = default);
}