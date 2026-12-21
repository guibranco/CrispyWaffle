using System;
using System.Threading.Tasks;
using CrispyWaffle.Events;
using Xunit;

namespace CrispyWaffle.Tests.Events;

public class EventsTests
{
    [Fact]
    public void ValidateRaiseEvent()
    {
        var @event = new TestObjects.TestDoneEvent(Guid.NewGuid(), @"Sample test");
        EventsConsumer.Raise(@event);
        Assert.Equal("Sample test", @event.Text);
    }

    [Fact]
    public async Task ValidateRaiseEventAsync()
    {
        var @event = new TestObjects.TestDoneEvent(Guid.NewGuid(), @"Sample test");
        await EventsConsumer.RaiseAsync(@event);
        Assert.Equal("Sample test", @event.Text);
    }

    [Fact]
    public async Task RaiseAsyncPropagatesHandlerFailure()
    {
        var @event = new TestObjects.TestDoneEvent(Guid.NewGuid(), @"Sample test");
        @event.OnHandle = async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("handler failed");
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => EventsConsumer.RaiseAsync(@event)
        );
        Assert.Equal("handler failed", error.Message);
        Assert.Equal("Sample test", @event.Text);
    }

    [Fact]
    public void ValidateRaiseEventWithException()
    {
        var @event = new TestObjects.ExceptionEvent(Guid.NewGuid());
        var result = Assert.Throws<NotImplementedException>(() => EventsConsumer.Raise(@event));
        Assert.Equal(@event.Identifier.ToString(), result.Message);
    }
}
