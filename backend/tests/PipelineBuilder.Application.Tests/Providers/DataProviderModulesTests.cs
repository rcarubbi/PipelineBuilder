using System.Reflection;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Application.Validation;
using Shouldly;

namespace PipelineBuilder.Application.Tests.Providers;

[TestClass]
public sealed class DataProviderModulesTests
{
    private const string Unresolved = "${env.X}";
    private readonly TextResolver _resolver = new("dev", new Dictionary<string, string> { ["X"] = "value" });

    [TestMethod]
    public void All_When_ProviderKindsAreDeclaredOnTheContract_Then_EachHasOneModule()
    {
        var kinds = ContractDiscriminators.Of<DataProviderRecord>();

        DataProviderModules.All.Select(module => module.Kind).ShouldBe(kinds, ignoreOrder: true);
        DataProviderModules.All.Select(module => module.RecordType).Distinct().Count().ShouldBe(kinds.Count);
        foreach (var module in DataProviderModules.All) CreateRecord(module.RecordType).Kind.ShouldBe(module.Kind);
    }

    [TestMethod]
    public void Resolve_When_AnyProviderTextUsesEnvironmentVariable_Then_NoUnresolvedReferenceRemains()
    {
        foreach (var module in DataProviderModules.All)
        {
            var resolved = DataProviderModules.Resolve(CreateRecord(module.RecordType), _resolver);

            var json = JsonSerializer.Serialize(resolved);
            json.ShouldNotContain(Unresolved, customMessage: module.Kind);
            json.ShouldContain("value", customMessage: module.Kind);
        }
    }

    [TestMethod]
    public void IsValidSource_When_SqlServerPortUsesEnvironmentVariable_Then_AcceptsUnresolvedPort()
    {
        var provider = new SqlServerProviderRecord("id", "sqlserver", "${env.SQLSERVER_PORT}", "sales_demo", "reader",
            "${secret.PASSWORD}", "SELECT id FROM customers", [new("id", ColumnTypeRecord.Int64)]);
        var destination = provider with { Query = "", Schema = [], TargetSchema = "dbo", TargetTable = "customers" };

        DataProviderModules.Find(provider)!.IsValidSource(provider).ShouldBeTrue();
        DataProviderModules.Find(destination)!.IsValidDestination(destination).ShouldBeTrue();
    }

    [TestMethod]
    public void Validate_When_OracleReadUsesEnvironmentPort_Then_AcceptsTheRead()
    {
        var provider = new OracleProviderRecord("oracle-provider", "${env.ORACLE_HOST}", "${env.ORACLE_PORT}",
            "${env.ORACLE_SERVICE}", "pipeline_demo", "${secret.ORACLE_PASSWORD}",
            "SELECT ORDER_ID, REGION, ORDER_TOTAL FROM DEMO_ORDERS ORDER BY ORDER_ID",
            [new("ORDER_ID", ColumnTypeRecord.Int64), new("REGION", ColumnTypeRecord.String),
                new("ORDER_TOTAL", ColumnTypeRecord.Decimal, false, 12, 2)], DisableTls: true);
        var definition = new DefinitionRecord(1, [
            new ReadRecord("oracle-read", provider, new EndOfInputReadCriteriaRecord()),
            new WriteRecord("csv-write", new CsvProviderRecord("csv-provider", "${env.OUTPUT_FILE}", [])),
        ]);

        new DefinitionValidator().Validate(definition).IsValid.ShouldBeTrue();
    }

    [TestMethod]
    public void ResolvePath_When_ExpressionContainsEnvironmentReference_Then_ResolvesTheReference()
    {
        var resolver = new TextResolver("development", new Dictionary<string, string> { ["OUTPUT_FILE"] = "sqlite_demo_orders.csv" });

        resolver.Path("expression", new TextLiteralRecord("output-path", "${env.OUTPUT_FILE}")).ShouldBe("sqlite_demo_orders.csv");
    }

    [TestMethod]
    public void Resolve_When_EnvironmentVariableIsMissing_Then_Throws()
    {
        var provider = new RabbitMqProviderRecord("id", "${env.MISSING}", "5672", "user", "", "/", "q", "e", "k", []);

        var act = () => DataProviderModules.Resolve(provider, _resolver);

        act.ShouldThrow<PipelineDataException>().Message.ShouldBe("Missing environment variable 'MISSING'.");
    }

    [TestMethod]
    public void Resolve_When_PasswordIsSecretReference_Then_KeepsItForTheServer()
    {
        var provider = new RabbitMqProviderRecord("id", "${env.X}", "5672", "user", "${secret.PASSWORD}", "/", "q", "e", "k", []);

        var resolved = (RabbitMqProviderRecord)DataProviderModules.Resolve(provider, _resolver);

        resolved.Host.ShouldBe("value");
        resolved.Password.ShouldBe("${secret.PASSWORD}");
    }

    private static DataProviderRecord CreateRecord(Type type)
    {
        var constructor = type.GetConstructors().Single();
        var arguments = constructor.GetParameters().Select(parameter => parameter.Name == "Id" ? "id" : ArgumentFor(parameter)).ToArray();
        return (DataProviderRecord)constructor.Invoke(arguments);
    }

    private static object? ArgumentFor(ParameterInfo parameter) => parameter.Name!.EndsWith("Variable", StringComparison.Ordinal) ? null : parameter.ParameterType switch
    {
        var type when type == typeof(string) => Unresolved,
        var type when type == typeof(string[]) => new[] { Unresolved },
        var type when type == typeof(ColumnRecord[]) => new[] { new ColumnRecord(Unresolved, ColumnTypeRecord.String) },
        var type when type == typeof(Dictionary<string, string>) => new Dictionary<string, string> { [Unresolved] = Unresolved },
        _ => parameter.HasDefaultValue ? parameter.DefaultValue : null
    };
}
