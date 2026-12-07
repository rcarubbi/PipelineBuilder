using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

public sealed partial class PipelineFiles
{
    private sealed class AggregateGroup(object?[] keys, long rows, object?[] values)
    {
        public object?[] Keys { get; } = keys;
        public long Rows { get; set; } = rows;
        public object?[] Values { get; } = values;
    }
    private static async IAsyncEnumerable<PipelineRow> ApplyRowTransform(IAsyncEnumerable<PipelineRow> rows, PipelineStep step,
        Column[] schema, RunState state, Func<CancellationToken, Task<bool>> isCancelled,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        long processed = 0;
        await foreach (var entry in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsBoundary) { yield return entry; continue; }
            if (++processed % BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
            var row = entry.Values;
            switch (step)
            {
                case MapStep map:
                    row = map.Mappings.ToDictionary(m => m.Target.Name,
                        m => ConvertValue(ValueConversion.Format(row[m.Source]), m.Target, m.Format, entry.RecordNumber, map.Id),
                        StringComparer.Ordinal);
                    break;
                case FilterStep filter when !filter.Criteria.Evaluate(row, schema):
                    continue;
                case ValidateRowsStep validate:
                    var failed = validate.Rules.FirstOrDefault(rule => !rule.Criteria.Evaluate(row, schema));
                    if (failed is not null)
                    {
                        if (validate.OnInvalid == InvalidRowAction.Fail)
                            throw new PipelineDataException($"Validation rule '{failed.Name}' failed at source record {entry.RecordNumber}.", validate.Id);
                        state.Rejected++;
                        continue;
                    }
                    break;
            }
            yield return new(row, entry.RecordNumber, entry.BatchNumber);
        }
    }

    private static async IAsyncEnumerable<PipelineRow> ApplyAggregate(IAsyncEnumerable<PipelineRow> rows, GroupAggregateStep step,
        Func<CancellationToken, Task<bool>> isCancelled,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool batchMode)
    {
        var groups = new Dictionary<string, AggregateGroup>(StringComparer.Ordinal);
        var ordered = new List<AggregateGroup>();
        long processed = 0;
        long outputRecordNumber = 0;
        long lastBatch = 1;
        var dirty = false;
        await foreach (var entry in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsBoundary)
            {
                if (batchMode && dirty)
                {
                    var snapshot = await BuildAggregateRows(ordered, step, ct, isCancelled);
                    foreach (var row in snapshot)
                        yield return row with { RecordNumber = ++outputRecordNumber, BatchNumber = entry.BatchNumber };
                    dirty = false;
                }
                // Forward every boundary: it may carry delivery settlements even when no snapshot is due.
                yield return entry;
                continue;
            }
            lastBatch = entry.BatchNumber;
            if (++processed % BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
            try
            {
                var values = entry.Values;
                var keys = step.GroupBy.Select(name => values[name]).ToArray();
                var groupKey = string.Join("", step.GroupBy.Select(name =>
                {
                    var value = values[name];
                    if (value is null) return "-1:";
                    var formatted = ValueConversion.Format(value) ?? "";
                    return $"{formatted.Length}:{formatted}";
                }));
                if (!groups.TryGetValue(groupKey, out var group))
                {
                    if (groups.Count >= step.MaxGroups)
                        throw new PipelineDataException($"Group count exceeds the configured limit of {step.MaxGroups}.", step.Id);
                    group = new(keys, 0, new object?[step.Aggregations.Length]);
                    groups.Add(groupKey, group);
                    ordered.Add(group);
                }
                group.Rows = checked(group.Rows + 1);
                for (var i = 0; i < step.Aggregations.Length; i++)
                {
                    var aggregate = step.Aggregations[i];
                    if (aggregate.Operation == AggregateOperation.Count) continue;
                    var value = values[aggregate.Source!];
                    if (value is null) continue;
                    var current = group.Values[i];
                    group.Values[i] = aggregate.Operation switch
                    {
                        AggregateOperation.Sum => Add(current, value),
                        AggregateOperation.Min => current is null || Compare(value, current) < 0 ? value : current,
                        AggregateOperation.Max => current is null || Compare(value, current) > 0 ? value : current,
                        _ => current,
                    };
                }
                dirty = true;
            }
            catch (OverflowException ex) { throw new PipelineDataException("Aggregate value exceeded its output type range.", step.Id, ex); }
        }
        if (step.GroupBy.Length == 0 && ordered.Count == 0 && processed == 0)
            ordered.Add(new([], 0, new object?[step.Aggregations.Length]));
        if (!batchMode || dirty || processed == 0)
            foreach (var row in await BuildAggregateRows(ordered, step, ct, isCancelled))
                yield return row with { RecordNumber = ++outputRecordNumber, BatchNumber = batchMode ? lastBatch : 0 };
    }

    private static async Task<List<PipelineRow>> BuildAggregateRows(List<AggregateGroup> groups, GroupAggregateStep step,
        CancellationToken ct, Func<CancellationToken, Task<bool>> isCancelled)
    {
        List<PipelineRow> resultRows = [];
        long outputRecord = 0;
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (++outputRecord % BatchSize == 0 && await isCancelled(ct))
                throw new OperationCanceledException("Run cancelled.", ct);
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < step.GroupBy.Length; i++) values[step.GroupBy[i]] = group.Keys[i];
            for (var i = 0; i < step.Aggregations.Length; i++)
            {
                var aggregate = step.Aggregations[i];
                var value = aggregate.Operation == AggregateOperation.Count ? group.Rows : group.Values[i];
                values[aggregate.Target.Name] = ConvertValue(ValueConversion.Format(value), aggregate.Target, null, outputRecord, step.Id);
            }
            resultRows.Add(new(values, outputRecord, GroupKey:
                string.Join("|", group.Keys.Select(value => ValueConversion.Format(value) ?? ""))));
        }
        return resultRows;
    }

    private static object Add(object? current, object value) => value switch
    {
        long number => checked((long)(current ?? 0L) + number),
        decimal number => checked((decimal)(current ?? 0m) + number),
        double number => (double)(current ?? 0d) + number,
        _ => throw new InvalidOperationException("Unsupported Sum type.")
    };

    private static int Compare(object left, object right) => (left, right) switch
    {
        (string a, string b) => StringComparer.Ordinal.Compare(a, b),
        (IComparable a, _) => a.CompareTo(right),
        _ => throw new InvalidOperationException("Unsupported Min/Max type.")
    };

    internal static object? ConvertValue(string? text, Column column, string? format, long row, string blockId)
    {
        try { return ValueConversion.Convert(text, column, format); }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new PipelineDataException($"Record {row}, column '{column.Name}' cannot be converted to {column.Type}; check nullability, format, precision and scale.", blockId);
        }
    }
}
