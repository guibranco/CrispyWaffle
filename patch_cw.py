import re
p = 'Src/CrispyWaffle.CouchDB/Cache/CouchDBCacheRepository.cs'
s = open(p).read()

def rep(old, new):
    global s
    assert old in s, old[:120]
    s = s.replace(old, new, 1)

rep('''            var doc = await clientDb.FindAsync(key);
            if (doc != default && doc.ExpiresAt != default && doc.ExpiresAt <= DateTime.UtcNow)
            {
                // Delete the revision that was read: if another writer renewed the document in the
                // meantime, CouchDB rejects this stale delete with a conflict instead of losing the renewal.
                await clientDb.DeleteAsync(doc).ConfigureAwait(false);
                return default;
            }''', '''            var doc = await clientDb.FindAsync(key);
            if (doc != default && doc.ExpiresAt != default && doc.ExpiresAt <= DateTime.UtcNow)
            {
                // Delete the revision that was read: if another writer renewed the document in the
                // meantime, CouchDB rejects this stale delete with a conflict instead of losing the renewal.
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await clientDb.DeleteAsync(doc).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    LogConsumer.Error($"Failed to delete expired document with key: {key}", e);
                    if (ShouldPropagateExceptions)
                    {
                        throw;
                    }

                    LogConsumer.Handle(e);
                }

                return default;
            }''')

rep('''            if (doc != default && doc.ExpiresAt != default && doc.ExpiresAt <= DateTime.UtcNow)
            {
                // Delete the revision that was read so a concurrent renewal is not removed.
                await client.DeleteAsync(doc).ConfigureAwait(false);
                return default;
            }''', '''            if (doc != default && doc.ExpiresAt != default && doc.ExpiresAt <= DateTime.UtcNow)
            {
                // Delete the revision that was read so a concurrent renewal is not removed.
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await client.DeleteAsync(doc).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    LogConsumer.Error(
                        $"Failed to delete expired document with key: {key} and sub key: {subKey}",
                        e
                    );
                    if (ShouldPropagateExceptions)
                    {
                        throw;
                    }

                    LogConsumer.Handle(e);
                }

                return default;
            }''')

rep('''            if (
                doc != default
                && doc.ExpiresAt != default
                && doc.ExpiresAt <= DateTime.UtcNow
            )
            {
                await db.DeleteAsync(doc).ConfigureAwait(false);
                return default;
            }''', '''            if (
                doc != default
                && doc.ExpiresAt != default
                && doc.ExpiresAt <= DateTime.UtcNow
            )
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await db.DeleteAsync(doc).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    LogConsumer.Error($"Failed to delete expired document with key: {key}", e);
                    if (ShouldPropagateExceptions)
                    {
                        throw;
                    }

                    LogConsumer.Handle(e);
                }

                return default;
            }''')

rep('''    public async ValueTask SetAsync<T>(
        T value,
        string key,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default
    )
    {
        if (!typeof(CouchDBCacheDocument).IsAssignableFrom(typeof(T)))
        {
            return;
        }

        await SetCacheByRuntimeTypeAsync(value, key, false, null, ttl, cancellationToken)
            .ConfigureAwait(false);
    }''', '''    public async ValueTask SetAsync<T>(
        T value,
        string key,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!typeof(CouchDBCacheDocument).IsAssignableFrom(typeof(T)))
            {
                return;
            }

            await SetCacheByRuntimeTypeAsync(value, key, false, null, ttl, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            LogConsumer.Warning($"Operation cancelled while setting document with key: {key}");
            throw;
        }
        catch (Exception ex)
        {
            LogConsumer.Error(
                $"Failed to set cache item with key: '{key}', type: {typeof(T).Name}",
                ex
            );
            if (ShouldPropagateExceptions)
            {
                throw;
            }
        }
    }''')

open(p, 'w').write(s)
print('cw patched')
