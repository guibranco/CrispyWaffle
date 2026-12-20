namespace CrispyWaffle.Sagas;

/// <summary>
/// Marks a saga handler to be started by the specified message type.
/// The implementing class must implement a <c>Handle</c> method for the message type.
/// </summary>
/// <typeparam name="TMessage">The type of the message that starts the saga.</typeparam>
public interface IStartedBy<in TMessage>
{
    /// <summary>
    /// Handles the message that starts the saga.
    /// </summary>
    /// <param name="message">The message.</param>
    void Handle(TMessage message);
}

/// <summary>
/// Marks a saga handler to continue an existing saga when the specified message type is received.
/// </summary>
/// <typeparam name="TMessage">The type of the message to handle.</typeparam>
public interface ISagaHandle<in TMessage>
{
    /// <summary>
    /// Handles the message for a running saga.
    /// </summary>
    /// <param name="message">The message.</param>
    void Handle(TMessage message);
}

/// <summary>
/// Marks a saga handler to receive timeout notifications for the specified timeout message type.
/// </summary>
/// <typeparam name="TTimeout">The type of the timeout message.</typeparam>
public interface ISagaTimeout<in TTimeout>
{
    /// <summary>
    /// Handles the timeout for a running saga.
    /// </summary>
    /// <param name="timeout">The timeout message.</param>
    void Timeout(TTimeout timeout);
}
