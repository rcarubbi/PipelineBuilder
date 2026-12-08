using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Domain.Tests;

internal static class DomainSteps
{
    public static ReadStep CsvIn(string id, string path, Column[] schema) => new(id, new CsvDataProvider(id + "-provider", path, schema));
    public static ReadStep HttpIn(string id, string url, Column[] schema, string dataPath = "", string method = ProviderSettings.HttpGet,
        string format = ProviderSettings.HttpFormatAuto, string authentication = ProviderSettings.AuthenticationNone, string? username = null,
        string? password = null, string? token = null, string? apiKeyName = null, string? apiKey = null, string? oAuthTokenUrl = null,
        string? clientId = null, string? clientSecret = null, string? scope = null, string? nextPath = null, bool useLinkHeader = false,
        string? body = null, Dictionary<string, string>? headers = null) =>
        new(id, new HttpDataProvider(id + "-provider", url, schema, dataPath, method, format, authentication, username, password, token,
            apiKeyName, apiKey, oAuthTokenUrl, clientId, clientSecret, scope, nextPath, useLinkHeader, body, headers));
    public static ReadStep SqlIn(string id, string host, string port, string database, string username, string password, string sslMode,
        string query, Column[] schema) =>
        new(id, new SqlDataProvider(id + "-provider", host, port, database, username, password, sslMode, query, schema));
    public static WriteStep CsvOut(string id, string path) => new(id, new CsvDataProvider(id + "-provider", path, []));
    public static WriteStep ParquetOut(string id, string path) => new(id, new ParquetDataProvider(id + "-provider", path, null));
}
