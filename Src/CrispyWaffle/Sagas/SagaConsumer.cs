using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using CrispyWaffle.Composition;
using CrispyWaffle.Log;

namespace CrispyWaffle.Sagas;

/// <summary>
/// Dispatches messages to saga handlers registered in the application.
/// Used by the commands and events consumers to integrate the saga pattern.
/// </summary>
public static class SagaConsumer
{
    /// <summary>
    /// Dispatches the specified message to all saga handlers interested in its type.
    /// </summary>
    /// <typeparam name="TMessage">The type of the message.</typeparam>
    /// <param name="message">The message.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public static async Task DispatchAsync<TMessage>(TMessage message)
    {
        var messageType = typeof(TMessage).GetTypeInfo().IsInterface
            || typeof(TMessage).IsAbstract
                ? message.GetType()
                : typeof(TMessage);

        foreach (var sagaType in FindSagaTypes(messageType))
        {
            try
            {
                LogConsumer.Trace(
                    $"Calling saga {sagaType.FullName} for message {messageType.FullName}"
                );
                var handler = CreateHandler(sagaType);
                var dispatchType = ResolveDispatchType(sagaType, messageType);
                var method = sagaType.GetMethod(nameof(GenericSagaHandler<SagaData>.ReceiveAsync));
                var task = (Task)method.MakeGenericMethod(dispatchType).Invoke(handler, new object[] { message });
                await task.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogConsumer.Warning(
                    $"Saga {sagaType.FullName} failed to handle {messageType.FullName}: {ex.Message}"
                );
            }
        }
    }

    /// <summary>
    /// Dispatches the specified message to all saga handlers interested in its type synchronously.
    /// </summary>
    /// <typeparam name="TMessage">The type of the message.</typeparam>
    /// <param name="message">The message.</param>
    public static void Dispatch<TMessage>(TMessage message) =>
        DispatchAsync(message).GetAwaiter().GetResult();

    /// <summary>
    /// Finds the concrete saga handler types interested in the specified message type.
    /// </summary>
    /// <param name="messageType">The message type.</param>
    /// <returns>The saga handler types.</returns>
    private static Type[] FindSagaTypes(Type messageType)
    {
        return ServiceLocator
            .TypesCache.Where(t =>
                typeof(ISagaHandler).IsAssignableFrom(t)
                && !t.GetTypeInfo().IsAbstract
                && !t.ContainsGenericParameters
                && (
                    ImplementsMarker(t, typeof(IStartedBy<>), messageType)
                    || ImplementsMarker(t, typeof(ISagaHandle<>), messageType)
                )
            )
            .ToArray();
    }

    /// <summary>
    /// Resolves the type argument used to dispatch the message to the saga.
    /// Uses the most specific marker-interface argument compatible with the message,
    /// so value-type messages are cast through the interface the saga actually implements.
    /// </summary>
    /// <param name="sagaType">The saga handler type.</param>
    /// <param name="messageType">The runtime message type.</param>
    /// <returns>The type argument for the generic dispatch.</returns>
    private static Type ResolveDispatchType(Type sagaType, Type messageType)
    {
        var candidates = sagaType.GetTypeInfo()
            .ImplementedInterfaces.Where(i =>
                i.GetTypeInfo().IsGenericType
                && (
                    i.GetGenericTypeDefinition() == typeof(IStartedBy<>)
                    || i.GetGenericTypeDefinition() == typeof(ISagaHandle<>)
                )
                && i.GenericTypeArguments[0].IsAssignableFrom(messageType)
            )
            .Select(i => new
            {
                Argument = i.GenericTypeArguments[0],
                IsStarter = i.GetGenericTypeDefinition() == typeof(IStartedBy<>),
            })
            .OrderByDescending(c => c.IsStarter)
            .Select(c => c.Argument)
            .ToArray();

        if (candidates.Length == 0)
        {
            return messageType;
        }

        foreach (var candidate in candidates)
        {
            if (!candidates.Any(other => other != candidate && candidate.IsAssignableFrom(other)))
            {
                return candidate;
            }
        }

        return candidates[0];
    }

    /// <summary>
    /// Checks if the type implements the marker interface for the message type.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <param name="marker">The marker open generic type.</param>
    /// <param name="messageType">The message type.</param>
    /// <returns><see langword="true"/> when implemented.</returns>
    private static bool ImplementsMarker(Type type, Type marker, Type messageType)
    {
        return type.GetTypeInfo()
            .ImplementedInterfaces.Any(i =>
                i.GetTypeInfo().IsGenericType
                && i.GetGenericTypeDefinition() == marker
                && i.GenericTypeArguments[0].IsAssignableFrom(messageType)
            );
    }

    /// <summary>
    /// Creates a new instance of the saga handler type.
    /// </summary>
    /// <param name="sagaType">The saga handler type.</param>
    /// <returns>The saga handler instance.</returns>
    private static object CreateHandler(Type sagaType)
    {
        try
        {
            return ServiceLocator.TryGetInstance(sagaType) ?? Activator.CreateInstance(sagaType);
        }
        catch (Exception)
        {
            return Activator.CreateInstance(sagaType);
        }
    }
}
