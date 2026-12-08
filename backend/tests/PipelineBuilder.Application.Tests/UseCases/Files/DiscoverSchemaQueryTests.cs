using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Files;
using PipelineBuilder.Domain.Pipelines;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Files;

[TestClass]
public sealed class DiscoverSchemaQueryTests
{
    private readonly Mock<IPipelineFiles> _files = new();
    private readonly Mock<IDesignerQueries> _queries = new();
    private readonly Mock<IPipelineSecretRepository> _secrets = new();
    private DiscoverSchemaQuery _sut = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;
    private readonly Guid _pipelineId = Guid.NewGuid();

    public DiscoverSchemaQueryTests() => CreateSut();
    private void CreateSut()
    {
        _files.Reset(); _queries.Reset(); _secrets.Reset();
        var document = new DocumentRecord("Test", new(1, []), System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(),
            new() { ["test"] = new() });
        _queries.Setup(queries => queries.GetPipeline(_pipelineId, _ct)).ReturnsAsync(new SavedPipelineRecord(_pipelineId, 1, document));
        _secrets.Setup(repository => repository.GetValues(_pipelineId, "test", It.IsAny<IReadOnlyCollection<string>>(), _ct))
            .ReturnsAsync(new Dictionary<string, string>(StringComparer.Ordinal) { ["PG_PASSWORD"] = "password" });
        _sut = new(_files.Object, _queries.Object, _secrets.Object);
    }

    [TestMethod]
    public async Task Handle_When_PostgresSelected_Then_UsesExternalQueryAndReturnsSchema()
    {
        var input = new PostgresDiscoveryRecord("postgres", "db.example", "5432", "customers", "reader", "${secret.PG_PASSWORD}",
            "Require", "SELECT id FROM customers", []);
        var schema = new[] { new ColumnRecord("id", ColumnTypeRecord.Int64) };
        _files.Setup(files => files.DiscoverPostgres(It.Is<SqlDataProvider>(step => step.Host == input.Host && step.Query == input.Query),
                It.Is<IReadOnlyDictionary<string, string>>(values => values["PG_PASSWORD"] == "password"), _ct))
            .ReturnsAsync(schema);

        var result = await _sut.Handle(new("", ",", true, "postgres", Postgres: input, PipelineId: _pipelineId, Environment: "test"), _ct);

        result.IsError.ShouldBeFalse();
        result.Value.Schema.ShouldBe(schema);
        result.Value.SampleLimit.ShouldBe(100);
        _files.Verify(files => files.DiscoverPostgres(It.IsAny<SqlDataProvider>(), It.IsAny<IReadOnlyDictionary<string, string>>(), _ct), Times.Once);
    }

    [TestMethod]
    [DataRow("password")]
    [DataRow("${env.PG_PASSWORD}")]
    public async Task ValidateAsync_When_PostgresPasswordIsNotSecretReference_Then_RejectsRequest(string password)
    {
        var postgres = new PostgresDiscoveryRecord("postgres", "db.example", "5432", "customers", "reader", password,
            "Require", "SELECT id FROM customers", []);

        var result = await new DiscoverSchemaValidator().ValidateAsync(new DiscoverSchemaInput("", ",", true, "postgres", Postgres: postgres), _ct);

        result.IsValid.ShouldBeFalse();
    }

    [TestMethod]
    public async Task ValidateAsync_When_APIAuthenticationValueIsLiteral_Then_RejectsRequest()
    {
        var api = new ApiDiscoveryRecord("api", "https://example.test/items", [], Authentication: "bearer", Token: "literal-token");

        var result = await new DiscoverSchemaValidator().ValidateAsync(new DiscoverSchemaInput("", ",", true, "api", Api: api), _ct);

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(error => error.ErrorMessage.Contains("API credentials must use ${secret.NAME}"));
    }
}
