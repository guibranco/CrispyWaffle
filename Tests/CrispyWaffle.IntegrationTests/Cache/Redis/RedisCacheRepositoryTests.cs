using System;
using System.Text.Json;
using System.Threading.Tasks;
using CrispyWaffle.Redis.Cache;
using CrispyWaffle.Redis.Utils.Communications;
using StackExchange.Redis.Extensions.Core;
using Xunit;

namespace CrispyWaffle.IntegrationTests.Cache.Redis;

public class RedisCacheRepositoryTests : IDisposable
{
    private readonly RedisConnector _connector;
    private readonly RedisCacheRepository _repository;

    public RedisCacheRepositoryTests()
    {
        var host = Environment.GetEnvironmentVariable("REDIS_HOST") ?? "localhost";
        var port = int.TryParse(Environment.GetEnvironmentVariable("REDIS_PORT"), out var p)
            ? p
            : 6379;
        var password = Environment.GetEnvironmentVariable("REDIS_PASSWORD");
        var serializer = new TestJsonSerializer();
        _connector = new RedisConnector(host, port, password, serializer);

        _repository = new RedisCacheRepository(_connector);
    }

    [Fact]
    public async Task Should_Set_And_Get_Value_From_Redis()
    {
        // Arrange
        var key = $"crispy:it:{Guid.NewGuid()}";
        var value = "integration-test-value";

        await _repository.SetAsync(value, key);
        var result = await _repository.GetAsync<string>(key);

        Assert.Equal(value, result);
        await _repository.RemoveAsync(key);
    }

    [Fact]
    public async Task Should_Delete_Value_From_Redis()
    {
        var key = $"crispy:it:{Guid.NewGuid()}";
        var value = "to-be-deleted";

        await _repository.SetAsync(value, key);

        // Confirm the value actually round-tripped through Redis before deleting it,
        // otherwise the assertion below would also pass vacuously if Redis were unreachable.
        Assert.Equal(value, await _repository.GetAsync<string>(key));

        await _repository.RemoveAsync(key);

        // RemoveAsync uses CommandFlags.FireAndForget, and the connection pool may send the next
        // read on a different connection, so Redis can serve it before the delete is applied.
        // Wait until the delete is observable before asserting on GetAsync.
        Assert.True(
            await WaitUntilRemovedAsync(key, TimeSpan.FromSeconds(5)),
            $"Key '{key}' was still present 5 seconds after RemoveAsync."
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.GetAsync<string>(key).AsTask()
        );
        Assert.Contains("Unable to get the item with key", ex.Message);
    }

    [Fact]
    public async Task Should_Set_And_Get_Sub_Key_From_Redis()
    {
        var key = $"crispy:it:{Guid.NewGuid()}";
        var value = "sub-key-value";

        await _repository.SetAsync(value, key, "name");

        // SetAsync with a sub-key uses CommandFlags.FireAndForget, so wait until the write is observable.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (
            !(await _repository.TryGetAsync<string>(key, "name")).Success
            && DateTime.UtcNow < deadline
        )
        {
            await Task.Delay(50);
        }

        Assert.Equal(value, await _repository.GetAsync<string>(key, "name"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.GetAsync<string>(key, "missing").AsTask()
        );
        Assert.Contains("Unable to get the item with key", ex.Message);

        await _repository.RemoveAsync(key);
    }

    private async Task<bool> WaitUntilRemovedAsync(string key, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            var (found, _) = await _repository.TryGetAsync<string>(key);
            if (!found)
            {
                return true;
            }

            await Task.Delay(50);
        } while (DateTime.UtcNow < deadline);

        return false;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected void Dispose(bool disposing)
    {
        if (disposing)
        {
            _repository?.Dispose();
            _connector?.Dispose();
        }
    }
}

public class TestJsonSerializer : ISerializer
{
    private readonly JsonSerializerOptions _options;

    public TestJsonSerializer(JsonSerializerOptions options = null)
    {
        _options = options
            ?? new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true,
            };
    }

    public byte[] Serialize<T>(T item)
    {
        return JsonSerializer.SerializeToUtf8Bytes<T>(item, _options);
    }

    public T Deserialize<T>(byte[] serializedObject)
    {
        return JsonSerializer.Deserialize<T>(serializedObject, _options);
    }
}
