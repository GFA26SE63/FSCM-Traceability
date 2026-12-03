namespace Fscm.Traceability.Models;

public sealed class FactorySkuSyncRun
{
    public Guid Id { get; init; }
    public Guid? RetryOfId { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public string Status { get; init; } = "Running";
    public int? SkuCount { get; init; }
    public string? Error { get; init; }
}
