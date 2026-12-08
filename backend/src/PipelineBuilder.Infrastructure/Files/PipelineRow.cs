using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal sealed record PipelineRow(Dictionary<string, object?> Values, long RecordNumber, long BatchNumber = 0,
    bool IsBoundary = false, Func<CancellationToken, Task>? Settlement = null, string? GroupKey = null)
{
    public const int BatchSize = 1024;

    public static PipelineRow Boundary(long batchNumber, Func<CancellationToken, Task>? settlement = null) =>
        new([], 0, batchNumber, true, settlement);
}

internal sealed class RunState
{
    public long Read;
    public long Rejected;
}

internal static class RowConversion
{
    public static object? Convert(string? text, Column column, string? format, long row, string blockId)
    {
        try { return ValueConversion.Convert(text, column, format); }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new PipelineDataException($"Record {row}, column '{column.Name}' cannot be converted to {column.Type}; check nullability, format, precision and scale.", blockId);
        }
    }
}
