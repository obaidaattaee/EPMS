using Epms.Kernel.Tasks;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// A test-only task source registered in the test host as type <c>review</c> (M13 has none yet). Off by default (no rows, instant); M12 tests make it
/// slow (ignores cancellation, like a stuck dependency) or failing, and read which user it was asked for.
/// </summary>
internal sealed class ProbeTaskSource : ITaskSource
{
    public enum Modes { Off, Slow, Throws }
    public static volatile Modes Mode = Modes.Off;
    public static Guid? LastUser;

    public string Type => TaskTypes.Review;

    public async Task<IReadOnlyList<TaskItem>> GetTasksAsync(TaskRequest request, CancellationToken ct)
    {
        LastUser = request.UserId;
        switch (Mode)
        {
            case Modes.Slow:
                await Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None);
                return [];
            case Modes.Throws:
                throw new InvalidOperationException("probe source failure");
            default:
                return [];
        }
    }
}
