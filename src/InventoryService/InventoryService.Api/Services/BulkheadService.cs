using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace InventoryService.Api.Services;

public interface IBulkheadService
{
    Task<T> ExecuteReserveAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default);
    Task<T> ExecuteReleaseAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default);
    Task<T> ExecuteQueryAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default);
    BulkheadStatus GetStatus();
}

public class BulkheadStatus
{
    public int ReserveActiveCount { get; set; }
    public int ReserveMaxParallelism { get; set; }
    public int ReleaseActiveCount { get; set; }
    public int ReleaseMaxParallelism { get; set; }
    public int QueryActiveCount { get; set; }
    public int QueryMaxParallelism { get; set; }
}

public class BulkheadService : IBulkheadService
{
    private readonly ILogger<BulkheadService> _logger;
    
    private const int MaxReserveParallelism = 5;
    private const int MaxReleaseParallelism = 10;
    private const int MaxQueryParallelism = 20;
    
    private readonly SemaphoreSlim _reserveSemaphore;
    private readonly SemaphoreSlim _releaseSemaphore;
    private readonly SemaphoreSlim _querySemaphore;
    
    private int _reserveActiveCount;
    private int _releaseActiveCount;
    private int _queryActiveCount;
    
    private readonly ReaderWriterLockSlim _statusLock = new();

    public BulkheadService(ILogger<BulkheadService> logger)
    {
        _logger = logger;
        _reserveSemaphore = new SemaphoreSlim(MaxReserveParallelism, MaxReserveParallelism);
        _releaseSemaphore = new SemaphoreSlim(MaxReleaseParallelism, MaxReleaseParallelism);
        _querySemaphore = new SemaphoreSlim(MaxQueryParallelism, MaxQueryParallelism);
    }

    public async Task<T> ExecuteReserveAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        if (!await _reserveSemaphore.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
        {
            _logger.LogWarning("Reserve operation rejected: Max parallelism ({Max}) reached", MaxReserveParallelism);
            throw new BulkheadRejectedException($"Reserve bulkhead full. Max: {MaxReserveParallelism}");
        }

        Interlocked.Increment(ref _reserveActiveCount);
        
        try
        {
            _logger.LogDebug("Reserve started. Active: {Active}/{Max}", _reserveActiveCount, MaxReserveParallelism);
            var result = await action();
            return result;
        }
        finally
        {
            Interlocked.Decrement(ref _reserveActiveCount);
            _reserveSemaphore.Release();
            _logger.LogDebug("Reserve completed. Active: {Active}/{Max}", _reserveActiveCount, MaxReserveParallelism);
        }
    }

    public async Task<T> ExecuteReleaseAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        if (!await _releaseSemaphore.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
        {
            _logger.LogWarning("Release operation rejected: Max parallelism ({Max}) reached", MaxReleaseParallelism);
            throw new BulkheadRejectedException($"Release bulkhead full. Max: {MaxReleaseParallelism}");
        }

        Interlocked.Increment(ref _releaseActiveCount);

        try
        {
            _logger.LogDebug("Release started. Active: {Active}/{Max}", _releaseActiveCount, MaxReleaseParallelism);
            var result = await action();
            return result;
        }
        finally
        {
            Interlocked.Decrement(ref _releaseActiveCount);
            _releaseSemaphore.Release();
            _logger.LogDebug("Release completed. Active: {Active}/{Max}", _releaseActiveCount, MaxReleaseParallelism);
        }
    }

    public async Task<T> ExecuteQueryAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        if (!await _querySemaphore.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
        {
            _logger.LogWarning("Query operation rejected: Max parallelism ({Max}) reached", MaxQueryParallelism);
            throw new BulkheadRejectedException($"Query bulkhead full. Max: {MaxQueryParallelism}");
        }

        Interlocked.Increment(ref _queryActiveCount);

        try
        {
            _logger.LogDebug("Query started. Active: {Active}/{Max}", _queryActiveCount, MaxQueryParallelism);
            var result = await action();
            return result;
        }
        finally
        {
            Interlocked.Decrement(ref _queryActiveCount);
            _querySemaphore.Release();
            _logger.LogDebug("Query completed. Active: {Active}/{Max}", _queryActiveCount, MaxQueryParallelism);
        }
    }

    public BulkheadStatus GetStatus()
    {
        _statusLock.EnterReadLock();
        try
        {
            return new BulkheadStatus
            {
                ReserveActiveCount = _reserveActiveCount,
                ReserveMaxParallelism = MaxReserveParallelism,
                ReleaseActiveCount = _releaseActiveCount,
                ReleaseMaxParallelism = MaxReleaseParallelism,
                QueryActiveCount = _queryActiveCount,
                QueryMaxParallelism = MaxQueryParallelism
            };
        }
        finally
        {
            _statusLock.ExitReadLock();
        }
    }
}

public class BulkheadRejectedException : Exception
{
    public BulkheadRejectedException(string message) : base(message) { }
}