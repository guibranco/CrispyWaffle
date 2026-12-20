using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CrispyWaffle.Composition;
using CrispyWaffle.Log;

namespace CrispyWaffle.Sagas;

/// <summary>
/// The generic saga handler abstract class.
/// Inherit this class and implement <see cref="IStartedBy{TMessage}"/> for messages that
/// start the saga, <see cref="ISagaHandle{TMessage}"/> for messages that continue the saga and
/// <see cref="ISagaTimeout{TTimeout}"/> for timeout messages.
/// </summary>
/// <typeparam name="TData">The type of the saga data.</typeparam>
public abstract class GenericSagaHandler<TData> : ISaga
    where TData : class, ISagaData, new()
{
    /// <summary>
    /// Gets the default repository shared by all instances of this saga data type,
    /// used when no repository is registered in the <see cref="ServiceLocator"/>.
    /// </summary>
    public static ISagaRepository<TData> DefaultRepository { get; } =
        new InMemorySagaRepository<TData>();

    /// <summary>
    /// Gets or sets the repository used to persist the saga data.
    /// By default, resolves <see cref="ISagaRepository{T}"/> from the
    /// <see cref="ServiceLocator"/> and falls back to an in-memory repository.
    /// </summary>
    protected ISagaRepository<TData> Repository { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="GenericSagaHandler{TData}"/> class.
    /// </summary>
    protected GenericSagaHandler()
    {
        Repository = ResolveRepository();
    }

    /// <summary>
    /// Resolves the saga repository.
    /// </summary>
    /// <returns>The saga repository.</returns>
    private static ISagaRepository<TData> ResolveRepository()
    {
        return ServiceLocator.TryResolve<ISagaRepository<TData>>() ?? DefaultRepository;
    }

    /// <summary>
    /// Gets the saga data for the current saga instance.
    /// Available inside <c>Handle</c> and <c>Timeout</c> methods.
    /// </summary>
    /// <summary>
    /// The saga data for the delivery currently executing in this async context.
    /// Stored in an <see cref="AsyncLocal{T}"/> so concurrent deliveries sharing the
    /// same handler instance never overwrite or clear each other's data.
    /// </summary>
    private readonly AsyncLocal<TData> _currentData = new();

    /// <summary>
    /// Gets the saga data for the current saga instance.
    /// Available inside <c>Handle</c> and <c>Timeout</c> methods.
    /// </summary>
    protected TData Data
    {
        get => _currentData.Value;
        private set => _currentData.Value = value;
    }

    /// <inheritdoc />
    public bool CanReceive(Type messageType)
    {
        return IsMessageTarget(typeof(IStartedBy<>), messageType)
            || IsMessageTarget(typeof(ISagaHandle<>), messageType);
    }

    /// <summary>
    /// Checks if this handler implements the marker interface for the specified message type.
    /// </summary>
    /// <param name="marker">The marker interface open generic type.</param>
    /// <param name="messageType">The message type.</param>
    /// <returns><see langword="true"/> when implemented.</returns>
    private bool IsMessageTarget(Type marker, Type messageType)
    {
        return GetType()
            .GetTypeInfo()
            .ImplementedInterfaces
            .Any(i =>
                i.GetTypeInfo().IsGenericType
                && i.GetGenericTypeDefinition() == marker
                && i.GenericTypeArguments[0].IsAssignableFrom(messageType)
            );
    }

    /// <summary>
    /// Receives a message and dispatches it to the matching <c>Handle</c> method,
    /// starting or continuing the saga.
    /// </summary>
    /// <typeparam name="TMessage">The type of the message.</typeparam>
    /// <param name="message">The message.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task ReceiveAsync<TMessage>(TMessage message)
    {
        if (!CanReceive(typeof(TMessage)))
        {
            return;
        }

        if (IsMessageTarget(typeof(IStartedBy<>), typeof(TMessage)))
        {
            await StartAsync(message).ConfigureAwait(false);
            return;
        }

        var sagaId = GetSagaId(message);
        if (sagaId == Guid.Empty)
        {
            return;
        }

        Data = Repository.Load(sagaId);
        if (Data == null || Data.IsCompleted)
        {
            Data = null;
            return;
        }

        if (this is ISagaHandle<TMessage> continuation)
        {
            continuation.Handle(message);
        }

        await PersistAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Starts a new saga instance.
    /// </summary>
    /// <typeparam name="TMessage">The type of the message.</typeparam>
    /// <param name="message">The message.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    private async Task StartAsync<TMessage>(TMessage message)
    {
        var sagaId = GetSagaId(message);
        if (sagaId != Guid.Empty)
        {
            var existing = Repository.Load(sagaId);
            if (existing != null)
            {
                Data = existing;
                return;
            }
        }

        Data = new TData
        {
            SagaId = sagaId == Guid.Empty ? Guid.NewGuid() : sagaId,
            CreatedAt = DateTime.UtcNow,
            State = "Started",
        };

        if (this is IStartedBy<TMessage> starter)
        {
            starter.Handle(message);
        }
        else if (this is ISagaHandle<TMessage> continuation)
        {
            continuation.Handle(message);
        }

        await PersistAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Receives a timeout message and dispatches it to the matching <c>Timeout</c> method.
    /// </summary>
    /// <typeparam name="TTimeout">The type of the timeout message.</typeparam>
    /// <param name="sagaId">The saga identifier.</param>
    /// <param name="timeout">The timeout message.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public Task ReceiveTimeoutAsync<TTimeout>(Guid sagaId, TTimeout timeout) =>
        ReceiveTimeoutAsync(sagaId, null, timeout);

    /// <summary>
    /// Receives a timeout message and dispatches it to the matching <c>Timeout</c> method,
    /// ignoring the timeout when its generation has been superseded by a newer one.
    /// </summary>
    /// <typeparam name="TTimeout">The type of the timeout message.</typeparam>
    /// <param name="sagaId">The saga identifier.</param>
    /// <param name="version">The timeout generation, or <see langword="null"/> to skip the staleness check.</param>
    /// <param name="timeout">The timeout message.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task ReceiveTimeoutAsync<TTimeout>(Guid sagaId, long? version, TTimeout timeout)
    {
        if (this is not ISagaTimeout<TTimeout> handler)
        {
            return;
        }

        if (version.HasValue && !IsCurrentTimeout(sagaId, version.Value))
        {
            return;
        }

        Data = Repository.Load(sagaId);
        if (Data == null || Data.IsCompleted)
        {
            Data = null;
            return;
        }

        handler.Timeout(timeout);
        await PersistAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Schedules a timeout for the current saga instance.
    /// </summary>
    /// <typeparam name="TTimeout">The type of the timeout message.</typeparam>
    /// <param name="timeout">The timeout message.</param>
    /// <param name="dueTime">The time to wait before raising the timeout.</param>
    protected void ScheduleTimeout<TTimeout>(TTimeout timeout, TimeSpan dueTime)
    {
        var sagaId = Data.SagaId;
        var version = TimeoutVersions.AddOrUpdate(sagaId, 1, (_, current) => current + 1);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(dueTime).ConfigureAwait(false);
                await WaitForPersistenceAsync(sagaId).ConfigureAwait(false);
                if (!IsCurrentTimeout(sagaId, version))
                {
                    return;
                }

                await CreateInstance()
                    .ReceiveTimeoutAsync(sagaId, version, timeout)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogConsumer.Warning(
                    $"Timeout processing failed for saga {sagaId}: {ex.Message}"
                );
            }
        });
    }

    /// <summary>
    /// The timeout generation counter per saga, used to ignore superseded timeouts.
    /// </summary>
    private static readonly ConcurrentDictionary<Guid, long> TimeoutVersions = new();

    /// <summary>
    /// Checks whether the specified timeout generation is still the current one for the saga.
    /// </summary>
    /// <param name="sagaId">The saga identifier.</param>
    /// <param name="version">The timeout generation.</param>
    /// <returns><see langword="true"/> when the timeout is still current.</returns>
    private static bool IsCurrentTimeout(Guid sagaId, long version) =>
        TimeoutVersions.TryGetValue(sagaId, out var current) && current == version;

    /// <summary>
    /// Waits briefly for the saga to be persisted, covering the window between
    /// scheduling a timeout and the initial save completing.
    /// </summary>
    /// <param name="sagaId">The saga identifier.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    private async Task WaitForPersistenceAsync(Guid sagaId)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (Repository.Load(sagaId) != null)
            {
                return;
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Creates a new instance of this handler for timeout processing.
    /// </summary>
    /// <returns>A new handler instance.</returns>
    private GenericSagaHandler<TData> CreateInstance()
    {
        try
        {
            return (GenericSagaHandler<TData>)ServiceLocator.TryGetInstance(GetType())
                ?? (GenericSagaHandler<TData>)Activator.CreateInstance(GetType());
        }
        catch (Exception)
        {
            return (GenericSagaHandler<TData>)Activator.CreateInstance(GetType());
        }
    }

    /// <summary>
    /// Persists the saga data or removes it when completed.
    /// </summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    private Task PersistAsync()
    {
        if (Data.IsCompleted)
        {
            Repository.Delete(Data.SagaId);
            TimeoutVersions.TryRemove(Data.SagaId, out _);
        }
        else
        {
            Repository.Save(Data);
        }

        Data = null;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Gets the saga identifier correlated with the specified message.
    /// Override this method to implement custom correlation logic.
    /// By default, looks for a <c>SagaId</c> or <c>Identifier</c> property of type
    /// <see cref="Guid"/> in the message.
    /// </summary>
    /// <typeparam name="TMessage">The type of the message.</typeparam>
    /// <param name="message">The message.</param>
    /// <returns>The correlated saga identifier or <see cref="Guid.Empty"/> when not found.</returns>
    protected virtual Guid GetSagaId<TMessage>(TMessage message)
    {
        var type = message.GetType();
        var property =
            type.GetProperty("SagaId", typeof(Guid))
            ?? type.GetProperty("Identifier", typeof(Guid));
        return property != null
            ? (Guid)property.GetValue(message)
            : Guid.Empty;
    }

    /// <summary>
    /// Marks the current saga instance as completed.
    /// The saga data is removed from the repository once the message handling ends.
    /// </summary>
    protected void MarkAsComplete()
    {
        if (Data != null)
        {
            Data.IsCompleted = true;
        }
    }
}
