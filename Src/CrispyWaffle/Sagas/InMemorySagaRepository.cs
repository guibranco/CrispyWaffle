using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace CrispyWaffle.Sagas;

/// <summary>
/// An in-memory saga repository.
/// Suitable for testing and single-node scenarios.
/// </summary>
/// <typeparam name="TData">The type of the saga data.</typeparam>
public class InMemorySagaRepository<TData> : ISagaRepository<TData>
    where TData : class, ISagaData
{
    /// <summary>
    /// The stored saga instances.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, TData> _storage = new();

    /// <inheritdoc />
    public void Save(TData sagaData) => _storage[sagaData.SagaId] = Copy(sagaData);

    /// <inheritdoc />
    public TData Load(Guid sagaId) =>
        _storage.TryGetValue(sagaId, out var data) ? Copy(data) : null;

    /// <summary>
    /// Creates a shallow copy of the stored data so handler mutations are only
    /// visible to the repository after a successful save.
    /// </summary>
    /// <param name="data">The stored saga data.</param>
    /// <returns>A shallow copy of the saga data.</returns>
    private static TData Copy(TData data) =>
        (TData)typeof(object)
            .GetTypeInfo()
            .GetDeclaredMethod(nameof(MemberwiseClone))
            .Invoke(data, null);

    /// <inheritdoc />
    public void Delete(Guid sagaId) => _storage.TryRemove(sagaId, out _);
}
