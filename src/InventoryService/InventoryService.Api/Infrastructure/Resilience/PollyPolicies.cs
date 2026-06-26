using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;
using Polly.Bulkhead;
using Microsoft.Extensions.Logging;

namespace InventoryService.Api.Infrastructure.Resilience;

public interface IPollyPolicies
{
    AsyncRetryPolicy RetryPolicy { get; }
    AsyncCircuitBreakerPolicy CircuitBreakerPolicy { get; }
    AsyncTimeoutPolicy TimeoutPolicy { get; }
    AsyncBulkheadPolicy BulkheadPolicy { get; }
    AsyncPolicy WrapAllPolicy { get; }
    AsyncPolicy BulkheadWithRetryPolicy { get; }
}

public class PollyPolicies : IPollyPolicies
{
    private readonly ILogger<PollyPolicies> _logger;
    private const int MaxRetries = 3;
    private const int CircuitBreakerThreshold = 5;
    private const int CircuitBreakerDurationSeconds = 30;
    private const int TimeoutSeconds = 30;
    private const int MaxParallelization = 10;
    private const int MaxQueuedActions = 20;

    public PollyPolicies(ILogger<PollyPolicies> logger)
    {
        _logger = logger;
        InitializePolicies();
    }

    public AsyncRetryPolicy RetryPolicy { get; private set; } = null!;
    public AsyncCircuitBreakerPolicy CircuitBreakerPolicy { get; private set; } = null!;
    public AsyncTimeoutPolicy TimeoutPolicy { get; private set; } = null!;
    public AsyncBulkheadPolicy BulkheadPolicy { get; private set; } = null!;
    public AsyncPolicy WrapAllPolicy { get; private set; } = null!;
    public AsyncPolicy BulkheadWithRetryPolicy { get; private set; } = null!;

    private void InitializePolicies()
    {
        RetryPolicy = Policy
            .Handle<Exception>(ex => IsTransientException(ex))
            .WaitAndRetryAsync(
                MaxRetries,
                retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000)),
                onRetry: (exception, timeSpan, retryCount, context) =>
                {
                    _logger.LogWarning(
                        exception,
                        "Retry {RetryCount} after {Delay}s due to: {Message}",
                        retryCount,
                        timeSpan.TotalSeconds,
                        exception.Message);
                });

        CircuitBreakerPolicy = Policy
            .Handle<Exception>(ex => IsTransientException(ex))
            .CircuitBreakerAsync(
                exceptionsAllowedBeforeBreaking: CircuitBreakerThreshold,
                durationOfBreak: TimeSpan.FromSeconds(CircuitBreakerDurationSeconds),
                onBreak: (exception, duration) =>
                {
                    _logger.LogError(
                        exception,
                        "Circuit breaker opened for {Duration}s due to: {Message}",
                        duration.TotalSeconds,
                        exception.Message);
                },
                onReset: () =>
                {
                    _logger.LogInformation("Circuit breaker reset");
                },
                onHalfOpen: () =>
                {
                    _logger.LogInformation("Circuit breaker half-open");
                });

        TimeoutPolicy = Policy
            .TimeoutAsync(
                TimeSpan.FromSeconds(TimeoutSeconds),
                TimeoutStrategy.Optimistic,
                onTimeoutAsync: (context, timespan, task) =>
                {
                    _logger.LogWarning("Operation timed out after {Timeout}s", timespan.TotalSeconds);
                    return Task.CompletedTask;
                });

        BulkheadPolicy = Policy.BulkheadAsync(
            maxParallelization: MaxParallelization,
            maxQueuedActions: MaxQueuedActions,
            onBulkheadRejectedAsync: context =>
            {
                _logger.LogWarning("Bulkhead rejection: Max parallelization ({MaxParallel}) reached", MaxParallelization);
                return Task.CompletedTask;
            });

        WrapAllPolicy = Policy.WrapAsync(RetryPolicy, CircuitBreakerPolicy, TimeoutPolicy, BulkheadPolicy);

        BulkheadWithRetryPolicy = Policy.WrapAsync(RetryPolicy, TimeoutPolicy, BulkheadPolicy);
    }

    private static bool IsTransientException(Exception ex)
    {
        return ex is TimeoutException
            || ex is HttpRequestException
            || ex is TaskCanceledException
            || (ex.Message.Contains("transient", StringComparison.OrdinalIgnoreCase))
            || (ex.Message.Contains("temporary", StringComparison.OrdinalIgnoreCase))
            || (ex.InnerException is not null && IsTransientException(ex.InnerException));
    }
}

public static class PolicyExecutor
{
    public static async Task<T> ExecuteAsync<T>(
        IPollyPolicies policies,
        Func<Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        return await policies.WrapAllPolicy.ExecuteAsync(
            async (ctx) => await action(),
            cancellationToken);
    }

    public static async Task ExecuteAsync(
        IPollyPolicies policies,
        Func<Task> action,
        CancellationToken cancellationToken = default)
    {
        await policies.WrapAllPolicy.ExecuteAsync(
            async (ctx) => await action(),
            cancellationToken);
    }

    public static async Task<T> ExecuteWithBulkheadAsync<T>(
        IPollyPolicies policies,
        Func<Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        return await policies.BulkheadWithRetryPolicy.ExecuteAsync(
            async (ctx) => await action(),
            cancellationToken);
    }
}