using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.Providers;

internal static class ProviderPluginSchema
{
    public static Column[] ToDomain(IEnumerable<ProviderPluginColumn> schema) => schema.Select(column =>
        new Column(column.Name, (ColumnType)column.Type, column.Nullable, column.Precision, column.Scale)).ToArray();

    public static ColumnRecord[] ToRecords(IEnumerable<ProviderPluginColumn> schema) => schema.Select(column =>
        new ColumnRecord(column.Name, (ColumnTypeRecord)column.Type, column.Nullable, column.Precision, column.Scale)).ToArray();
}
