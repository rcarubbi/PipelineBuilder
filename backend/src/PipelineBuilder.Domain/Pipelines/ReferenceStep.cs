namespace PipelineBuilder.Domain.Pipelines;

public interface IFilePath { string Path { get; } }
public interface IProviderSchema { Column[]? Schema { get; } }

public sealed record ReferenceSource(DataProvider Provider, bool IsInline = false)
{
    public Column[] Schema => (Provider as IProviderSchema)?.Schema ?? [];
}

public abstract record ReferenceStep(string Id, ReferenceSource Reference) : PipelineStep(Id)
{
    public override DataProvider? ConnectedProvider => Reference.IsInline ? null : Reference.Provider;
    public abstract LookupMissingAction MissingMatch { get; }
}

public sealed record LookupStep(string Id, ReferenceSource Reference, string Key, string LookupKey, LookupMapping[] Columns,
    LookupMissingAction OnMissing = LookupMissingAction.Fail) : ReferenceStep(Id, Reference)
{
    public override LookupMissingAction MissingMatch => OnMissing;
}

public sealed record JoinStep(string Id, ReferenceSource Reference, JoinKeyPair[] Keys,
    JoinColumnMapping[] Columns, JoinType Type = JoinType.Left) : ReferenceStep(Id, Reference)
{
    public override LookupMissingAction MissingMatch => Type == JoinType.Inner ? LookupMissingAction.Skip : LookupMissingAction.Keep;
}
