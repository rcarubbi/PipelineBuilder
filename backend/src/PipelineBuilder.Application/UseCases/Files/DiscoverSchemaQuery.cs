using ErrorOr;
using FluentValidation;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.UseCases.Files;

public sealed record DiscoverSchemaInput(string Path, string Delimiter, bool HasHeader, string Format = "csv", string? Sheet = null,
    ApiDiscoveryRecord? Api = null, PostgresDiscoveryRecord? Postgres = null, Guid? PipelineId = null, string? Environment = null,
    SqlServerDiscoveryRecord? SqlServer = null, SqliteDiscoveryRecord? Sqlite = null,
    OracleDiscoveryRecord? Oracle = null, MongoDiscoveryRecord? Mongo = null) : IInput;
public sealed record DiscoverSchemaOutput(ColumnRecord[] Schema, int SampleLimit, string[]? DataPaths = null);
public sealed class DiscoverSchemaQuery(IPipelineFiles files, IDesignerQueries queries, IPipelineSecretRepository secrets)
    : IUseCase<DiscoverSchemaInput, DiscoverSchemaOutput>
{
    public async Task<ErrorOr<DiscoverSchemaOutput>> Handle(DiscoverSchemaInput input, CancellationToken ct)
    {
        try
        {
            ColumnRecord[] schema;
            string[]? dataPaths = null;
            var sampleLimit = 100;
            switch (input.Format)
            {
                case "csv": schema = await files.Discover(input.Path, input.Delimiter, input.HasHeader, ct); break;
                case "parquet": schema = await files.DiscoverParquet(input.Path, ct); break;
                case "excel" when !string.IsNullOrWhiteSpace(input.Sheet): schema = await files.DiscoverExcel(input.Path, input.Sheet, input.HasHeader, ct); break;
                case "api" when input.Api is not null:
                    var apiSecrets = await GetSecrets(PipelineSecretReferences.InProvider(input.Api), input, ct);
                    var api = await files.DiscoverApi(input.Api.MapToDomain(), apiSecrets, ct);
                    schema = api.Schema; dataPaths = api.DataPaths; break;
                case "postgres" when input.Postgres is not null:
                    var postgresSecrets = await GetSecrets(PipelineSecretReferences.InProvider(input.Postgres), input, ct);
                    schema = await files.DiscoverPostgres(input.Postgres.MapToDomain(), postgresSecrets, ct);
                    break;
                case "sqlserver" when input.SqlServer is not null:
                    var sqlServerSecrets = await GetSecrets(PipelineSecretReferences.InProvider(input.SqlServer), input, ct);
                    schema = await files.DiscoverSqlServer(input.SqlServer.MapToDomain(), sqlServerSecrets, ct);
                    break;
                case "sqlite" when input.Sqlite is not null:
                    schema = await files.DiscoverSqlite(input.Sqlite.MapToDomain(), ct);
                    break;
                case "oracle" when input.Oracle is not null:
                    var oracleSecrets = await GetSecrets(PipelineSecretReferences.InProvider(input.Oracle), input, ct);
                    schema = await files.DiscoverOracle(input.Oracle.MapToDomain(), oracleSecrets, ct);
                    break;
                case "mongodb" when input.Mongo is not null:
                    var mongoSecrets = await GetSecrets(PipelineSecretReferences.InProvider(input.Mongo), input, ct);
                    schema = await files.DiscoverMongo(input.Mongo.MapToDomain(), mongoSecrets, ct);
                    break;
                default: throw new PipelineDataException("Choose a supported provider and provide any required settings.");
            }
            return new DiscoverSchemaOutput(schema, sampleLimit, dataPaths);
        }
        catch (PipelineDataException ex) { return Error.Validation(ConfigurationErrorCodes.CsvDiscovery, ex.Message); }
    }

    private async Task<Dictionary<string, string>> GetSecrets(IEnumerable<PipelineSecretReference> references,
        DiscoverSchemaInput input, CancellationToken ct)
    {
        var required = references.ToArray();
        if (required.Length == 0) return new(StringComparer.Ordinal);
        if (input.PipelineId is null || string.IsNullOrWhiteSpace(input.Environment))
            throw new PipelineDataException("Save the pipeline and configure its secrets before discovering this provider's schema.", required[0].BlockId);
        var pipeline = await queries.GetPipeline(input.PipelineId.Value, ct);
        if (pipeline is null || !pipeline.Document.Environments.ContainsKey(input.Environment))
            throw new PipelineDataException("Select an existing pipeline environment before discovering this provider's schema.", required[0].BlockId);

        var values = await secrets.GetValues(input.PipelineId.Value, input.Environment,
            required.Select(reference => reference.Name).Distinct(StringComparer.Ordinal).ToArray(), ct);
        var missing = required.Where(reference => !values.ContainsKey(reference.Name)).ToArray();
        if (missing.Length > 0)
            throw new PipelineDataException(
                $"Missing pipeline secrets for environment '{input.Environment}': {string.Join(", ", missing.Select(item => item.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}.",
                missing[0].BlockId);
        return values;
    }
}
public sealed class DiscoverSchemaValidator : AbstractValidator<DiscoverSchemaInput>
{
    public DiscoverSchemaValidator()
    {
        RuleFor(x => x.Path).MaximumLength(4096).NotEmpty().When(x => x.Format is not ("api" or "postgres" or "sqlserver" or "sqlite" or "oracle" or "mongodb"));
        RuleFor(x => x.Format).Must(format => format is "csv" or "parquet" or "excel" or "api" or "postgres" or "sqlserver" or "sqlite" or "oracle" or "mongodb");
        RuleFor(x => x.Sheet).MaximumLength(128);
        RuleFor(x => x.Environment).MaximumLength(128);
        RuleFor(x => x.Api).NotNull().Must(ValidApiSecrets).When(x => x.Format == "api")
            .WithMessage("API credentials must use ${secret.NAME} references.");
        RuleFor(x => x).Must(input => input.PipelineId.HasValue == !string.IsNullOrWhiteSpace(input.Environment))
            .WithMessage("Pipeline ID and environment must be provided together.");
        RuleFor(x => x.Delimiter).NotNull().Length(1).Must(d => d is not "\r" and not "\n" and not "\"").When(x => x.Format == "csv");
        When(x => x.Format == "postgres", () => RuleFor(x => x.Postgres).NotNull().Must(ValidPostgres));
        When(x => x.Format == "sqlserver", () => RuleFor(x => x.SqlServer).NotNull().Must(ValidSqlServer));
        When(x => x.Format == "sqlite", () => RuleFor(x => x.Sqlite).NotNull().Must(ValidSqlite));
        When(x => x.Format == "oracle", () => RuleFor(x => x.Oracle).NotNull().Must(ValidOracle));
        When(x => x.Format == "mongodb", () => RuleFor(x => x.Mongo).NotNull().Must(ValidMongo));
    }

