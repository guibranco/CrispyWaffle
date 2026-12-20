using System;

namespace CrispyWaffle.Sagas;

/// <summary>
/// A base saga data class implementation.
/// </summary>
public class SagaData : ISagaData
{
    /// <inheritdoc />
    public Guid SagaId { get; set; }

    /// <inheritdoc />
    public string State { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public bool IsCompleted { get; set; }
}
