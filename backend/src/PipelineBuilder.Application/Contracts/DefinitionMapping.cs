using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.Contracts;

public static class DefinitionMapping
{
    public static Column MapTo(this ColumnRecord column) => new(column.Name, (ColumnType)column.Type, column.Nullable, column.Precision, column.Scale);
    public static ColumnRecord MapTo(this Column column) => new(column.Name, (ColumnTypeRecord)column.Type, column.Nullable, column.Precision, column.Scale);
    public static PipelineDefinition MapTo(this DefinitionRecord definition) => new(1, definition.Steps.Select(MapTo).ToArray());
    public static PipelineStep MapTo(this StepRecord step) => step switch
    {
        ReadRecord read => new ReadStep(read.Id, read.Provider.MapToDomain(),
            read.Criteria is null ? null : read.Criteria.MapTo(), read.MaxRecords,
            read.BatchSize, read.MaxBatchIntervalMilliseconds),
        WriteRecord write => new WriteStep(write.Id, write.Provider.MapToDomain()),
        MapRecord map => new MapStep(map.Id, map.Mappings.Select(m => new ColumnMapping(m.Source, m.Target.MapTo(), m.Format)).ToArray()),
        FilterRecord filter => new FilterStep(filter.Id, filter.Criteria.MapTo()),
        ValidateRowsRecord validate => new ValidateRowsStep(validate.Id, validate.Rules.Select(r => new ValidationRule(r.Name, r.Criteria.MapTo())).ToArray(),
            Enum.Parse<InvalidRowAction>(validate.OnInvalid, true)),
        GroupAggregateRecord aggregate => new GroupAggregateStep(aggregate.Id, aggregate.GroupBy,
            aggregate.Aggregations.Select(a => new AggregateColumn(a.Source, a.Target.MapTo(), Enum.Parse<AggregateOperation>(a.Operation, true))).ToArray(),
            aggregate.MaxGroups, Enum.TryParse<AggregateMode>(aggregate.Mode, true, out var aggregateMode) ? aggregateMode : AggregateMode.WholeRun),
        LookupRecord lookup => new LookupStep(lookup.Id, new(lookup.Provider.MapToDomain()),
            lookup.Key, lookup.LookupKey, (lookup.Columns ?? []).Select(m => new LookupMapping(m.Source, m.Target.MapTo())).ToArray(),
            Enum.Parse<LookupMissingAction>(lookup.OnMissing, true)),
        JoinRecord join => new JoinStep(join.Id, new(join.Provider.MapToDomain()),
            (join.Keys ?? []).Select(key => new JoinKeyPair(key.LeftColumn, key.RightColumn)).ToArray(),
            (join.Columns ?? []).Select(column => new JoinColumnMapping(column.Source, column.Target.MapTo())).ToArray(),
            Enum.Parse<JoinType>(join.JoinType, true)),
        _ => throw new ArgumentException("Unsupported step.")
    };

    public static IRowPredicate MapTo(this PredicateRecord predicate) => predicate switch
    {
        ComparisonRecord compare when compare.ColumnExpression is not null || compare.ValueExpression is not null => new DeferredComparisonPredicate(),
        ComparisonRecord compare => new ComparisonPredicate(compare.Column, Enum.Parse<ComparisonOperator>(compare.Operator, true), compare.Value),
        NullRecord check => new NullPredicate(check.Column, check.IsNull),
        LogicalRecord logical => new LogicalPredicate(Enum.Parse<LogicalOperator>(logical.Operator, true), logical.Children.Select(MapTo).ToArray()),
        _ => throw new ArgumentException("Unsupported expression.")
    };
    public static AnalysisRecord MapTo(this PipelineAnalysis analysis) => new(
        analysis.Issues.Select(i => new IssueRecord(i.BlockId, i.Message)).ToArray(),
        analysis.Schemas.Select(s => new SchemaRecord(s.BlockId, s.Input.Select(MapTo).ToArray(), s.Output.Select(MapTo).ToArray())).ToArray());

    public static ReadCriteria MapTo(this ReadCriteriaRecord criteria) => criteria switch
    {
        RowReadCriteriaRecord row => ReadCriteria.Match(row.Predicate.MapTo()),
        EndOfInputReadCriteriaRecord => ReadCriteria.EndOfInput,
        ManualStopReadCriteriaRecord => ReadCriteria.ManualStop,
        LogicalReadCriteriaRecord { Children: [var left, var right] } logical when IsOperator(logical, PredicateOperators.And) =>
            ReadCriteria.And(left.MapTo(), right.MapTo()),
        LogicalReadCriteriaRecord { Children: [var left, var right] } logical when IsOperator(logical, PredicateOperators.Or) =>
            ReadCriteria.Or(left.MapTo(), right.MapTo()),
        LogicalReadCriteriaRecord { Children: [var child] } logical when IsOperator(logical, PredicateOperators.Not) =>
            ReadCriteria.Not(child.MapTo()),
        _ => throw new PipelineDataException("Unsupported Read criterion or invalid number of conditions.")
    };

    private static bool IsOperator(LogicalReadCriteriaRecord criteria, string expected) =>
        string.Equals(criteria.Operator, expected, StringComparison.OrdinalIgnoreCase);
}

internal sealed class DeferredComparisonPredicate : IRowPredicate
{
    public bool Evaluate(IReadOnlyDictionary<string, object?> row, Column[] schema) =>
        throw new InvalidOperationException("Resolve comparison expressions before execution.");
    public void Validate(Column[] schema, List<PipelineIssue> issues, string blockId, int depth) { }
}
