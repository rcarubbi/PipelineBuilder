namespace PipelineBuilder.Domain.Pipelines;

public abstract record ReadCriteria
{
    [Flags]
    internal enum Events { Row = 1, EndOfInput = 2, ManualStop = 4 }

    internal abstract Events EventKinds { get; }
    public static ReadCriteria EndOfInput { get; } = new EndOfInputCriterion();
    public static ReadCriteria ManualStop { get; } = new ManualStopCriterion();
    public static ReadCriteria Match(IRowPredicate row) => new RowCriterion(row);
    public static ReadCriteria And(ReadCriteria left, ReadCriteria right) => new BinaryCriterion(left, right, LogicalOperator.And);
    public static ReadCriteria Or(ReadCriteria left, ReadCriteria right) => new BinaryCriterion(left, right, LogicalOperator.Or);
    public static ReadCriteria Not(ReadCriteria child) => new NegatedCriterion(child);

    public bool IncludesManualStop => EventKinds.HasFlag(Events.ManualStop);
    public bool IsContinuous => IncludesManualStop && !EventKinds.HasFlag(Events.EndOfInput);

    public abstract bool Stops(IReadOnlyDictionary<string, object?> row, Column[] schema, bool stopRequested);

    public void Validate(Column[] schema, List<PipelineIssue> issues, string blockId, int depth)
    {
        if (depth >= 12) issues.Add(new(blockId, "Read criteria cannot exceed 12 levels."));
        else ValidateNode(schema, issues, blockId, depth);
    }

    protected virtual void ValidateNode(Column[] schema, List<PipelineIssue> issues, string blockId, int depth) { }

    private sealed record RowCriterion(IRowPredicate Predicate) : ReadCriteria
    {
        internal override Events EventKinds => Events.Row;
        public override bool Stops(IReadOnlyDictionary<string, object?> row, Column[] schema, bool stopRequested) => Predicate.Evaluate(row, schema);
        protected override void ValidateNode(Column[] schema, List<PipelineIssue> issues, string blockId, int depth) =>
            Predicate.Validate(schema, issues, blockId, depth);
    }

    private sealed record EndOfInputCriterion : ReadCriteria
    {
        internal override Events EventKinds => Events.EndOfInput;
        public override bool Stops(IReadOnlyDictionary<string, object?> row, Column[] schema, bool stopRequested) => false;
    }

    private sealed record ManualStopCriterion : ReadCriteria
    {
        internal override Events EventKinds => Events.ManualStop;
        public override bool Stops(IReadOnlyDictionary<string, object?> row, Column[] schema, bool stopRequested) => stopRequested;
    }

    private sealed record BinaryCriterion(ReadCriteria Left, ReadCriteria Right, LogicalOperator Operator) : ReadCriteria
    {
        internal override Events EventKinds { get; } = Left.EventKinds | Right.EventKinds;
        public override bool Stops(IReadOnlyDictionary<string, object?> row, Column[] schema, bool stopRequested) =>
            Operator == LogicalOperator.And
                ? Left.Stops(row, schema, stopRequested) && Right.Stops(row, schema, stopRequested)
                : Left.Stops(row, schema, stopRequested) || Right.Stops(row, schema, stopRequested);

        protected override void ValidateNode(Column[] schema, List<PipelineIssue> issues, string blockId, int depth)
        {
            Left.Validate(schema, issues, blockId, depth + 1);
            Right.Validate(schema, issues, blockId, depth + 1);
            if (Operator == LogicalOperator.And && EventKinds is not (Events.Row or Events.EndOfInput or Events.ManualStop))
                issues.Add(new(blockId, "AND Read criteria must combine conditions from the same event type."));
        }
    }

    private sealed record NegatedCriterion(ReadCriteria Child) : ReadCriteria
    {
        internal override Events EventKinds { get; } = Child.EventKinds;
        public override bool Stops(IReadOnlyDictionary<string, object?> row, Column[] schema, bool stopRequested) => !Child.Stops(row, schema, stopRequested);

        protected override void ValidateNode(Column[] schema, List<PipelineIssue> issues, string blockId, int depth)
        {
            Child.Validate(schema, issues, blockId, depth + 1);
            if (EventKinds != Events.Row) issues.Add(new(blockId, "NOT Read criteria can only negate row conditions."));
        }
    }
}
