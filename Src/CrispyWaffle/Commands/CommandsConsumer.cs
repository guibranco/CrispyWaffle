using System;
using System.Threading.Tasks;
using CrispyWaffle.Composition;
using CrispyWaffle.Log;
using CrispyWaffle.Sagas;

namespace CrispyWaffle.Commands;

/// <summary>
/// Manage commands raising.
/// </summary>
public static class CommandsConsumer
{
    /// <summary>
    /// Raise the specified command.
    /// </summary>
    /// <typeparam name="TCommand">The type of command.</typeparam>
    /// <typeparam name="TResult">The type of command result.</typeparam>
    /// <param name="command">The command.</param>
    /// <returns>Result of the handled command.</returns>
    public static TResult Raise<TCommand, TResult>(TCommand command)
        where TCommand : ICommand
    {
        var handler = ServiceLocator.Resolve<ICommandHandler<TCommand, TResult>>();

        LogConsumer.Trace(
            $"Calling {handler.GetType().FullName} for command {command.GetType().FullName}"
        );

        var result = handler.Handle(command);
        DispatchToSagas(command);
        return result;
    }

    /// <summary>
    /// Raises the specified command asynchronously.
    /// </summary>
    /// <typeparam name="TCommand">The type of command.</typeparam>
    /// <typeparam name="TResult">The type of command result.</typeparam>
    /// <param name="command">The command.</param>
    /// <returns>Result of the handled command.</returns>
    public static Task<TResult> RaiseAsync<TCommand, TResult>(TCommand command)
        where TCommand : ICommand
    {
        var handler = ServiceLocator.Resolve<ICommandHandlerAsync<TCommand, TResult>>();

        LogConsumer.Trace(
            $"Calling {handler.GetType().FullName} for command {command.GetType().FullName}"
        );

        return HandleAsyncAndDispatch(handler, command);
    }

    /// <summary>
    /// Handles the command asynchronously and dispatches it to sagas.
    /// </summary>
    /// <typeparam name="TCommand">The type of command.</typeparam>
    /// <typeparam name="TResult">The type of command result.</typeparam>
    /// <param name="handler">The command handler.</param>
    /// <param name="command">The command.</param>
    /// <returns>Result of the handled command.</returns>
    private static async Task<TResult> HandleAsyncAndDispatch<TCommand, TResult>(
        ICommandHandlerAsync<TCommand, TResult> handler,
        TCommand command
    )
        where TCommand : ICommand
    {
        var result = await handler.HandleAsync(command).ConfigureAwait(false);
        DispatchToSagas(command);
        return result;
    }

    /// <summary>
    /// Dispatches the command to interested saga handlers, swallowing lookup failures
    /// so that commands without sagas keep working as before.
    /// </summary>
    /// <typeparam name="TCommand">The type of the command.</typeparam>
    /// <param name="command">The command.</param>
    private static void DispatchToSagas<TCommand>(TCommand command)
        where TCommand : ICommand
    {
        try
        {
            SagaConsumer.Dispatch(command);
        }
        catch (Exception ex)
        {
            try
            {
                LogConsumer.Warning($"Unable to dispatch command to sagas: {ex.Message}");
            }
            catch (Exception)
            {
            }
        }
    }
}
