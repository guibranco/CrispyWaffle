using System;
using CrispyWaffle.Events;
using CrispyWaffle.Sagas;

namespace CrispyWaffle.Tests.Sagas;

internal class TestSagaObjects
{
    internal sealed class OrderStartedEvent : IEvent
    {
        public Guid SagaId { get; }

        public OrderStartedEvent(Guid sagaId) => SagaId = sagaId;
    }

    internal sealed class PaymentReceivedEvent : IEvent
    {
        public Guid SagaId { get; }

        public PaymentReceivedEvent(Guid sagaId) => SagaId = sagaId;
    }

    internal sealed class SchedulingStartedEvent : IEvent
    {
        public Guid SagaId { get; }

        public SchedulingStartedEvent(Guid sagaId) => SagaId = sagaId;
    }

    internal sealed class CompletingStartedEvent : IEvent
    {
        public Guid SagaId { get; }

        public CompletingStartedEvent(Guid sagaId) => SagaId = sagaId;
    }

    internal sealed class ShipmentArrangedEvent : IEvent
    {
        public Guid SagaId { get; }

        public ShipmentArrangedEvent(Guid sagaId) => SagaId = sagaId;
    }

    internal sealed class FailingPaymentEvent : IEvent
    {
        public Guid SagaId { get; }

        public FailingPaymentEvent(Guid sagaId) => SagaId = sagaId;
    }

    internal class OrderSagaData : SagaData
    {
        public bool OrderStarted { get; set; }

        public bool PaymentReceived { get; set; }

        public bool ShipmentArranged { get; set; }
    }

    internal class SchedulingSagaData : SagaData
    {
        public bool Started { get; set; }

        public bool TimeoutReceived { get; set; }
    }

    internal class CompletingSagaData : SagaData
    {
        public bool Started { get; set; }

        public bool TimedOut { get; set; }
    }

    internal sealed class OrderTimeout
    {
        public string Reason { get; } = "Order timed out";
    }

    internal sealed class OrderSaga
        : GenericSagaHandler<OrderSagaData>,
            IStartedBy<OrderStartedEvent>,
            ISagaHandle<PaymentReceivedEvent>,
            ISagaHandle<ShipmentArrangedEvent>,
            ISagaHandle<FailingPaymentEvent>
    {
        public void Handle(OrderStartedEvent message)
        {
            Data.OrderStarted = true;
            Data.State = "OrderStarted";
        }

        public void Handle(PaymentReceivedEvent message)
        {
            Data.PaymentReceived = true;
            Data.State = "PaymentReceived";
            if (Data.OrderStarted)
            {
                MarkAsComplete();
            }
        }

        public void Handle(ShipmentArrangedEvent message)
        {
            Data.ShipmentArranged = true;
            Data.State = "ShipmentArranged";
        }

        public void Handle(FailingPaymentEvent message)
        {
            Data.PaymentReceived = true;
            throw new InvalidOperationException("Simulated handler failure");
        }
    }

    internal sealed class ThrowingSaga
        : GenericSagaHandler<SchedulingSagaData>,
            IStartedBy<OrderStartedEvent>
    {
        public void Handle(OrderStartedEvent message)
        {
            throw new InvalidOperationException("Simulated saga failure");
        }
    }

    internal sealed class SchedulingSaga
        : GenericSagaHandler<SchedulingSagaData>,
            IStartedBy<SchedulingStartedEvent>,
            ISagaTimeout<OrderTimeout>
    {
        public void Handle(SchedulingStartedEvent message)
        {
            Data.Started = true;
            Data.State = "Started";
            ScheduleTimeout(new OrderTimeout(), TimeSpan.FromMilliseconds(200));
        }

        public void Timeout(OrderTimeout timeout)
        {
            Data.TimeoutReceived = true;
        }
    }

    internal sealed class CompletingSaga
        : GenericSagaHandler<CompletingSagaData>,
            IStartedBy<CompletingStartedEvent>,
            ISagaTimeout<OrderTimeout>
    {
        public void Handle(CompletingStartedEvent message)
        {
            Data.Started = true;
            Data.State = "Started";
            ScheduleTimeout(new OrderTimeout(), TimeSpan.FromMilliseconds(200));
        }

        public void Timeout(OrderTimeout timeout)
        {
            Data.TimedOut = true;
            Data.State = "TimedOut";
            MarkAsComplete();
        }
    }
}
