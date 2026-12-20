using System;

namespace CrispyWaffle.Sagas;

/// <summary>
/// The saga data interface.
/// Holds and manages the state of a saga process.
/// </summary>
public interface ISagaData
{
    /// <summary>
    /// Gets or sets the saga identifier.
    /// </summary>
    Guid SagaId { get; set; }

    /// <summary>
    /// Gets or sets the state of the saga.
    /// </summary>
    string State { get; set; }

    /// <summary>
    /// Gets or sets the date and time the saga was created.
    /// </summary>
    DateTime CreatedAt { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the saga is completed.
    /// When <see langword="true"/> the saga data is removed from the repository.
    /// </summary>
    bool IsCompleted { get; set; }
}