    private static bool ValidPostgres(PostgresDiscoveryRecord? postgres) => postgres is not null &&
        !string.IsNullOrWhiteSpace(postgres.Host) && int.TryParse(postgres.Port, out var port) && port is >= 1 and <= 65535 &&
        !string.IsNullOrWhiteSpace(postgres.Database) && !string.IsNullOrWhiteSpace(postgres.Username) &&
        postgres.SslMode is "Disable" or "Prefer" or "Require" or "VerifyCA" or "VerifyFull" &&
        !string.IsNullOrWhiteSpace(postgres.Query) && postgres.Query.Length <= 65536 &&
        (string.IsNullOrEmpty(postgres.Password) || IsSecretReference(postgres.Password));

    private static bool ValidSqlServer(SqlServerDiscoveryRecord? provider) => provider is not null &&
        !string.IsNullOrWhiteSpace(provider.Host) && int.TryParse(provider.Port, out var port) && port is >= 1 and <= 65535 &&
        !string.IsNullOrWhiteSpace(provider.Database) && !string.IsNullOrWhiteSpace(provider.Username) &&
        !string.IsNullOrWhiteSpace(provider.Query) && provider.Query.Length <= 65536 &&
        (string.IsNullOrEmpty(provider.Password) || IsSecretReference(provider.Password));

    private static bool ValidSqlite(SqliteDiscoveryRecord? provider) => provider is not null &&
        !string.IsNullOrWhiteSpace(provider.Path) && provider.Path.Length <= 4096 &&
        !Path.IsPathRooted(provider.Path) && !string.IsNullOrWhiteSpace(provider.Query) && provider.Query.Length <= 65536;

    private static bool ValidOracle(OracleDiscoveryRecord? provider) => provider is not null &&
        !string.IsNullOrWhiteSpace(provider.Host) && int.TryParse(provider.Port, out var port) && port is >= 1 and <= 65535 &&
        !string.IsNullOrWhiteSpace(provider.ServiceName) && !string.IsNullOrWhiteSpace(provider.Username) &&
        !string.IsNullOrWhiteSpace(provider.Query) && provider.Query.Length <= 65536 &&
        (string.IsNullOrEmpty(provider.Password) || IsSecretReference(provider.Password));

    private static bool ValidMongo(MongoDiscoveryRecord? provider) => provider is not null &&
        !string.IsNullOrWhiteSpace(provider.ConnectionUri) && provider.ConnectionUri.Length <= 65536 &&
        !string.IsNullOrWhiteSpace(provider.Database) && !string.IsNullOrWhiteSpace(provider.Collection) &&
        !string.IsNullOrWhiteSpace(provider.Query) && provider.Query.Length <= 65536 &&
        (!provider.ConnectionUri.Contains('@') || IsSecretReference(provider.ConnectionUri));

    private static bool ValidApiSecrets(ApiDiscoveryRecord? api)
    {
        if (api is null) return false;
        var credentialsValid = api.Authentication switch
        {
            "basic" => IsSecretReference(api.Password),
            "bearer" => IsSecretReference(api.Token),
            "apiKey" => IsSecretReference(api.ApiKey),
            "oauth2" => IsSecretReference(api.ClientSecret),
            _ => true
        };
        var headersValid = api.Headers is null || api.Headers.All(header =>
            !header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) &&
            !header.Key.Contains("api-key", StringComparison.OrdinalIgnoreCase) || IsSecretReference(header.Value));
        return credentialsValid && headersValid;
    }

    private static bool IsSecretReference(string? value) => PipelineSecretReferences.TryParse(value, out _);
}
