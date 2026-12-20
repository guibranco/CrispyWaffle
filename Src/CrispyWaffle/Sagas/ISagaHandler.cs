using System;
using System.Threading.Tasks;

namespace CrispyWaffle.Sagas;

/// <summary>
/// The saga handler interface.
/// Marker interface for saga handlers able to receive messages and timeouts.
/// </summary>
public interface ISagaHandler
{
    /// <summary>
    /// Gets a value indicating whether this handler is interested in the specified message type.
    /// </summary>
    /// <param name="messageType">The type of the message.</param>
    /// <returns><see langword="true"/> when the handler can receive the message type.</returns>
    bool CanReceive(Type messageType);
}
