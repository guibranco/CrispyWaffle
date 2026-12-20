using System;

namespace CrispyWaffle.Sagas;

/// <summary>
/// The saga repository interface.
/// Persists saga data. Implementations may target SQL, NoSQL or in-memory storage.
/// </summary>
/// <typeparam name="TData">The type of the saga data.</typeparam>
public interface ISagaRepository<TData>
    where TData : class, ISagaData
{
    /// <summary>
    /// Saves the saga data.
    /// </summary>
    /// <param name="sagaData">The saga data.</param>
    void Save(TData sagaData);

    /// <summary>
    /// Loads the saga data for the specified saga identifier.
    /// </summary>
    /// <param name="sagaId">The saga identifier.</param>
    /// <returns>The saga data or <see langword="null"/> when not found.</returns>
    TData Load(Guid sagaId);

    /// <summary>
    /// Deletes the saga data for the specified saga identifier.
    /// </summary>
    /// <param name="sagaId">The saga identifier.</param>
    void Delete(Guid sagaId);
}
