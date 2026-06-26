using System.Collections.Concurrent;
using OrderService.Api.Infrastructure.CosmosDb;
using OrderService.Api.Infrastructure.ServiceBus;
using OrderService.Api.Infrastructure.Resilience;
using OrderService.Api.Messages;
using OrderService.Api.Models;
using Microsoft.Extensions.Logging;

namespace OrderService.Api.Services;

public class SagaOrchestrator : ISagaOrchestrator
{
    private readonly IOrderCosmosDbContext _cosmosDb;
    private readonly IServiceBusPublisher _serviceBusPublisher;
    private readonly IPollyPolicies _policies;
    private readonly ILogger<SagaOrchestrator> _logger;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _sagaLocks = new();

    public SagaOrchestrator(
        IOrderCosmosDbContext cosmosDb,
        IServiceBusPublisher serviceBusPublisher,
        IPollyPolicies policies,
        ILogger<SagaOrchestrator> logger)
    {
        _cosmosDb = cosmosDb;
        _serviceBusPublisher = serviceBusPublisher;
        _policies = policies;
        _logger = logger;
    }

    public async Task<SagaState> StartSagaAsync(Order order, CancellationToken cancellationToken = default)
    {
        var sagaLock = _sagaLocks.GetOrAdd(order.Id, _ => new SemaphoreSlim(1, 1));
        await sagaLock.WaitAsync(cancellationToken);

        try
        {
            _logger.LogInformation("Starting saga for order {OrderId}", order.Id);

            var sagaState = new SagaState
            {
                OrderId = order.Id,
                Status = SagaStatus.InProgress,
                CurrentStep = 0,
                CompletedSteps = new List<SagaStep>()
            };

            sagaState = await _cosmosDb.CreateSagaStateAsync(sagaState, cancellationToken);

            sagaState = await ProcessStepAsync(sagaState.Id, cancellationToken);

            return sagaState;
        }
        finally
        {
            sagaLock.Release();
            _sagaLocks.TryRemove(order.Id, out _);
        }
    }

