using System.Linq;
using System.Threading.Tasks;
using CrispyWaffle.Composition;
using CrispyWaffle.Log;

namespace CrispyWaffle.Events;

/// <summary>
/// Provides methods to raise events and invoke their handlers.
/// This class supports both synchronous and asynchronous event handling.
/// </summary>
public static class EventsConsumer
{
    /// <summary>
    /// Raises the specified event synchronously and invokes all discovered handlers for the event.
    /// The service locator discovers handlers by type scanning. Invocation order is unspecified.
    /// </summary>
    /// <typeparam name="TEvent">The type of the event to raise. The event must implement <see cref="IEvent"/>.</typeparam>
    /// <param name="event">The event to raise. It will be passed to all discovered handlers.</param>
    /// <remarks>
    /// This method resolves all synchronous event handlers for the specified event type
    /// and calls their <see cref="IEventHandler{TEvent}.Handle(TEvent)"/> method.
    /// </remarks>
    public static void Raise<TEvent>(TEvent @event)
        where TEvent : IEvent
    {
        var handlers = ServiceLocator.ResolveAll<IEventHandler<TEvent>>();

        foreach (var handler in handlers)
        {
            LogConsumer.Trace(
                $"Calling {handler.GetType().FullName} for event {@event.GetType().FullName}"
            );

            handler.Handle(@event);
        }
    }

    /// <summary>
    /// Raises the specified event asynchronously and invokes all discovered asynchronous handlers for the event.
    /// The service locator discovers handlers by type scanning. Invocation order is unspecified.
    /// </summary>
    /// <typeparam name="TEvent">The type of the event to raise. The event must implement <see cref="IEvent"/>.</typeparam>
    /// <param name="event">The event to raise. It will be passed to all discovered handlers asynchronously.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <remarks>
    /// This method resolves all asynchronous event handlers for the specified event type
    /// and calls their <see cref="IEventHandlerAsync{TEvent}.HandleAsync(TEvent)"/> method.
    /// Handlers are resolved on the thread pool before invocation. Handler tasks may overlap. The returned task waits for all handlers and propagates failures.
    /// </remarks>
    public static Task RaiseAsync<TEvent>(TEvent @event)
        where TEvent : IEvent
    {
        return Task.Run(() =>
        {
            var handlers = ServiceLocator.ResolveAll<IEventHandlerAsync<TEvent>>().ToArray();
            return Task.WhenAll(
                handlers.Select(async handler =>
                {
                    LogConsumer.Trace(
                        $"Calling {handler.GetType().FullName} for event {@event.GetType().FullName}"
                    );
                    await handler.HandleAsync(@event).ConfigureAwait(false);
                })
            );
        });
    }
}
