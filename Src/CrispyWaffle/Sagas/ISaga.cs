namespace CrispyWaffle.Sagas;

/// <summary>
/// The saga contract.
/// Saga implementations extend this interface (usually through
/// <see cref="GenericSagaHandler{TData}"/>) and persist data implementing
/// <see cref="ISagaData"/>.
/// </summary>
public interface ISaga : ISagaHandler
{
}
