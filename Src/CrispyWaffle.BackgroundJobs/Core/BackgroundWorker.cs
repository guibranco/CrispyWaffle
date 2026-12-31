using System.Reflection;
using System.Text.Json;
using CrispyWaffle.BackgroundJobs.Abstractions;
using CrispyWaffle.BackgroundJobs.Monitoring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrispyWaffle.BackgroundJobs.Core;

/// <summary>
/// The hosted service that fetches jobs from the store, or from the in-memory queue, and runs their handlers.
/// </summary>
public class BackgroundWorker : BackgroundService
{
    private readonly IServiceProvider _provider;
    private readonly BackgroundJobQueue? _queue;
    private readonly IJobStore? _store;
    private readonly IJobHandlerRegistry _registry;
    private readonly JobMetrics? _metrics;
    private readonly JobOptions _options;
    private readonly ILogger<BackgroundWorker> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="BackgroundWorker"/> class.
    /// </summary>
    /// <param name="provider">The service provider used to resolve the store, the queue, the handler registry and the handlers.</param>
    /// <param name="options">The worker settings.</param>
    /// <param name="logger">The logger.</param>
    public BackgroundWorker(
        IServiceProvider provider,
        JobOptions options,
        ILogger<BackgroundWorker> logger
    )
    {
        _provider = provider;
        _options = options;
        _logger = logger;

        // These may or may not be registered depending on configuration; resolve lazily per scope
        _queue = provider.GetService<BackgroundJobQueue>();
        _store = provider.GetService<IJobStore>();
        _metrics = provider.GetService<JobMetrics>();
        _registry = provider.GetRequiredService<IJobHandlerRegistry>();
    }

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "BackgroundWorker starting with {Workers} workers",
            _options.WorkerCount
        );

        var tasks = new Task[_options.WorkerCount];
        for (int i = 0; i < _options.WorkerCount; i++)
        {
            var workerId = i;
            tasks[i] = Task.Run(() => WorkerLoopAsync(workerId, stoppingToken), stoppingToken);
        }

        return Task.WhenAll(tasks);
    }

    private async Task WorkerLoopAsync(int workerId, CancellationToken stoppingToken)
    {
        _logger.LogInformation("Worker {WorkerId} started", workerId);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job = await FetchNextJobAsync(stoppingToken);
                if (job == null)
                    continue;

                if (await RescheduleIfNotDueAsync(job, stoppingToken))
                    continue;

                if (!await ProcessJobWithScopeAsync(job, stoppingToken))
                    break; // shutting down
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break; // shutting down
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Worker loop encountered an unexpected error");
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }

        _logger.LogInformation("Worker {WorkerId} stopping", workerId);
    }

    private async Task<JobEntity?> FetchNextJobAsync(CancellationToken stoppingToken)
    {
        if (_store != null)
        {
            var job = await _store.FetchNextAsync(stoppingToken);
            if (job == null)
                await Task.Delay(_options.PollingInterval, stoppingToken);
            return job;
        }

        if (_queue != null)
        {
            var job = await _queue.DequeueAsync(stoppingToken);
            if (job == null)
                await Task.Delay(TimeSpan.FromMilliseconds(200), stoppingToken);
            return job;
        }

        _logger.LogWarning("No job queue nor store configured. Worker sleeping.");
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        return null;
    }

    private async Task<bool> RescheduleIfNotDueAsync(JobEntity job, CancellationToken stoppingToken)
    {
        if (!job.ScheduledAt.HasValue || job.ScheduledAt.Value <= DateTimeOffset.UtcNow)
            return false;

        // For persistence, mark back to pending with same ScheduledAt; for in-memory, re-enqueue once due.
        if (_store != null)
        {
            // mark as Pending again (store.FetchNextAsync should have returned only due jobs, this is defensive)
            await _store.MarkRetryAsync(job.Id, job.ScheduledAt, job.Attempt, stoppingToken);
        }
        else
        {
            _ = EnqueueWhenDueAsync(job, stoppingToken);
        }

        return true;
    }

    private async Task EnqueueWhenDueAsync(JobEntity job, CancellationToken stoppingToken)
    {
        // Task.Delay has an upper limit; a job that is still not due after a day waits again.
        var delay = job.ScheduledAt!.Value - DateTimeOffset.UtcNow;
        if (delay > TimeSpan.FromDays(1))
            delay = TimeSpan.FromDays(1);

        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down: put the job back now, so it stays in the queue.
        }

        _queue!.Enqueue(job);
    }

    private async Task<bool> ProcessJobWithScopeAsync(
        JobEntity job,
        CancellationToken stoppingToken
    )
    {
        // Process job with scope so handlers can have scoped services.
        using var scope = _provider.CreateScope();
        var scopedProvider = scope.ServiceProvider;

        bool success;
        try
        {
            success = await ProcessJobAsync(job, scopedProvider, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // If shutting down, put the job back to pending (or leave DB in Processing if store does locking; here we mark retry)
            if (_store != null)
            {
                var next = DateTimeOffset.UtcNow.AddSeconds(5);
                await _store.MarkRetryAsync(job.Id, next, job.Attempt, CancellationToken.None);
            }
            else
            {
                _queue!.Enqueue(job);
            }
            return false; // exit loop to allow graceful shutdown
        }

        if (!success)
        {
            _logger.LogWarning(
                "Job {JobId} failed after processing attempt {Attempt}",
                job.Id,
                job.Attempt
            );
        }

        return true;
    }

    private async Task<bool> ProcessJobAsync(
        JobEntity job,
        IServiceProvider scopedProvider,
        CancellationToken cancellationToken
    )
    {
        // The outcome of an execution is stored without the stopping token, so it is not lost on shutdown.
        try
        {
            if (!_registry.TryGet(job.HandlerName, out var handlerType, out var dataType))
            {
                await FailJobAsync(job, $"No handler registered for '{job.HandlerName}'");
                return false;
            }

            // Deserialize payload into dataType
            var data = DeserializePayload(job, dataType);

            // Resolve handler instance
            var handler = scopedProvider.GetService(handlerType!);
            if (handler == null)
            {
                await FailJobAsync(job, $"Handler type {handlerType} not resolved from DI");
                return false;
            }

            // Invoke handler using reflection and await the Task<JobResult>
            var result = await InvokeHandleAsync(handler, dataType!, data, cancellationToken);

            if (result.Success)
            {
                if (_store != null)
                    await _store.MarkCompletedAsync(job.Id, CancellationToken.None);
                _metrics?.Increment("completed");
                return true;
            }

            await HandleJobFailureAsync(job, result);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // interrupted by the shutdown, not a failed attempt
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception when processing job {JobId}", job.Id);
            await HandleJobFailureAsync(job, JobResult.Fail(ex.Message, retry: true));
            return false;
        }
    }

    private async Task FailJobAsync(JobEntity job, string message)
    {
        _logger.LogError(message);
        if (_store != null)
            await _store.MarkFailedAsync(job.Id, message, CancellationToken.None);
        _metrics?.Increment("failed");
    }

    private static object? DeserializePayload(JobEntity job, Type? dataType)
    {
        if (string.IsNullOrWhiteSpace(job.Payload))
            return null;
        return JsonSerializer.Deserialize(job.Payload, dataType ?? typeof(object));
    }

    private async Task HandleJobFailureAsync(JobEntity job, JobResult result)
    {
        job.Attempt++;
        var shouldRetry = result.Retry && job.Attempt < job.MaxAttempt;
        if (shouldRetry)
        {
            var backoffSeconds = ComputeBackoffSeconds(job.Attempt);
            var nextAttempt = DateTimeOffset.UtcNow.AddSeconds(backoffSeconds);
            _logger.LogInformation(
                "Scheduling retry for job {JobId} after {Delay}s (attempt {Attempt}/{MaxAttempt})",
                job.Id,
                backoffSeconds,
                job.Attempt,
                job.MaxAttempt
            );

            if (_store != null)
            {
                await _store.MarkRetryAsync(
                    job.Id,
                    nextAttempt,
                    job.Attempt,
                    CancellationToken.None
                );
            }
            else
            {
                job.ScheduledAt = nextAttempt;
                _queue!.Enqueue(job);
            }

            _metrics?.Increment("retried");
        }
        else
        {
            // exhaust
            var err = result.ErrorMessage ?? "Job failed";
            if (_store != null)
                await _store.MarkFailedAsync(job.Id, err, CancellationToken.None);
            else
                _logger.LogError(
                    "Job {JobId} failed and will not be retried: {Error}",
                    job.Id,
                    err
                );

            _metrics?.Increment("failed");
        }
    }

    private int ComputeBackoffSeconds(int attempt)
    {
        // exponential backoff with cap; 2^30 is the largest power of two that fits in an int
        var seconds = 1 << Math.Min(attempt, 30);
        return Math.Clamp(seconds, 0, Math.Max(0, _options.MaxBackoffSeconds));
    }

    private static async Task<JobResult> InvokeHandleAsync(
        object handler,
        Type dataType,
        object? data,
        CancellationToken cancellationToken
    )
    {
        // Use the interface method, so explicit implementations and HandleAsync overloads work too
        var method = typeof(IBackgroundJobHandler<>)
            .MakeGenericType(dataType)
            .GetMethod(nameof(IBackgroundJobHandler<object>.HandleAsync))!;

        // DoNotWrapExceptions: report the handler's own exception, not a TargetInvocationException
        var task = (Task<JobResult>?)
            method.Invoke(
                handler,
                BindingFlags.DoNotWrapExceptions,
                null,
                [data, cancellationToken],
                null
            );
        if (task == null)
            throw new InvalidOperationException("Handler returned null instead of Task<JobResult>");

        return await task;
    }
}
