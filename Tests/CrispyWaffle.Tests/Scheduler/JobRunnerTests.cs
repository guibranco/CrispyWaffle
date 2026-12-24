using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CrispyWaffle.Log;
using CrispyWaffle.Log.Handlers;
using CrispyWaffle.Scheduler;
using NSubstitute;
using Xunit;

namespace CrispyWaffle.Tests.Scheduler;

[Collection("JobRunner")]
public class JobRunnerTests
{
    [Fact]
    public void ValidateJobRunnerEmptyScheduler() =>
        Assert.Throws<ArgumentNullException>("schedule", () => new JobRunner(string.Empty, null));

    [Fact]
    public async Task ValidateJobRunner()
    {
        var sampler = new TestObjects();

        var runner = new JobRunner("*", () => sampler.Counter++);

        for (var i = 0; i < 10; i++)
        {
            runner.Execute(DateTime.Now);
            await Task.Delay(500);
        }

        await Task.Delay(1000);

        Assert.Equal(10, sampler.Counter);
    }

    [Fact]
    public async Task ValidateOutOfScheduler()
    {
        var sampler = new TestObjects();

        var runner = new JobRunner("*/5", () => sampler.Counter++);

        var date = DateTime.Parse("00:00:00");

        for (var i = 0; i <= 10; i++)
        {
            runner.Execute(date);
            await Task.Delay(500);
            date = date.AddMinutes(1);
        }

        await Task.Delay(1000);

        Assert.Equal(3, sampler.Counter);
    }

    [Fact]
    public async Task ValidateConcurrency()
    {
        const int sleepMilliseconds = 2000;

        var sampler = new TestObjects();

        var runner = new JobRunner("*", () =>
        {
            sampler.Counter++;
            Thread.Sleep(sleepMilliseconds);
        });

        runner.Execute(DateTime.Now);
        runner.Execute(DateTime.Now);

        await Task.Delay(sleepMilliseconds * 2);

        runner.Execute(DateTime.Now);
        runner.Execute(DateTime.Now);

        await Task.Delay(sleepMilliseconds);

        Assert.Equal(2, sampler.Counter);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ValidateJobExceptionIsHandledAndJobRunsAgain(
        bool handlerThrows,
        bool traceListenerThrows
    )
    {
        var expected = new InvalidOperationException("Job failure");
        var runs = 0;
        var handled = 0;

        var handler = Substitute.For<IExceptionHandler>();
        handler
            .When(h => h.Handle(expected))
            .Do(_ =>
            {
                Interlocked.Increment(ref handled);

                if (handlerThrows)
                {
                    throw new InvalidOperationException("Handler failure");
                }
            });

        using var listener = new ThrowingTraceListener("Handler failure");

        if (traceListenerThrows)
        {
            Trace.Listeners.Add(listener);
        }

        LogConsumer.SetHandler(handler);

        try
        {
            var runner = new JobRunner("*", () =>
            {
                Interlocked.Increment(ref runs);
                throw expected;
            });

            // Execute skips the run while the previous one is still finishing, so keep trying
            var handledTwice = SpinWait.SpinUntil(
                () =>
                {
                    runner.Execute(DateTime.Now);
                    return Volatile.Read(ref handled) >= 2;
                },
                TimeSpan.FromSeconds(10)
            );

            Assert.True(handledTwice);
            Assert.True(Volatile.Read(ref runs) >= 2);
            Assert.Equal(traceListenerThrows, listener.HasThrown);
        }
        finally
        {
            LogConsumer.SetHandler(new DefaultExceptionHandler());
            Trace.Listeners.Remove(listener);
        }
    }

    /// <summary>
    /// Throws only for messages with the given text, so tests running in parallel are not affected.
    /// </summary>
    private sealed class ThrowingTraceListener(string text) : TraceListener
    {
        private volatile bool _hasThrown;

        public bool HasThrown => _hasThrown;

        public override void Write(string message) => ThrowIfMatch(message);

        public override void WriteLine(string message) => ThrowIfMatch(message);

        private void ThrowIfMatch(string message)
        {
            if (message?.Contains(text, StringComparison.Ordinal) == true)
            {
                _hasThrown = true;
                throw new InvalidOperationException("Listener failure");
            }
        }
    }
}
