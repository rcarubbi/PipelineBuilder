using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.TestSupport;

internal static class TestSteps
{
    private static string ProviderId(string id) => id + "-provider";

    public static ReadRecord CsvIn(string Id, string Path, ColumnRecord[] Schema, string Delimiter = ",", bool HasHeader = true,
        TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) =>
        new(Id, new CsvProviderRecord(ProviderId(Id), Path, Schema, Delimiter, HasHeader, PathExpression, HasHeaderVariable));

    public static ReadRecord ParquetIn(string Id, string Path, ColumnRecord[] Schema, TextExpressionRecord? PathExpression = null) =>
        new(Id, new ParquetProviderRecord(ProviderId(Id), Path, Schema, PathExpression));

    public static ReadRecord ExcelIn(string Id, string Path, ColumnRecord[] Schema, string Sheet, bool HasHeader = true,
        TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) =>
        new(Id, new ExcelProviderRecord(ProviderId(Id), Path, Schema, Sheet, HasHeader, PathExpression, HasHeaderVariable));

    public static ReadRecord ApiIn(string Id, string Url, ColumnRecord[] Schema, string DataPath = "", string Method = "GET",
        string Format = "auto", string Authentication = "none", string? Username = null, string? Password = null,
        string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
        string? ClientId = null, string? ClientSecret = null, string? Scope = null,
        string? NextPath = null, bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
        string? UseLinkHeaderVariable = null) =>
        new(Id, new ApiProviderRecord(ProviderId(Id), Url, Schema, DataPath, Method, Format, Authentication, Username, Password,
            Token, ApiKeyName, ApiKey, OAuthTokenUrl, ClientId, ClientSecret, Scope, NextPath, UseLinkHeader, Body, Headers,
            UseLinkHeaderVariable));

    public static ReadRecord PostgresIn(string Id, string Host, string Port, string Database, string Username, string Password,
        string SslMode, string Query, ColumnRecord[] Schema) =>
        new(Id, new PostgresProviderRecord(ProviderId(Id), Host, Port, Database, Username, Password, SslMode, Query, Schema));

    public static WriteRecord CsvOut(string Id, string Path, string Delimiter = ",", bool HasHeader = true,
        TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) =>
        new(Id, new CsvProviderRecord(ProviderId(Id), Path, [], Delimiter, HasHeader, PathExpression, HasHeaderVariable));

    public static WriteRecord ParquetOut(string Id, string Path, TextExpressionRecord? PathExpression = null) =>
        new(Id, new ParquetProviderRecord(ProviderId(Id), Path, null, PathExpression));

    public static WriteRecord ExcelOut(string Id, string Path, string Sheet, bool HasHeader = true,
        TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) =>
        new(Id, new ExcelProviderRecord(ProviderId(Id), Path, null, Sheet, HasHeader, PathExpression, HasHeaderVariable));

    public static LookupRecord Lookup(string Id, string Path, ColumnRecord[] Schema, string Key, string LookupKey,
        MappingRecord[] Columns, string OnMissing = "Fail", string Delimiter = ",", TextExpressionRecord? PathExpression = null) =>
        new(Id, new CsvProviderRecord(ProviderId(Id), Path, Schema, Delimiter, true, PathExpression), Key, LookupKey, Columns, OnMissing);

    public static JoinRecord Join(string Id, string Path, string Format, ColumnRecord[] RightSchema, JoinKeyRecord[] Keys,
        JoinColumnRecord[] Columns, string JoinType = "Left", string Delimiter = ",", bool HasHeader = true,
        TextExpressionRecord? PathExpression = null) =>
        new(Id, Format == "parquet"
            ? new ParquetProviderRecord(ProviderId(Id), Path, RightSchema, PathExpression)
            : new CsvProviderRecord(ProviderId(Id), Path, RightSchema, Delimiter, HasHeader, PathExpression), Keys, Columns, JoinType);
    public static T Provider<T>(this StepRecord step) where T : DataProviderRecord => (T)step.ConnectedProvider!;
}
