using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CrispyWaffle.RabbitMQ.Helpers;
using CrispyWaffle.RabbitMQ.Utils.Communications;
using FluentAssertions;
using NSubstitute;
using RabbitMQ.Client;
using Xunit;

namespace CrispyWaffle.Tests.RabbitMQ;

public class MessageReceiverTests
{
    private const ulong DeliveryTag = 7;

    private readonly IChannel _channel = Substitute.For<IChannel>();

    private readonly MessageReceiver _receiver;

    public MessageReceiverTests()
    {
        var connection = Substitute.For<IConnection>();
        connection
            .CreateChannelAsync(Arg.Any<CreateChannelOptions>(), Arg.Any<CancellationToken>())
            .Returns(_channel);
        var factory = Substitute.For<IConnectionFactory>();
        factory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(connection);
        _receiver = new MessageReceiver(new RabbitMQConnector(factory, "test.logs"));
    }

    [Fact]
    public async Task MessageShouldBeAcknowledgedAfterTheHandlerWhenAutoAckIsFalse()
    {
        // Arrange
        string body = null;
        _receiver.MessageReceived += (_, e) =>
        {
            body = e.Body;
            AcknowledgedMessages().Should().Be(0, "the handler is still running");
        };

        // Act
        await DeliverAsync(autoAck: false);

        // Assert
        body.Should().Be("message");
        await _channel.Received(1).BasicAckAsync(DeliveryTag, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MessageShouldNotBeAcknowledgedAgainWhenAutoAckIsTrue()
    {
        // Arrange
        _receiver.MessageReceived += (_, _) => { };

        // Act
        await DeliverAsync(autoAck: true);

        // Assert
        AcknowledgedMessages().Should().Be(0);
    }

    [Fact]
    public async Task MessageShouldNotBeAcknowledgedWhenTheHandlerThrows()
    {
        // Arrange
        _receiver.MessageReceived += (_, _) => throw new InvalidOperationException("boom");

        // Act
        var act = () => DeliverAsync(autoAck: false);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        AcknowledgedMessages().Should().Be(0);
    }

    [Fact]
    public async Task MessageShouldNotBeAcknowledgedWithoutAHandler()
    {
        // Act
        await DeliverAsync(autoAck: false);

        // Assert
        AcknowledgedMessages().Should().Be(0);
    }

    private int AcknowledgedMessages() =>
        _channel
            .ReceivedCalls()
            .Count(call => call.GetMethodInfo().Name == nameof(IChannel.BasicAckAsync));

    private async Task DeliverAsync(bool autoAck)
    {
        var consumer = new TaskCompletionSource<IAsyncBasicConsumer>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        _channel
            .BasicConsumeAsync(
                default,
                default,
                default,
                default,
                default,
                default,
                default,
                default
            )
            .ReturnsForAnyArgs(call =>
            {
                consumer.TrySetResult(call.Arg<IAsyncBasicConsumer>());
                return "consumer-tag";
            });

        using var cts = new CancellationTokenSource();
        _receiver.ReceiveFromQueue<TestMessage>(autoAck, cts.Token);
        try
        {
            await (await consumer.Task.WaitAsync(TimeSpan.FromSeconds(10))).HandleBasicDeliverAsync(
                "consumer-tag",
                DeliveryTag,
                false,
                string.Empty,
                "testmessage",
                new BasicProperties(),
                Encoding.UTF8.GetBytes("message")
            );
        }
        finally
        {
            await cts.CancelAsync();
        }
    }

    private sealed class TestMessage : IQueuing;
}
