using System;
using System.Threading.Tasks;
using CrispyWaffle.Events;
using CrispyWaffle.Sagas;
using Xunit;
using static CrispyWaffle.Tests.Sagas.TestSagaObjects;

namespace CrispyWaffle.Tests.Sagas;

public class SagasTests
{
    [Fact]
    public void ValidateSagaIsStartedByEvent()
    {
        var sagaId = Guid.NewGuid();

        EventsConsumer.Raise(new OrderStartedEvent(sagaId));

        var data = GenericSagaHandler<OrderSagaData>.DefaultRepository.Load(sagaId);
        Assert.NotNull(data);
        Assert.True(data.OrderStarted);
        Assert.Equal("OrderStarted", data.State);
        Assert.False(data.IsCompleted);
        Assert.Equal(sagaId, data.SagaId);
    }

    [Fact]
    public void ValidateSagaContinuesAndCompletes()
    {
        var sagaId = Guid.NewGuid();

        EventsConsumer.Raise(new OrderStartedEvent(sagaId));
        EventsConsumer.Raise(new PaymentReceivedEvent(sagaId));

        Assert.Null(GenericSagaHandler<OrderSagaData>.DefaultRepository.Load(sagaId));
    }

    [Fact]
    public void ValidateUnstartedMessagesAreIgnored()
    {
        var sagaId = Guid.NewGuid();

        EventsConsumer.Raise(new PaymentReceivedEvent(sagaId));

        Assert.Null(GenericSagaHandler<OrderSagaData>.DefaultRepository.Load(sagaId));
    }

    [Fact]
    public async Task ValidateSagaTimeoutIsScheduledAndCompletesSaga()
    {
        var sagaId = Guid.NewGuid();

        EventsConsumer.Raise(new CompletingStartedEvent(sagaId));

        var started = GenericSagaHandler<CompletingSagaData>.DefaultRepository.Load(sagaId);
        Assert.NotNull(started);
        Assert.True(started.Started);

        await Task.Delay(1000);

        Assert.Null(GenericSagaHandler<CompletingSagaData>.DefaultRepository.Load(sagaId));
    }

    [Fact]
    public async Task ValidateUnmatchedTimeoutIsIgnored()
    {
        var sagaId = Guid.NewGuid();

        EventsConsumer.Raise(new SchedulingStartedEvent(sagaId));

        await Task.Delay(1000);

        var data = GenericSagaHandler<SchedulingSagaData>.DefaultRepository.Load(sagaId);
        Assert.NotNull(data);
        Assert.True(data.Started);
        Assert.False(data.IsCompleted);
    }

    [Fact]
    public void ValidateSagaReceiveAsyncDirectly()
    {
        var sagaId = Guid.NewGuid();

        var saga = new OrderSaga();
        saga.ReceiveAsync(new OrderStartedEvent(sagaId)).GetAwaiter().GetResult();

        var data = GenericSagaHandler<OrderSagaData>.DefaultRepository.Load(sagaId);
        Assert.NotNull(data);
        Assert.True(data.OrderStarted);

        saga = new OrderSaga();
        saga.ReceiveAsync(new PaymentReceivedEvent(sagaId)).GetAwaiter().GetResult();

        Assert.Null(GenericSagaHandler<OrderSagaData>.DefaultRepository.Load(sagaId));
    }

    [Fact]
    public void ValidateSagaDataPersistsAcrossHandlers()
    {
        var sagaId = Guid.NewGuid();

        EventsConsumer.Raise(new OrderStartedEvent(sagaId));

        var repository = GenericSagaHandler<OrderSagaData>.DefaultRepository;
        var first = repository.Load(sagaId);
        Assert.NotNull(first);

        repository.Save(first);
        var second = repository.Load(sagaId);
        Assert.Equal(first.SagaId, second.SagaId);
        Assert.Equal(first.CreatedAt, second.CreatedAt);
    }
}
