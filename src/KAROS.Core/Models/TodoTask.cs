namespace KAROS.Core.Models;

public sealed record TodoTask
{
    public long Id { get; init; }
    public string Text { get; init; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
}

public sealed record CompletedTaskLog
{
    public long Id { get; init; }
    public long OriginalTaskId { get; init; }
    public string Text { get; init; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset CompletedAtUtc { get; init; }
}
