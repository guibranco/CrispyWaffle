using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CouchDB.Driver;
using CouchDB.Driver.Exceptions;
using CrispyWaffle.CouchDB.Cache;
using CrispyWaffle.CouchDB.Utils.Communications;
using FluentAssertions;
using Flurl.Http.Testing;
using Xunit;

namespace CrispyWaffle.Tests.Cache;

public class CouchDBCacheRepositoryIssue1020Tests
{
    private static CouchDBCacheRepository CreateRepository(bool propagate = false)
    {
        var client = new CouchClient("http://localhost");
        return new CouchDBCacheRepository(new CouchDBConnector(client))
        {
            ShouldPropagateExceptions = propagate,
        };
    }

    private static Dictionary<string, object> DocumentJson(
        string key,
        DateTime expiresAt,
        string rev = "1-test"
    )
    {
        return new Dictionary<string, object>
        {
            ["_id"] = key,
            ["_rev"] = rev,
            ["Key"] = key,
            ["Maker"] = "Maker",
            ["TTL"] = "00:10:00",
            ["ExpiresAt"] = expiresAt,
        };
    }

    [Fact]
    public async Task GetAsyncWithSubclassReturnsStoredSubclass()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "issue1020cars", "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", DateTime.UtcNow.AddMinutes(5)));

        var repository = CreateRepository(propagate: true);

        var result = await repository.GetAsync<Issue1020Car>("car-key");

        result.Should().NotBeNull();
        result.Maker.Should().Be("Maker");
    }

    [Fact]
    public async Task TryGetAsyncWithSubclassReturnsStoredSubclass()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "issue1020cars", "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", DateTime.UtcNow.AddMinutes(5)));

        var repository = CreateRepository();

        var (success, result) = await repository.TryGetAsync<Issue1020Car>("car-key");

        success.Should().BeTrue();
        result.Should().NotBeNull();
        result.Maker.Should().Be("Maker");
    }

    [Fact]
    public async Task TryGetAsyncKeyOverloadPropagatesCancellation()
    {
        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();
        var repository = CreateRepository();

        Func<Task> act = async () =>
            await repository.TryGetAsync<Issue1020Car>("car-key", cancellationSource.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TtlAsyncReturnsTimeRemaining()
    {
        using var httpTest = new HttpTest();
        var expiresAt = DateTime.UtcNow.AddMinutes(5);
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", expiresAt));

        var repository = CreateRepository();

        var ttl = await repository.TTLAsync("car-key");

        ttl.Should().BeGreaterThan(TimeSpan.FromMinutes(4));
        ttl.Should().BeLessThanOrEqualTo(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void DisposeDoesNotDisposeInjectedConnectorByDefault()
    {
        var connector = new Issue1020TrackingConnector(new CouchClient("http://localhost"));
        var repository = new CouchDBCacheRepository(connector);

        repository.Dispose();

        connector.WasDisposed.Should().BeFalse();

        var ownedConnector = new Issue1020TrackingConnector(new CouchClient("http://localhost"));
        var ownedRepository = new CouchDBCacheRepository(ownedConnector, true);

        ownedRepository.Dispose();

        ownedConnector.WasDisposed.Should().BeTrue();
    }

    [Fact]
    public async Task SetAsyncWithSubclassUsesBaseDatabaseWithTypedSerialization()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWith("{\"error\":\"not_found\",\"reason\":\"missing\"}", 404);
        httpTest.RespondWithJson(new { ok = true, id = "car-key", rev = "1-a" });
        var repository = CreateRepository();

        await repository.SetAsync(new Issue1020Car("Maker"), "car-key");

        var paths = httpTest
            .CallLog.Select(call => call.Request.RequestUri.AbsolutePath)
            .ToList();
        paths.Should().Contain(path => path == "/couchdbcachedocuments/car-key");
        paths.Should().NotContain(path => path.Contains("issue1020cars", StringComparison.Ordinal));
        var put = httpTest.CallLog.Single(call => call.Request.Method == HttpMethod.Put);
        put.RequestBody.Should().Contain("\"maker\":\"Maker\"");
        put.RequestBody.Should().NotContain("_rev");
    }

    [Fact]
    public async Task GetAsyncWithSubclassReadsBaseDatabase()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", DateTime.UtcNow.AddMinutes(5)));
        var repository = CreateRepository(propagate: true);

        var result = await repository.GetAsync<Issue1020Car>("car-key");

        result.Should().NotBeNull();
        result.Maker.Should().Be("Maker");
        httpTest.CallLog.Select(call => call.Request.RequestUri.AbsolutePath)
            .Should().Contain("/couchdbcachedocuments/car-key");
    }

    [Fact]
    public async Task RemoveAsyncKeyTargetsBaseDatabaseAfterSubclassWrite()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", DateTime.UtcNow.AddMinutes(5)));
        httpTest.RespondWithJson(new { ok = true, id = "car-key", rev = "2-b" });
        var repository = CreateRepository(propagate: true);

        await repository.RemoveAsync("car-key");

        var delete = httpTest.CallLog.Single(call => call.Request.Method == HttpMethod.Delete);
        delete.Request.RequestUri.AbsolutePath.Should().Be("/couchdbcachedocuments/car-key");
    }

    [Fact]
    public async Task GetAsyncSubkeyOverloadUsesSubkeyQueryWhenSubKeyIsNull()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(new { docs = Array.Empty<object>() });
        var repository = CreateRepository(propagate: true);

        var result = await repository.GetAsync<Issue1020Car>("car-key", (string)null);

        result.Should().BeNull();
        var find = httpTest.CallLog.Single(call => call.Request.Method == HttpMethod.Post);
        find.Request.RequestUri.AbsolutePath.Should().Be("/couchdbcachedocuments/_find");
    }

    [Fact]
    public async Task SetAsyncSubkeyOverloadRejectsNullSubKey()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        var repository = CreateRepository(propagate: true);

        Func<Task> act = async () =>
            await repository.SetAsync(new Issue1020Car("Maker"), "car-key", (string)null);

        await act.Should().ThrowAsync<ArgumentNullException>();
        httpTest.CallLog.Should().BeEmpty();
    }

    [Fact]
    public async Task SetAsyncRepeatedKeyUpdatesExistingDocument()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", DateTime.UtcNow.AddMinutes(5)));
        httpTest.RespondWithJson(new { ok = true, id = "car-key", rev = "2-b" });
        var repository = CreateRepository(propagate: true);

        await repository.SetAsync(new Issue1020Car("NewMaker"), "car-key");

        var put = httpTest.CallLog.Single(call => call.Request.Method == HttpMethod.Put);
        put.RequestBody.Should().Contain("\"_rev\":\"1-test\"");
        put.RequestBody.Should().Contain("\"maker\":\"NewMaker\"");
    }

    [Fact]
    public async Task SetAsyncConflictRefreshesDerivedRevisionAndRetries()
    {
        using var httpTest = new HttpTest();
        var expiresAt = DateTime.UtcNow.AddMinutes(5);
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", expiresAt));
        httpTest.RespondWith(
            "{\"error\":\"conflict\",\"reason\":\"Document update conflict.\"}",
            409
        );
        httpTest.RespondWithJson(DocumentJson("car-key", expiresAt, "2-b"));
        httpTest.RespondWithJson(new { ok = true, id = "car-key", rev = "3-c" });
        var repository = CreateRepository(propagate: true);

        await repository.SetAsync(new Issue1020Car("NewMaker"), "car-key");

        var puts = httpTest.CallLog
            .Where(call => call.Request.Method == HttpMethod.Put)
            .ToList();
        puts.Should().HaveCount(2);
        puts[0].RequestBody.Should().Contain("\"_rev\":\"1-test\"");
        puts[1].RequestBody.Should().Contain("\"_rev\":\"2-b\"");
    }

    [Fact]
    public async Task SetSpecificAsyncConflictWithCallerRevisionIsNotRetried()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "issue1020cars" });
        httpTest.RespondWith(
            "{\"error\":\"conflict\",\"reason\":\"Document update conflict.\"}",
            409
        );
        var repository = CreateRepository(propagate: true);
        var document = new Issue1020Car("NewMaker") { Rev = "caller-rev" };

        Func<Task> act = async () => await repository.SetSpecificAsync(document, "car-key");

        await act.Should().ThrowAsync<CouchConflictException>();
        httpTest.CallLog
            .Count(call => call.Request.Method == HttpMethod.Put)
            .Should()
            .Be(1);
        document.Rev.Should().Be("caller-rev");
    }

    [Fact]
    public async Task SetAsyncRestoresDerivedRevisionWhenUpsertFails()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", DateTime.UtcNow.AddMinutes(5)));
        httpTest.RespondWith("{\"error\":\"internal\",\"reason\":\"boom\"}", 500);
        var repository = CreateRepository(propagate: true);
        var document = new Issue1020Car("NewMaker");

        Func<Task> act = async () => await repository.SetAsync(document, "car-key");

        await act.Should().ThrowAsync<Exception>();
        document.Rev.Should().BeNull();
    }

    [Fact]
    public async Task SetAsyncRestoresOriginalEmptyRevisionWhenUpsertFails()
    {
        using var httpTest = new HttpTest();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWith("{\"error\":\"not_found\",\"reason\":\"missing\"}", 404);
        httpTest.RespondWith("{\"error\":\"internal\",\"reason\":\"boom\"}", 500);
        var repository = CreateRepository(propagate: true);
        var document = new Issue1020Car("NewMaker") { Rev = "" };

        Func<Task> act = async () => await repository.SetAsync(document, "car-key");

        await act.Should().ThrowAsync<Exception>();
        document.Rev.Should().Be("");
    }

    [Fact]
    public async Task SetAsyncStopsRetryAndRestoresRevisionWhenCancelledDuringRevisionLookup()
    {
        using var httpTest = new HttpTest();
        var expiresAt = DateTime.UtcNow.AddMinutes(5);
        using var cancellationSource = new CancellationTokenSource();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", expiresAt));
        httpTest.RespondWith(
            "{\"error\":\"conflict\",\"reason\":\"Document update conflict.\"}",
            409
        );
        httpTest.RespondWithJson(DocumentJson("car-key", expiresAt, "2-b"));
        httpTest.RespondWithJson(new { ok = true, id = "car-key", rev = "3-c" });
        int documentReads = 0;
        httpTest.Settings.AfterCall = call =>
        {
            if (
                call.Request.Method == HttpMethod.Get
                && call.Request.RequestUri.AbsolutePath.EndsWith("/car-key", StringComparison.Ordinal)
                && Interlocked.Increment(ref documentReads) == 2
            )
            {
                cancellationSource.Cancel();
            }
        };
        var repository = CreateRepository(propagate: true);
        var document = new Issue1020Car("NewMaker");

        Func<Task> act = async () =>
            await repository.SetAsync(
                document,
                "car-key",
                cancellationToken: cancellationSource.Token
            );

        await act.Should().ThrowAsync<OperationCanceledException>();
        httpTest.CallLog.Count(call => call.Request.Method == HttpMethod.Put).Should().Be(1);
        document.Rev.Should().BeNull();
    }

    [Fact]
    public async Task SetAsyncStopsConflictRetriesWhenCancelled()
    {
        using var httpTest = new HttpTest();
        var expiresAt = DateTime.UtcNow.AddMinutes(5);
        using var cancellationSource = new CancellationTokenSource();
        httpTest.RespondWithJson(new[] { "couchdbcachedocuments" });
        httpTest.RespondWithJson(DocumentJson("car-key", expiresAt));
        httpTest.RespondWith(
            "{\"error\":\"conflict\",\"reason\":\"Document update conflict.\"}",
            409
        );
        httpTest.Settings.AfterCall = call =>
        {
            if (call.Request.Method == HttpMethod.Put)
            {
                cancellationSource.Cancel();
            }
        };
        var repository = CreateRepository(propagate: true);

        Func<Task> act = async () =>
            await repository.SetAsync(
                new Issue1020Car("NewMaker"),
                "car-key",
                cancellationToken: cancellationSource.Token
            );

        await act.Should().ThrowAsync<OperationCanceledException>();
        httpTest.CallLog.Count(call => call.Request.Method == HttpMethod.Put).Should().Be(1);
        httpTest.CallLog
            .Count(call =>
                call.Request.Method == HttpMethod.Get
                && call.Request.RequestUri.AbsolutePath.EndsWith("/car-key", StringComparison.Ordinal)
            )
            .Should()
            .Be(1);
    }
}

public class Issue1020Car : CouchDBCacheDocument
{
    public Issue1020Car(string maker) => Maker = maker;

    public Issue1020Car() { }

    public string Maker { get; set; }
}

public class Issue1020TrackingConnector : CouchDBConnector
{
    public Issue1020TrackingConnector(CouchClient client)
        : base(client) { }

    public bool WasDisposed { get; private set; }

    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
    }
}
