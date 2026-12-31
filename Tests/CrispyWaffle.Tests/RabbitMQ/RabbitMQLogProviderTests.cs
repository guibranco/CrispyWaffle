using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrispyWaffle.Log;
using CrispyWaffle.RabbitMQ.Log;
using FluentAssertions;
using NSubstitute;
using RabbitMQ.Client;
using Xunit;

namespace CrispyWaffle.Tests.RabbitMQ;

public class RabbitMQLogProviderTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    private readonly ConcurrentQueue<string> _calls = new();

    private readonly TaskCompletionSource<Thread> _workerThread = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    [Fact]
    public async Task WorkerShouldBlockInABackgroundThreadWhileTheQueueIsEmpty()
    {
        // Arrange
        using var provider = CreateProvider(Record);

        // Act
        provider.Info("category", "message");
        var worker = await _workerThread.Task.WaitAsync(_timeout);

        // Assert
        worker.IsBackground.Should().BeTrue();
        SpinWait
            .SpinUntil(() => worker.ThreadState.HasFlag(ThreadState.WaitSleepJoin), _timeout)
            .Should()
            .BeTrue("the worker should wait for the next message instead of polling");
    }

    [Fact]
    public async Task WorkerShouldStopWhenTheTokenIsCanceled()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        using var provider = CreateProvider(Record, cts.Token);
        provider.Info("category", "message");
        var worker = await _workerThread.Task.WaitAsync(_timeout);

        // Act
        await cts.CancelAsync();

        // Assert
        worker.Join(_timeout).Should().BeTrue();
        var act = () => provider.Info("category", "after the cancellation");
        act.Should().NotThrow();
    }

    [Fact]
    public async Task FailedPublishShouldNotBeLoggedInTheSameProvider()
    {
        // Arrange
        var error = $"publish failed {Guid.NewGuid()}";
        var last = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = CreateProvider(
            (body, _) =>
            {
                _calls.Enqueue(body);
                if (body.Contains("last message"))
                {
                    last.TrySetResult();
                }

                throw new InvalidOperationException(error);
            }
        );
        LogConsumer.AddProvider(provider);

        // Act
        provider.Info("category", "first message");
        await WaitUntilAsync(() => _calls.Any(c => c.Contains("first message")));
        await Task.Delay(100);
        provider.Info("category", "last message");
        await last.Task.WaitAsync(_timeout);

        // Assert
        _calls.Should().NotContain(c => c.Contains(error));
    }

    [Fact]
    public void DisposeShouldPublishTheQueuedMessagesThenCloseTheChannelAndTheConnection()
    {
        // Arrange
        var connection = Substitute.For<IConnection>();
        connection
            .WhenForAnyArgs(c => c.CloseAsync(default, default, default, default, default))
            .Do(_ => _calls.Enqueue("connection closed"));
        var provider = CreateProvider(Record, connection: connection);
        for (var i = 0; i < 100; i++)
        {
            provider.Info("category", $"message {i}");
        }

        // Act
        provider.Dispose();
        provider.Dispose();
        provider.Info("category", "after the dispose");

        // Assert
        _calls.Should().HaveCount(102);
        _calls
            .Take(100)
            .Select(c => Regex.Match(c, @"message \d+").Value)
            .Should()
            .Equal(Enumerable.Range(0, 100).Select(i => $"message {i}"));
        _calls.Skip(100).Should().Equal("channel closed", "connection closed");
        connection.Received(1).Dispose();
    }

    [Fact]
    public async Task DisposeShouldCancelAPublishThatDoesNotFinish()
    {
        // Arrange
        var provider = CreateProvider(
            async (body, cancellationToken) =>
            {
                await Record(body, cancellationToken);
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
        );
        provider.Info("category", "message");
        var worker = await _workerThread.Task.WaitAsync(_timeout);

        // Act
        await Task.Run(provider.Dispose).WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        worker.IsAlive.Should().BeFalse();
    }

    [Fact]
    public async Task DisposeShouldCloseTheConnectionWhenAPublishIgnoresTheCancellation()
    {
        // Arrange
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = Substitute.For<IConnection>();
        var provider = CreateProvider(
            async (body, cancellationToken) =>
            {
                await Record(body, cancellationToken);
                await release.Task;
            },
            connection: connection
        );
        provider.Info("category", "message");
        var worker = await _workerThread.Task.WaitAsync(_timeout);

        try
        {
            // Act
            await Task.Run(provider.Dispose).WaitAsync(TimeSpan.FromSeconds(30));

            // Assert
            connection.Received(1).Dispose();
        }
        finally
        {
            release.SetResult();
        }

        worker.Join(_timeout).Should().BeTrue();
    }

    private RabbitMQLogProvider CreateProvider(
        Func<string, CancellationToken, Task> onPublish,
        CancellationToken cancellationToken = default,
        IConnection connection = null
    )
    {
        var channel = ChannelProxy.Create(onPublish, () => _calls.Enqueue("channel closed"));
        var connector = RabbitMQFake.CreateConnector(
            channel,
            connection ?? Substitute.For<IConnection>()
        );
        var provider = new RabbitMQLogProvider(connector, cancellationToken);
        provider.SetLevel(LogLevel.All);
        return provider;
    }

    private Task Record(string body, CancellationToken cancellationToken)
    {
        _workerThread.TrySetResult(Thread.CurrentThread);
        _calls.Enqueue(body);
        return Task.CompletedTask;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
    }
}
