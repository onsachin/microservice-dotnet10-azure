using OrderService.Api.Models;

namespace OrderService.Api.Services;

public interface ISagaOrchestrator
{
    Task<SagaState> StartSagaAsync(Order order, CancellationToken cancellationToken = default);
    Task<SagaState> ProcessStepAsync(string sagaId, CancellationToken cancellationToken = default);
    Task<SagaState> CompensateAsync(string sagaId, CancellationToken cancellationToken = default);
    Task<SagaState?> GetSagaStateAsync(string sagaId, CancellationToken cancellationToken = default);
}