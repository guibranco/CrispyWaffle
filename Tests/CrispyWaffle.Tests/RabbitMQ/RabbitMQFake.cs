using System;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CrispyWaffle.RabbitMQ.Utils.Communications;
using NSubstitute;
using RabbitMQ.Client;

namespace CrispyWaffle.Tests.RabbitMQ;

/// <summary>
/// Creates a <see cref="RabbitMQConnector"/> whose channel is a fake, so no broker is needed.
/// </summary>
internal static class RabbitMQFake
{
    public static RabbitMQConnector CreateConnector(IChannel channel, IConnection connection)
    {
        connection
            .CreateChannelAsync(Arg.Any<CreateChannelOptions>(), Arg.Any<CancellationToken>())
            .Returns(channel);
        var factory = Substitute.For<IConnectionFactory>();
        factory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(connection);
        return new RabbitMQConnector(factory, "test.logs");
    }
}

/// <summary>
/// A fake <see cref="IChannel"/> that passes every published body to <see cref="OnPublish"/>.
/// </summary>
/// <remarks>
/// It is not a substitute because the properties type of the generic <c>BasicPublishAsync</c> call is internal
/// to RabbitMQ.Client, so NSubstitute cannot match the call.
/// </remarks>
public class ChannelProxy : DispatchProxy
{
    public Func<string, CancellationToken, Task> OnPublish { get; set; }

    public Action OnClose { get; set; }

    public static IChannel Create(
        Func<string, CancellationToken, Task> onPublish,
        Action onClose = null
    )
    {
        var channel = Create<IChannel, ChannelProxy>();
        var proxy = (ChannelProxy)channel;
        proxy.OnPublish = onPublish;
        proxy.OnClose = onClose;
        return channel;
    }

    protected override object Invoke(MethodInfo targetMethod, object[] args)
    {
        switch (targetMethod.Name)
        {
            case nameof(IChannel.BasicPublishAsync):
                var body = (ReadOnlyMemory<byte>)args[4];
                return new ValueTask(
                    OnPublish(Encoding.UTF8.GetString(body.Span), (CancellationToken)args[5])
                );
            case nameof(IChannel.CloseAsync):
                OnClose?.Invoke();
                return Task.CompletedTask;
            default:
                return targetMethod.ReturnType == typeof(Task) ? Task.CompletedTask : null;
        }
    }
}
