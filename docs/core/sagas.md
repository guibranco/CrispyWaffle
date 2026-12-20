# Sagas

Sagas implement the [Saga pattern](https://docs.microsoft.com/en-us/azure/architecture/patterns/saga): they coordinate long-running processes that span multiple events or commands, maintain state across messages, and support timeouts. Sagas are triggered the same way as regular handlers, by raising events through `EventsConsumer` or commands through `CommandsConsumer`.

| | |
|---|---|
| **Package** | `CrispyWaffle` |
| **Namespace** | `CrispyWaffle.Sagas` |

## How it works

A saga is a class that inherits `GenericSagaHandler<TData>`, where `TData` implements `ISagaData` and holds the state of the process. The saga class declares which messages it is interested in through three marker interfaces:

- `IStartedBy<TMessage>`: the message starts a new saga instance. Implement a `Handle(TMessage)` method for it.
- `ISagaHandle<TMessage>`: the message continues an existing saga instance. Implement a `Handle(TMessage)` method for it.
- `ISagaTimeout<TTimeout>`: the saga receives timeout notifications. Implement a `Timeout(TTimeout)` method for it.

When a command or event is raised, `CommandsConsumer`/`EventsConsumer` forward it to `SagaConsumer`, which finds every saga class interested in that message type and dispatches the message:

- A `IStartedBy<TMessage>` message creates a new saga instance, invokes `Handle` and persists the data.
- A `ISagaHandle<TMessage>` message loads the data for the correlated saga instance, invokes `Handle` and persists the changes.
- Calling `MarkAsComplete()` inside a handler removes the saga data once the message handling ends, finalizing the process.

Saga lookup failures never break command or event processing: if no saga is interested in a message, the message flows exactly as before.

## Correlation

Each message is correlated to a saga instance by a `Guid`. The default implementation reads a `SagaId` or `Identifier` property of type `Guid` from the message. Override `GetSagaId` in the saga class to implement custom correlation logic.

## Getting started

```csharp
using System;
using CrispyWaffle.Events;
using CrispyWaffle.Sagas;

public sealed class OrderStartedEvent : IEvent
{
    public Guid SagaId { get; set; }
}

public sealed class PaymentReceivedEvent : IEvent
{
    public Guid SagaId { get; set; }
}

public sealed class OrderSagaData : ISagaData
{
    public Guid SagaId { get; set; }
    public string State { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool IsCompleted { get; set; }
    public bool OrderStarted { get; set; }
    public bool PaymentReceived { get; set; }
}

public sealed class OrderSaga
    : GenericSagaHandler<OrderSagaData>,
        IStartedBy<OrderStartedEvent>,
        ISagaHandle<PaymentReceivedEvent>
{
    public void Handle(OrderStartedEvent message)
    {
        Data.OrderStarted = true;
        Data.State = "OrderStarted";
    }

    public void Handle(PaymentReceivedEvent message)
    {
        Data.PaymentReceived = true;
        if (Data.OrderStarted)
        {
            MarkAsComplete();
        }
    }
}
```

Then just raise events as usual:

```csharp
EventsConsumer.Raise(new OrderStartedEvent { SagaId = orderId });
EventsConsumer.Raise(new PaymentReceivedEvent { SagaId = orderId });
```

The first event starts the saga and persists its state; the second event loads the state, updates it and, because the saga is complete, removes it.

## Persistence

By default, saga data is stored in memory through `InMemorySagaRepository<TData>`, shared by all saga instances of the same data type. For production scenarios, implement `ISagaRepository<TData>` (SQL, NoSQL or any other storage) and register it in the service locator:

```csharp
public interface ISagaRepository<TData> where TData : class, ISagaData
{
    void Save(TData sagaData);
    TData Load(Guid sagaId);
    void Delete(Guid sagaId);
}

ServiceLocator.Register<ISagaRepository<OrderSagaData>>(() => new SqlSagaRepository());
```

## Timeouts

Use `ScheduleTimeout` inside a `Handle` method to be notified when the saga takes too long. Implement `ISagaTimeout<TTimeout>` and the `Timeout` method to recover or fail the process:

```csharp
public sealed class OrderTimeout { }

public sealed class OrderSaga
    : GenericSagaHandler<OrderSagaData>,
        IStartedBy<OrderStartedEvent>,
        ISagaTimeout<OrderTimeout>
{
    public void Handle(OrderStartedEvent message)
    {
        Data.OrderStarted = true;
        ScheduleTimeout(new OrderTimeout(), TimeSpan.FromMinutes(10));
    }

    public void Timeout(OrderTimeout timeout)
    {
        Data.State = "TimedOut";
        MarkAsComplete();
    }
}
```

If the saga is already completed when the timeout fires, the timeout is ignored.