    public async Task<SagaState> ProcessStepAsync(string sagaId, CancellationToken cancellationToken = default)
    {
        return await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                var sagaState = await _cosmosDb.GetSagaStateAsync(sagaId, cancellationToken);
                if (sagaState == null)
                {
                    throw new InvalidOperationException($"Saga {sagaId} not found");
                }

                var stepExecutors = new List<Func<SagaState, Task<SagaState>>>
                {
                    ExecuteCreateOrderStep,
                    ExecuteReserveInventoryStep,
                    ExecuteConfirmOrderStep
                };

                while (sagaState.CurrentStep < stepExecutors.Count && 
                       sagaState.Status == SagaStatus.InProgress)
                {
                    _logger.LogInformation(
                        "Executing step {Step} for saga {SagaId}",
                        sagaState.CurrentStep,
                        sagaId);

                    sagaState = await stepExecutors[sagaState.CurrentStep](sagaState);
                    sagaState.CurrentStep++;
                    sagaState = await _cosmosDb.UpdateSagaStateAsync(sagaState, cancellationToken);
                }

                if (sagaState.CurrentStep >= stepExecutors.Count && 
                    sagaState.Status == SagaStatus.InProgress)
                {
                    sagaState.Status = SagaStatus.Completed;
                    sagaState = await _cosmosDb.UpdateSagaStateAsync(sagaState, cancellationToken);
                    _logger.LogInformation("Saga {SagaId} completed successfully", sagaId);
                }

                return sagaState;
            },
            cancellationToken);
    }

    private async Task<SagaState> ExecuteCreateOrderStep(SagaState sagaState)
    {
        var step = new SagaStep
        {
            StepOrder = 0,
            StepName = SagaSteps.CreateOrder,
            Status = SagaStepStatus.Executing,
            ExecutedAt = DateTime.UtcNow
        };

        try
        {
            _logger.LogInformation(
                "Executing {StepName} for saga {SagaId}",
                step.StepName,
                sagaState.Id);

            sagaState.CompletedSteps.Add(step);
            step.Status = SagaStepStatus.Completed;

            _logger.LogInformation(
                "Step {StepName} completed for saga {SagaId}",
                step.StepName,
                sagaState.Id);

            return sagaState;
        }
        catch (Exception ex)
        {
            step.Status = SagaStepStatus.Failed;
            step.ErrorMessage = ex.Message;
            sagaState.Status = SagaStatus.Failed;
            sagaState.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Step {StepName} failed for saga {SagaId}", step.StepName, sagaState.Id);
            throw;
        }
    }

    private async Task<SagaState> ExecuteReserveInventoryStep(SagaState sagaState)
    {
        var step = new SagaStep
        {
            StepOrder = 1,
            StepName = SagaSteps.ReserveInventory,
            Status = SagaStepStatus.Executing,
            ExecutedAt = DateTime.UtcNow
        };

        try
        {
            _logger.LogInformation(
                "Executing {StepName} for saga {SagaId}",
                step.StepName,
                sagaState.Id);

            var order = await _cosmosDb.GetOrderAsync(sagaState.OrderId);
            if (order == null)
            {
                throw new InvalidOperationException($"Order {sagaState.OrderId} not found");
            }

            var orderCreatedMessage = new OrderCreatedMessage
            {
                OrderId = order.Id,
                CustomerId = order.CustomerId,
                Items = order.Items.Select(i => new OrderItemMessage
                {
                    ProductId = i.ProductId,
                    ProductName = i.ProductName,
                    Quantity = i.Quantity,
                    UnitPrice = i.UnitPrice
                }).ToList(),
                TotalAmount = order.TotalAmount,
                CorrelationId = sagaState.Id
            };

            await _serviceBusPublisher.PublishAsync(
                ServiceBusTopics.InventoryEvents,
                orderCreatedMessage,
                sagaState.Id);

            sagaState.CompletedSteps.Add(step);
            step.Status = SagaStepStatus.Completed;

            _logger.LogInformation(
                "Step {StepName} completed for saga {SagaId}, waiting for inventory response",
                step.StepName,
                sagaState.Id);

            return sagaState;
        }
        catch (Exception ex)
        {
            step.Status = SagaStepStatus.Failed;
            step.ErrorMessage = ex.Message;
            sagaState.Status = SagaStatus.Failed;
            sagaState.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Step {StepName} failed for saga {SagaId}", step.StepName, sagaState.Id);
            throw;
        }
    }

    private async Task<SagaState> ExecuteConfirmOrderStep(SagaState sagaState)
    {
        var step = new SagaStep
        {
            StepOrder = 2,
            StepName = SagaSteps.ConfirmOrder,
            Status = SagaStepStatus.Executing,
            ExecutedAt = DateTime.UtcNow
        };

        try
        {
            _logger.LogInformation(
                "Executing {StepName} for saga {SagaId}",
                step.StepName,
                sagaState.Id);

            var order = await _cosmosDb.GetOrderAsync(sagaState.OrderId);
            if (order == null)
            {
                throw new InvalidOperationException($"Order {sagaState.OrderId} not found");
            }

            order.Status = OrderStatus.Confirmed;
            await _cosmosDb.UpdateOrderAsync(order);

            var confirmedMessage = new OrderConfirmedMessage
            {
                OrderId = order.Id,
                CustomerId = order.CustomerId,
                Success = true,
                CorrelationId = sagaState.Id
            };

            await _serviceBusPublisher.PublishAsync(
                ServiceBusTopics.OrderEvents,
                confirmedMessage,
                sagaState.Id);

            sagaState.CompletedSteps.Add(step);
            step.Status = SagaStepStatus.Completed;

            _logger.LogInformation(
                "Step {StepName} completed for saga {SagaId}",
                step.StepName,
                sagaState.Id);

            return sagaState;
        }
        catch (Exception ex)
        {
            step.Status = SagaStepStatus.Failed;
            step.ErrorMessage = ex.Message;
            sagaState.Status = SagaStatus.Failed;
            sagaState.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Step {StepName} failed for saga {SagaId}", step.StepName, sagaState.Id);
            throw;
        }
    }

    public async Task<SagaState> CompensateAsync(string sagaId, CancellationToken cancellationToken = default)
    {
        return await PolicyExecutor.ExecuteAsync(
            _policies,
            async () =>
            {
                var sagaState = await _cosmosDb.GetSagaStateAsync(sagaId, cancellationToken);
                if (sagaState == null)
                {
                    throw new InvalidOperationException($"Saga {sagaId} not found");
                }

                _logger.LogInformation("Starting compensation for saga {SagaId}", sagaId);
                sagaState.Status = SagaStatus.Compensating;

                var compensationExecutors = new List<Func<SagaState, Task<SagaState>>>
                {
                    CompensateConfirmOrderStep,
                    CompensateReserveInventoryStep,
                    CompensateCreateOrderStep
                };

                foreach (var executor in compensationExecutors.Take(sagaState.CurrentStep))
                {
                    sagaState = await executor(sagaState);
                }

                sagaState.Status = SagaStatus.Compensated;
                sagaState = await _cosmosDb.UpdateSagaStateAsync(sagaState, cancellationToken);

                _logger.LogInformation("Compensation completed for saga {SagaId}", sagaId);
                return sagaState;
            },
            cancellationToken);
    }

    private async Task<SagaState> CompensateCreateOrderStep(SagaState sagaState)
    {
        var step = new SagaStep
        {
            StepOrder = 0,
            StepName = SagaSteps.RollbackOrder,
            Status = SagaStepStatus.Compensating,
            ExecutedAt = DateTime.UtcNow
        };

        try
        {
            var order = await _cosmosDb.GetOrderAsync(sagaState.OrderId);
            if (order != null)
            {
                order.Status = OrderStatus.Cancelled;
                await _cosmosDb.UpdateOrderAsync(order);

                var cancelledMessage = new OrderCancelledMessage
                {
                    OrderId = order.Id,
                    CustomerId = order.CustomerId,
                    Reason = "Saga compensation - rollback",
                    CorrelationId = sagaState.Id
                };

                await _serviceBusPublisher.PublishAsync(
                    ServiceBusTopics.OrderEvents,
                    cancelledMessage,
                    sagaState.Id);
            }

            sagaState.CompensationSteps.Add(step);
            step.Status = SagaStepStatus.Compensated;
            step.CompensatedAt = DateTime.UtcNow;

            _logger.LogInformation("Compensated {StepName} for saga {SagaId}", step.StepName, sagaState.Id);
            return sagaState;
        }
        catch (Exception ex)
        {
            step.Status = SagaStepStatus.Failed;
            step.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Compensation failed for {StepName} in saga {SagaId}", step.StepName, sagaState.Id);
            throw;
        }
    }

    private async Task<SagaState> CompensateReserveInventoryStep(SagaState sagaState)
    {
        var step = new SagaStep
        {
            StepOrder = 1,
            StepName = SagaSteps.CancelReservation,
            Status = SagaStepStatus.Compensating,
            ExecutedAt = DateTime.UtcNow
        };

        try
        {
            var inventoryReleasedMessage = new
            {
                OrderId = sagaState.OrderId,
                CorrelationId = sagaState.Id
            };

            await _serviceBusPublisher.PublishAsync(
                ServiceBusTopics.InventoryEvents,
                inventoryReleasedMessage,
                sagaState.Id);

            sagaState.CompensationSteps.Add(step);
            step.Status = SagaStepStatus.Compensated;
            step.CompensatedAt = DateTime.UtcNow;

            _logger.LogInformation("Compensated {StepName} for saga {SagaId}", step.StepName, sagaState.Id);
            return sagaState;
        }
        catch (Exception ex)
        {
            step.Status = SagaStepStatus.Failed;
            step.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Compensation failed for {StepName} in saga {SagaId}", step.StepName, sagaState.Id);
            throw;
        }
    }

    private async Task<SagaState> CompensateConfirmOrderStep(SagaState sagaState)
    {
        var step = new SagaStep
        {
            StepOrder = 2,
            StepName = "MarkOrderAsFailed",
            Status = SagaStepStatus.Compensating,
            ExecutedAt = DateTime.UtcNow
        };

        try
        {
            var order = await _cosmosDb.GetOrderAsync(sagaState.OrderId);
            if (order != null)
            {
                order.Status = OrderStatus.Failed;
                await _cosmosDb.UpdateOrderAsync(order);
            }

            sagaState.CompensationSteps.Add(step);
            step.Status = SagaStepStatus.Compensated;
            step.CompensatedAt = DateTime.UtcNow;

            _logger.LogInformation("Compensated {StepName} for saga {SagaId}", step.StepName, sagaState.Id);
            return sagaState;
        }
        catch (Exception ex)
        {
            step.Status = SagaStepStatus.Failed;
            step.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Compensation failed for {StepName} in saga {SagaId}", step.StepName, sagaState.Id);
            throw;
        }
    }

    public async Task<SagaState?> GetSagaStateAsync(string sagaId, CancellationToken cancellationToken = default)
    {
        return await _cosmosDb.GetSagaStateAsync(sagaId, cancellationToken);
    }
}