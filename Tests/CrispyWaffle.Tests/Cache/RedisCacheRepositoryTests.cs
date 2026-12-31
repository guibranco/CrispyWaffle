using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CrispyWaffle.Redis.Cache;
using CrispyWaffle.Redis.Utils.Communications;
using FluentAssertions;
using NSubstitute;
using StackExchange.Redis;
using StackExchange.Redis.Extensions.Core;
using StackExchange.Redis.Extensions.Core.Abstractions;
using Xunit;

namespace CrispyWaffle.Tests.Cache;

public class RedisCacheRepositoryTests
{
    private readonly IDatabase _database;
    private readonly IRedisClient _client;
    private readonly IRedisConnectionPoolManager _connectionPoolManager;
    private readonly RedisConnector _connector;
    private readonly RedisCacheRepository _repository;

    public RedisCacheRepositoryTests()
    {
        const string key = "test-key";
        const string value = "test-value";

        _database = Substitute.For<IDatabase>();
        _database.StringGet(key, CommandFlags.PreferReplica).Returns(new RedisValue(value));
        _connectionPoolManager = Substitute.For<IRedisConnectionPoolManager>();
        _connectionPoolManager.GetConnection().GetDatabase(0).Returns(_database);
        var serializer = Substitute.For<ISerializer>();
        serializer.Deserialize<string>(Arg.Any<byte[]>()).Returns(value);
        serializer.Serialize(Arg.Is(value)).Returns(Encoding.UTF8.GetBytes(value));
        _client = Substitute.For<IRedisClient>();
        _connector = Substitute.For<RedisConnector>(
            _client,
            _connectionPoolManager,
            serializer,
            "prefix"
        );
        _repository = new RedisCacheRepository(_connector);
    }

    [Fact]
    public void SetToDatabaseShouldStoreValue()
    {
        // Arrange
        var key = "test-key";
        var value = "test-value";

        // Act
        _repository.SetToDatabase(value, key, 0);

        // Assert
        _connector.Received(1).GetDatabase(0);
        _database
            .Received(1)
            .StringSet(key, Arg.Any<RedisValue>(), null, When.Always, CommandFlags.None);
    }

    [Fact]
    public void GetFromDatabaseShouldReturnStoredValue()
    {
        // Arrange
        var key = "test-key";
        var expectedValue = "test-value";

        // Act
        var actualValue = _repository.GetFromDatabase<string>(key, 0);

        // Assert
        actualValue.Should().Be(expectedValue);
    }

    [Fact]
    public void RemoveFromDatabaseShouldRemoveValue()
    {
        // Arrange
        var key = "test-key";

        // Act
        _repository.RemoveFromDatabase(key, 0);

        // Assert
        _connector.Received(1).GetDatabase(0).KeyDelete(key, CommandFlags.FireAndForget);
    }

    [Fact]
    public async Task GetAsyncWithSubKeyShouldReturnTheHashField()
    {
        // Arrange
        _client.Db0.ExistsAsync("user:42").Returns(true);
        _client.Db0.HashExistsAsync("user:42", "name").Returns(true);
        _client
            .Db0.HashGetAsync<string>("user:42", "name", CommandFlags.PreferReplica)
            .Returns("Alice");

        // Act
        var value = await _repository.GetAsync<string>("user:42", "name");

        // Assert
        value.Should().Be("Alice");
    }

    [Fact]
    public async Task GetAsyncWithMissingSubKeyShouldThrow()
    {
        // Arrange
        _client.Db0.ExistsAsync("user:42").Returns(true);
        _client.Db0.HashExistsAsync("user:42", "missing").Returns(false);

        // Act
        var act = async () => await _repository.GetAsync<string>("user:42", "missing");

        // Assert
        await act.Should()
            .ThrowAsync<InvalidOperationException>()
            .WithMessage("Unable to get the item with key user:42 and sub key missing");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task GetAsyncWithoutASubKeyShouldThrow(string subKey)
    {
        // Act
        var act = async () => await _repository.GetAsync<string>("user:42", subKey);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("subKey");
    }

    [Fact]
    public async Task RemoveAsyncWithSubKeyShouldNotDeleteWhenTheTokenIsCanceled()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        var act = () => _repository.RemoveAsync("user:42", "name", cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        await _client
            .Db0.DidNotReceive()
            .HashDeleteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CommandFlags>());
    }

    [Fact]
    public void DisposeShouldNotDisposeTheConnector()
    {
        // Act
        _repository.Dispose();

        // Assert
        _connectionPoolManager.DidNotReceive().Dispose();
    }
}
