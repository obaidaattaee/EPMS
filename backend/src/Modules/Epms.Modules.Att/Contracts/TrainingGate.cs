namespace Epms.Modules.Att.Contracts;

/// <summary>
/// LMS training a document marks "required before acknowledgment" (TRN-03, G-M11-1). M11 implements it; until then nothing is required.
/// The acknowledgment is refused (422 training_not_completed) while any of it is outstanding for the person.
/// </summary>
public interface ITrainingGate
{
    /// <summary>How many required trainings of the document the person hasn't completed.</summary>
    Task<int> OutstandingAsync(Guid userId, Guid documentId, CancellationToken ct);
}

internal sealed class NoTrainingGate : ITrainingGate
{
    public Task<int> OutstandingAsync(Guid userId, Guid documentId, CancellationToken ct) => Task.FromResult(0);
}
