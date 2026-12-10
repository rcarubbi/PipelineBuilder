using System.Reflection;
using System.Text.Json.Serialization;

namespace PipelineBuilder.Application.Contracts;

public static class ContractDiscriminators
{
    public static HashSet<string> Of<T>() => typeof(T).GetCustomAttributes<JsonDerivedTypeAttribute>()
        .Select(attribute => (string)attribute.TypeDiscriminator!).ToHashSet(StringComparer.Ordinal);
}

public static class ProviderTypes
{
    public const string Csv = "csv";
    public const string Excel = "excel";
    public const string Parquet = "parquet";
    public const string Http = "api";
    public const string Sql = "postgres";
    public const string SqlServer = "sqlserver";
    public const string Sqlite = "sqlite";
    public const string Oracle = "oracle";
    public const string Mongo = "mongodb";
    public const string Message = "rabbitmq";
    public const string Kafka = "kafka";
    public const string Plugin = "plugin";
}

public static class StepTypes
{
    public const string Read = "read";
    public const string Write = "write";
    public const string Map = "map";
    public const string Filter = "filter";
    public const string ValidateRows = "validateRows";
    public const string GroupAggregate = "groupAggregate";
    public const string Lookup = "lookup";
    public const string Join = "join";
}

public static class PipelineTriggerTypes
{
    public const string Schedule = "schedule";
    public const string File = "file";
    public const string Pipeline = "pipeline";
    public const string MessageStart = "reactiveStart";
    public const string MessageStop = "reactiveStop";
}

public static class PipelineTriggerValues
{
    public const string AnyEnvironment = "Any";
    public const string Success = "Success";
    public const string Error = "Error";
}

public static class FileChangeTypes
{
    public const string Added = "added";
    public const string Updated = "updated";
}

public static class PredicateKinds
{
    public const string Comparison = "compare";
    public const string Null = "null";
    public const string Logical = "logical";
}

public static class ReadCriteriaKinds
{
    public const string Row = "row";
    public const string EndOfInput = "endOfInput";
    public const string ManualStop = "manualStop";
    public const string Logical = "logical";
}

public static class PredicateOperators
{
    public const string Equal = "equal";
    public const string NotEqual = "notEqual";
    public const string Greater = "greater";
    public const string GreaterOrEqual = "greaterOrEqual";
    public const string Less = "less";
    public const string LessOrEqual = "lessOrEqual";
    public const string And = "and";
    public const string Or = "or";
    public const string Not = "not";
}
