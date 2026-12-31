using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrispyWaffle.BackgroundJobs.Abstractions;
using CrispyWaffle.BackgroundJobs.Core;
using CrispyWaffle.BackgroundJobs.Monitoring;
using CrispyWaffle.BackgroundJobs.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrispyWaffle.Tests.BackgroundJobs;

public class BackgroundWorkerTests
{
    private const string HandlerName = "stub";

    private enum OutcomeKind
    {
        Completed,
        Failed,
        Retry,
    }

    [Fact]
    public async Task SuccessfulHandlerShouldMarkTheJobAsCompleted()
    {
        // Arrange
        var handler = new StubHandler(() => Task.FromResult(JobResult.Ok()));

        // Act
        var outcome = await RunSingleJobAsync(handler, CreateJob());

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Completed);
        handler.ReceivedData.Should().Be("payload");
    }

    [Fact]
    public async Task RetryableFailureWithAttemptsLeftShouldScheduleARetry()
    {
        // Arrange
        var handler = new StubHandler(() => Task.FromResult(JobResult.Fail("boom", true)));
        var before = DateTimeOffset.UtcNow;

        // Act
        var outcome = await RunSingleJobAsync(handler, CreateJob());
        var after = DateTimeOffset.UtcNow;

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Retry);
        outcome.AttemptCount.Should().Be(1);

        // The first retry waits two seconds.
        outcome
            .NextAttemptAt.Should()
            .BeOnOrAfter(before.AddSeconds(2))
            .And.BeOnOrBefore(after.AddSeconds(2));
    }

    [Fact]
    public async Task RetryableFailureOnTheLastAttemptShouldMarkTheJobAsFailed()
    {
        // Arrange
        var handler = new StubHandler(() => Task.FromResult(JobResult.Fail("boom", true)));
        var job = CreateJob();
        job.Attempt = 2;
        job.MaxAttempt = 3;

        // Act
        var outcome = await RunSingleJobAsync(handler, job);

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Error.Should().Be("boom");
    }

    [Fact]
    public async Task NonRetryableFailureShouldMarkTheJobAsFailed()
    {
        // Arrange
        var handler = new StubHandler(() => Task.FromResult(JobResult.Fail("boom")));

        // Act
        var outcome = await RunSingleJobAsync(handler, CreateJob());

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Error.Should().Be("boom");
    }

    [Fact]
    public async Task HandlerReturningNoTaskShouldScheduleARetry()
    {
        // Arrange
        var handler = new StubHandler(() => null);

        // Act
        var outcome = await RunSingleJobAsync(handler, CreateJob());

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Retry);
        outcome.AttemptCount.Should().Be(1);
    }

    [Fact]
    public async Task UnknownHandlerShouldMarkTheJobAsFailed()
    {
        // Arrange
        var handler = new StubHandler(() => Task.FromResult(JobResult.Ok()));
        var job = CreateJob();
        job.HandlerName = "missing";

        // Act
        var outcome = await RunSingleJobAsync(handler, job);

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Error.Should().Be("No handler registered for 'missing'");
        handler.ReceivedData.Should().BeNull();
    }

    [Fact]
    public async Task ThrowingHandlerWithAttemptsLeftShouldScheduleARetry()
    {
        // Arrange
        var handler = new StubHandler(() => throw new InvalidOperationException("boom"));

        // Act
        var outcome = await RunSingleJobAsync(handler, CreateJob());

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Retry);
        outcome.AttemptCount.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThrowingHandlerOnTheLastAttemptShouldMarkTheJobAsFailed(bool synchronously)
    {
        // Arrange
        var exception = new InvalidOperationException("boom");
        var handler = new StubHandler(() =>
            synchronously ? throw exception : Task.FromException<JobResult>(exception)
        );
        var job = CreateJob();
        job.MaxAttempt = 1;

        // Act
        var outcome = await RunSingleJobAsync(handler, job);

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Error.Should().Be("boom");
    }

    [Fact]
    public async Task InvalidPayloadOnTheLastAttemptShouldMarkTheJobAsFailed()
    {
        // Arrange
        var handler = new StubHandler(() => Task.FromResult(JobResult.Ok()));
        var job = CreateJob();
        job.Payload = "not json";
        job.MaxAttempt = 1;

        // Act
        var outcome = await RunSingleJobAsync(handler, job);

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Failed);
        outcome.Error.Should().Contain("invalid JSON literal");
    }

    [Fact]
    public async Task ExplicitInterfaceImplementationShouldBeInvoked()
    {
        // Act
        var outcome = await RunSingleJobAsync(new ExplicitHandler(), CreateJob());

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Completed);
    }

    [Fact]
    public async Task OverloadedHandleAsyncShouldBeInvokedThroughTheInterface()
    {
        // Act
        var outcome = await RunSingleJobAsync(new OverloadedHandler(), CreateJob());

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Completed);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(1, 1)]
    [InlineData(5000, 4096)]
    public async Task BackoffShouldBeCappedAtMaxBackoffSeconds(int maxBackoff, int expectedSeconds)
    {
        // Arrange
        var handler = new StubHandler(() => Task.FromResult(JobResult.Fail("boom", true)));
        var job = CreateJob();
        job.Attempt = 11;
        job.MaxAttempt = 20;
        var before = DateTimeOffset.UtcNow;

        // Act
        var outcome = await RunSingleJobAsync(handler, job, options =>
            options.MaxBackoffSeconds = maxBackoff
        );
        var after = DateTimeOffset.UtcNow;

        // Assert
        outcome
            .NextAttemptAt.Should()
            .BeOnOrAfter(before.AddSeconds(expectedSeconds))
            .And.BeOnOrBefore(after.AddSeconds(expectedSeconds));
    }

    [Fact]
    public async Task JobInterruptedByTheShutdownShouldGoBackToPendingWithoutUsingAnAttempt()
    {
        // Arrange
        var handler = new WaitingHandler(async stopped =>
        {
            await stopped;
            throw new OperationCanceledException();
        });
        var job = CreateJob();
        job.MaxAttempt = 1;

        // Act
        var outcome = await StopWhileRunningAsync(handler, job);

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Retry);
        outcome.AttemptCount.Should().Be(0);
    }

    [Fact]
    public async Task JobThatCompletesDuringTheShutdownShouldBeMarkedAsCompleted()
    {
        // Arrange
        var handler = new WaitingHandler(async stopped =>
        {
            await stopped;
            return JobResult.Ok();
        });

        // Act
        var outcome = await StopWhileRunningAsync(handler, CreateJob());

        // Assert
        outcome.Kind.Should().Be(OutcomeKind.Completed);
    }

    [Fact]
    public async Task WorkersShouldLogTheirOwnIdAndStopWithoutErrors()
    {
        // Arrange
        var logger = new RecordingLogger();
        var services = new ServiceCollection();
        services.AddSingleton<IJobStore>(new SingleJobStore(null));
        services.AddSingleton<IJobHandlerRegistry, JobHandlerRegistry>();
        await using var provider = services.BuildServiceProvider();
        var options = new JobOptions { WorkerCount = 3, PollingInterval = TimeSpan.FromMinutes(1) };
        using var worker = new BackgroundWorker(provider, options, logger);

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => logger.Entries.Count(e => e.Message.EndsWith("started")) == 3);
        await worker.StopAsync(CancellationToken.None);

        // Assert
        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Error);
        logger
            .Entries.Select(e => e.Message)
            .Should()
            .Contain(["Worker 0 started", "Worker 1 started", "Worker 2 started"])
            .And.Contain(["Worker 0 stopping", "Worker 1 stopping", "Worker 2 stopping"]);
    }

    [Fact]
    public async Task InMemoryJobShouldStayOutOfTheQueueUntilItIsDue()
    {
        // Arrange
        var queue = new BackgroundJobQueue();
        var registry = new JobHandlerRegistry();
        registry.Register<StubHandler, string>(HandlerName);
        var handler = new StubHandler(() => Task.FromResult(JobResult.Ok()));
        var services = new ServiceCollection();
        services.AddSingleton(queue);
        services.AddSingleton<IJobHandlerRegistry>(registry);
        services.AddSingleton(handler);
        await using var provider = services.BuildServiceProvider();
        using var worker = new BackgroundWorker(
            provider,
            new JobOptions { WorkerCount = 1 },
            NullLogger<BackgroundWorker>.Instance
        );
        var job = CreateJob();
        job.ScheduledAt = DateTimeOffset.UtcNow.AddSeconds(2);
        queue.Enqueue(job);

        // Act
        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(500);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var queuedBeforeDue = await queue.DequeueAsync(cts.Token);
        var ranBeforeDue = handler.ReceivedData != null;
        await WaitUntilAsync(() => handler.ReceivedData != null);
        await worker.StopAsync(CancellationToken.None);

        // Assert
        queuedBeforeDue.Should().BeNull("the job should not circulate in the queue while it waits");
        ranBeforeDue.Should().BeFalse();
        handler.ReceivedData.Should().Be("payload");
    }

    [Fact]
    public async Task OutcomesShouldBeCountedInTheMetrics()
    {
        // Arrange
        var metrics = new JobMetrics();
        var options = new JobOptions
        {
            WorkerCount = 1,
            PollingInterval = TimeSpan.FromMilliseconds(10),
            MaxBackoffSeconds = 0,
        };
        var store = new InMemoryJobStore();
        var registry = new JobHandlerRegistry();
        registry.Register<StubHandler, string>(HandlerName);
        var runs = 0;
        var handler = new StubHandler(() =>
            Task.FromResult(++runs == 1 ? JobResult.Fail("boom", true) : JobResult.Ok())
        );

        var services = new ServiceCollection();
        services.AddSingleton<IJobStore>(store);
        services.AddSingleton<IJobHandlerRegistry>(registry);
        services.AddSingleton(metrics);
        services.AddSingleton(handler);
        await using var provider = services.BuildServiceProvider();
        var dispatcher = new JobDispatcher(provider, null, store, options);
        using var worker = new BackgroundWorker(
            provider,
            options,
            NullLogger<BackgroundWorker>.Instance
        );

        // Act
        await dispatcher.EnqueueAsync(HandlerName, "payload");
        await dispatcher.ScheduleAsync("missing", "payload", TimeSpan.Zero);
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => metrics.Get("completed") == 1 && metrics.Get("failed") == 1);
        await worker.StopAsync(CancellationToken.None);

        // Assert
        metrics.Get("enqueued").Should().Be(2);
        metrics.Get("retried").Should().Be(1);
        metrics.Get("completed").Should().Be(1);
        metrics.Get("failed").Should().Be(1);
    }

    private static JobEntity CreateJob() =>
        new() { HandlerName = HandlerName, Payload = "\"payload\"" };

    private static Task<JobOutcome> RunSingleJobAsync<THandler>(
        THandler handler,
        JobEntity job,
        Action<JobOptions> configure = null
    )
        where THandler : class, IBackgroundJobHandler<string> =>
        RunSingleJobAsync(handler, job, Task.CompletedTask, configure);

    private static Task<JobOutcome> StopWhileRunningAsync(WaitingHandler handler, JobEntity job) =>
        RunSingleJobAsync(handler, job, handler.Started, stopBeforeOutcome: true);

    private static async Task<JobOutcome> RunSingleJobAsync<THandler>(
        THandler handler,
        JobEntity job,
        Task running,
        Action<JobOptions> configure = null,
        bool stopBeforeOutcome = false
    )
        where THandler : class, IBackgroundJobHandler<string>
    {
        var store = new SingleJobStore(job);
        var registry = new JobHandlerRegistry();
        registry.Register<THandler, string>(HandlerName);

        var services = new ServiceCollection();
        services.AddSingleton<IJobStore>(store);
        services.AddSingleton<IJobHandlerRegistry>(registry);
        services.AddSingleton(handler);

        using var provider = services.BuildServiceProvider();
        var options = new JobOptions
        {
            WorkerCount = 1,
            PollingInterval = TimeSpan.FromMilliseconds(10),
        };
        configure?.Invoke(options);
        using var worker = new BackgroundWorker(
            provider,
            options,
            NullLogger<BackgroundWorker>.Instance
        );

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await running.WaitAsync(TimeSpan.FromSeconds(30));
            if (stopBeforeOutcome)
            {
                await worker.StopAsync(CancellationToken.None);
            }

            return await store.Outcome.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
    }

    private sealed record JobOutcome(
        OutcomeKind Kind,
        int AttemptCount = 0,
        DateTimeOffset? NextAttemptAt = null,
        string Error = null
    );

    private sealed class StubHandler : IBackgroundJobHandler<string>
    {
        private readonly Func<Task<JobResult>> _result;

        public StubHandler(Func<Task<JobResult>> result) => _result = result;

        public string ReceivedData { get; private set; }

        public Task<JobResult> HandleAsync(string data, CancellationToken cancellationToken)
        {
            ReceivedData = data;
            return _result();
        }
    }

    private sealed class ExplicitHandler : IBackgroundJobHandler<string>
    {
        Task<JobResult> IBackgroundJobHandler<string>.HandleAsync(
            string data,
            CancellationToken cancellationToken
        ) => Task.FromResult(JobResult.Ok());
    }

    private sealed class OverloadedHandler : IBackgroundJobHandler<string>
    {
        public Task<JobResult> HandleAsync(string data, CancellationToken cancellationToken) =>
            Task.FromResult(JobResult.Ok());

        public Task<JobResult> HandleAsync(int data, CancellationToken cancellationToken) =>
            Task.FromResult(JobResult.Fail("wrong overload"));
    }

    /// <summary>
    /// A handler that is still running when the worker is asked to stop.
    /// </summary>
    private sealed class WaitingHandler : IBackgroundJobHandler<string>
    {
        private readonly Func<Task, Task<JobResult>> _result;

        private readonly TaskCompletionSource _started = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public WaitingHandler(Func<Task, Task<JobResult>> result) => _result = result;

        public Task Started => _started.Task;

        public Task<JobResult> HandleAsync(string data, CancellationToken cancellationToken)
        {
            var stopped = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            cancellationToken.Register(() => stopped.SetResult());
            _started.SetResult();
            return _result(stopped.Task);
        }
    }

    private sealed class RecordingLogger : ILogger<BackgroundWorker>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        ) => Entries.Enqueue((logLevel, formatter(state, exception)));
    }

    /// <summary>
    /// A store that hands out one job and reports what the worker did with it.
    /// </summary>
    private sealed class SingleJobStore : IJobStore
    {
        private readonly TaskCompletionSource<JobOutcome> _outcome = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        private JobEntity _job;

        public SingleJobStore(JobEntity job) => _job = job;

        public Task<JobOutcome> Outcome => _outcome.Task;

        public Task SaveAsync(JobEntity job, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<JobEntity> FetchNextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Interlocked.Exchange(ref _job, null));

        public Task MarkCompletedAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _outcome.TrySetResult(new JobOutcome(OutcomeKind.Completed));
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(
            Guid jobId,
            string error,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            _outcome.TrySetResult(new JobOutcome(OutcomeKind.Failed, Error: error));
            return Task.CompletedTask;
        }

        public Task MarkRetryAsync(
            Guid jobId,
            DateTimeOffset? nextAttemptAt,
            int attemptCount,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            _outcome.TrySetResult(new JobOutcome(OutcomeKind.Retry, attemptCount, nextAttemptAt));
            return Task.CompletedTask;
        }
    }
}
