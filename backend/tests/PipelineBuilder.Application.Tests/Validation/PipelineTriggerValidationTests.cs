using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Validation;
using Shouldly;

namespace PipelineBuilder.Application.Tests.Validation;

[TestClass]
public sealed class PipelineTriggerValidationTests
{
    [TestMethod]
    [DataRow("SaslPlaintext")]
    [DataRow("SaslSsl")]
    public void Normalize_When_KafkaSaslCredentialsMissingOrLiteral_Then_RejectsStartAndStop(string protocol)
    {
        var valid = new KafkaProviderRecord("k", "broker:9092", "control", "", [],
            SecurityProtocol: protocol, Username: "user", Password: "${secret.KAFKA_PASSWORD}");
        foreach (var provider in new[] { valid with { Username = "" }, valid with { Password = "" },
                     valid with { Password = "literal" } })
        {
            PipelineTriggerValidation.Normalize(Document(new ReactiveStartTriggerRecord("start", provider, ["dev"]))).IsError.ShouldBeTrue();
            PipelineTriggerValidation.Normalize(Document(new ReactiveStopTriggerRecord("stop", provider, ["dev"]))).IsError.ShouldBeTrue();
        }
    }

    [TestMethod]
    [DataRow("Plain")]
    [DataRow("ScramSha256")]
    [DataRow("ScramSha512")]
    public void Normalize_When_KafkaSaslCredentialsAndMechanismValid_Then_AcceptsStartAndStop(string mechanism)
    {
        var provider = new KafkaProviderRecord("k", "broker:9092", "control", "", [],
            SecurityProtocol: "SaslSsl", SaslMechanism: mechanism, Username: "user", Password: "${secret.KAFKA_PASSWORD}");
        PipelineTriggerValidation.Normalize(Document(new ReactiveStartTriggerRecord("start", provider, ["dev"]),
            new ReactiveStopTriggerRecord("stop", provider, ["test"]))).IsError.ShouldBeFalse();
    }

    [TestMethod]
    public void Normalize_When_KafkaMechanismUnsupported_Then_RejectsOnlyForSasl()
    {
        var provider = new KafkaProviderRecord("k", "broker:9092", "control", "", [],
            SecurityProtocol: "SaslSsl", SaslMechanism: "unsupported", Username: "user", Password: "${secret.PASSWORD}");
        PipelineTriggerValidation.Normalize(Document(new ReactiveStartTriggerRecord("start", provider, ["dev"]))).IsError.ShouldBeTrue();
        PipelineTriggerValidation.Normalize(Document(new ReactiveStopTriggerRecord("stop", provider, ["dev"]))).IsError.ShouldBeTrue();
        PipelineTriggerValidation.Normalize(Document(new ReactiveStartTriggerRecord("start",
            provider with { SecurityProtocol = "Plaintext", Username = "", Password = "" }, ["dev"]))).IsError.ShouldBeFalse();
    }

    [TestMethod]
    public void Normalize_When_UnsupportedProviderUsedAsReactiveTrigger_Then_Rejects()
    {
        var provider = new CsvProviderRecord("csv", "input.csv", []);
        PipelineTriggerValidation.Normalize(Document(new ReactiveStartTriggerRecord("start", provider, ["dev"]))).IsError.ShouldBeTrue();
        PipelineTriggerValidation.Normalize(Document(new ReactiveStopTriggerRecord("stop", provider, ["dev"]))).IsError.ShouldBeTrue();
    }

    [TestMethod]
    public void Normalize_When_KafkaSecurityUsesEnvironmentVariables_Then_ValidatesResolvedCredentials()
    {
        var provider = new KafkaProviderRecord("k", "broker:9092", "control", "", [],
            SecurityProtocol: "${env.PROTOCOL}", SaslMechanism: "${env.MECHANISM}",
            Username: "${env.USER}", Password: "${env.PASSWORD}");
        var document = Document(new ReactiveStartTriggerRecord("start", provider, ["dev"]));
        document.Environments["dev"] = new()
        {
            ["PROTOCOL"] = "SaslSsl", ["MECHANISM"] = "Plain", ["USER"] = "alice", ["PASSWORD"] = "${secret.PASSWORD}"
        };
        PipelineTriggerValidation.Normalize(document).IsError.ShouldBeFalse();
        document.Environments["dev"]["PASSWORD"] = "literal";
        PipelineTriggerValidation.Normalize(document).IsError.ShouldBeTrue();
        document.Environments["dev"]["PASSWORD"] = "${secret.PASSWORD}";
        document.Environments["dev"]["USER"] = "";
        PipelineTriggerValidation.Normalize(document).IsError.ShouldBeTrue();
        document.Environments["dev"]["USER"] = "alice";
        document.Environments["dev"]["MECHANISM"] = "unknown";
        PipelineTriggerValidation.Normalize(document).IsError.ShouldBeTrue();
    }
    [TestMethod]
    public void Normalize_When_KafkaTriggersAreConfigured_Then_AcceptsBoth()
    {
        var provider = new KafkaProviderRecord("k", "broker:9092", "control", "", []);
        var result = PipelineTriggerValidation.Normalize(Document(
            new ReactiveStartTriggerRecord("start", provider, ["dev"]),
            new ReactiveStopTriggerRecord("stop", provider with { InitialOffset = "Earliest" }, ["test"])));
        result.IsError.ShouldBeFalse();
    }

    [TestMethod]
    public void Normalize_When_KafkaTopicOrOffsetInvalid_Then_Rejects()
    {
        var provider = new KafkaProviderRecord("k", "broker:9092", "", "", []);
        PipelineTriggerValidation.Normalize(Document(new ReactiveStartTriggerRecord("start", provider, ["dev"]))).IsError.ShouldBeTrue();
        PipelineTriggerValidation.Normalize(Document(new ReactiveStopTriggerRecord("stop", provider with { Topic = "control", InitialOffset = "invalid" }, ["dev"]))).IsError.ShouldBeTrue();
    }

    [TestMethod]
    public void KafkaStarted_When_OffsetChanges_Then_ProducesDistinctBrokerTrigger()
    {
        var first = RunTriggers.KafkaStarted("start", "control", 1, 42);
        RunTriggers.KindOf(first).ShouldBe(RunTriggerKind.MessageBroker);
        first.ShouldNotBe(RunTriggers.KafkaStarted("start", "control", 1, 43));
    }
    private static DocumentRecord Document() => DocumentWith(null);
    private static DocumentRecord Document(params PipelineTriggerRecord[] triggers) => DocumentWith(triggers);
    private static DocumentRecord DocumentWith(PipelineTriggerRecord[]? triggers) => new(
        "Orders", new DefinitionRecord(1, []), JsonDocument.Parse("{}").RootElement,
        new Dictionary<string, Dictionary<string, string>> { ["dev"] = [], ["test"] = [] }, triggers);

    [TestMethod]
    public void Normalize_When_TriggersAbsent_Then_AllowsManualRunWithoutTrigger()
    {
        var result = PipelineTriggerValidation.Normalize(Document());

        result.IsError.ShouldBeFalse();
        result.Value.ShouldBeEmpty();
    }

    [TestMethod]
    public void Normalize_When_ManualRunHasNoTrigger_Then_AllowsEmptyTriggerList()
    {
        PipelineTriggerValidation.Normalize(Document()).IsError.ShouldBeFalse();
    }

    [TestMethod]
    public void Normalize_When_TriggerIdsDuplicate_Then_Rejects()
    {
        var result = PipelineTriggerValidation.Normalize(Document(
            new FileTriggerRecord("same", "orders.csv", "added", ["dev"]), new FileTriggerRecord("same", "invoices.csv", "added", ["dev"])));

        result.IsError.ShouldBeTrue();
    }

    [TestMethod]
    public void Normalize_When_FileWatchPathAndChangeDuplicate_Then_Rejects()
    {
        var result = PipelineTriggerValidation.Normalize(Document(
            new FileTriggerRecord("first", "incoming/orders.csv", "added", ["dev"]),
            new FileTriggerRecord("second", @"INCOMING\ORDERS.CSV", "added", ["test"])));

        result.IsError.ShouldBeTrue();
        result.FirstError.Description.ShouldContain("duplicated");
    }

    [TestMethod]
    public void Normalize_When_FileWatchChangesDiffer_Then_AllowsBoth()
    {
        var result = PipelineTriggerValidation.Normalize(Document(
            new FileTriggerRecord("added", "incoming/orders.csv", "added", ["dev"]),
            new FileTriggerRecord("updated", "incoming/orders.csv", "updated", ["test"])));

        result.IsError.ShouldBeFalse();
        result.Value.Length.ShouldBe(2);
    }

    [TestMethod]
    public void Normalize_When_FilePathIsAValueExpression_Then_AcceptsItForEachConfiguredEnvironment()
    {
        var result = PipelineTriggerValidation.Normalize(Document(
            new FileTriggerRecord("expression-path", "", "added", ["dev", "test"],
                new TextEnvironmentRecord("path-expression", new TextLiteralRecord("path-name", "INPUT_PATH")))));

        result.IsError.ShouldBeFalse();
        var trigger = result.Value.OfType<FileTriggerRecord>().Single();
        trigger.PathExpression.ShouldBe(new TextEnvironmentRecord("path-expression", new TextLiteralRecord("path-name", "INPUT_PATH")));
        trigger.Environments.ShouldBe(["dev", "test"]);
    }

    [TestMethod]
    public void Normalize_When_EnvironmentIsUnknownOrRepeated_Then_Rejects()
    {
        PipelineTriggerValidation.Normalize(Document(
            new FileTriggerRecord("f", "orders.csv", "added", ["missing"]))).IsError.ShouldBeTrue();
        PipelineTriggerValidation.Normalize(Document(
            new FileTriggerRecord("f", "orders.csv", "added", ["dev", "dev"]))).IsError.ShouldBeTrue();
    }

    [TestMethod]
    public void Normalize_When_TriggerConfigurationIsValid_Then_PreservesAllTriggerKinds()
    {
        var result = PipelineTriggerValidation.Normalize(Document(
            new ScheduleTriggerRecord("s", "nightly", ["dev"]),
            new FileTriggerRecord("f", "incoming/orders.csv", "updated", ["test"]),
            new PipelineCompletionTriggerRecord("c", Guid.NewGuid().ToString(), "Any", "Success", ["dev"])));

        result.IsError.ShouldBeFalse();
        result.Value.Length.ShouldBe(3);
    }

    [TestMethod]
    public void Normalize_When_TriggerKindOrRequiredSettingsInvalid_Then_Rejects()
    {
        PipelineTriggerValidation.Normalize(Document(
            new FileTriggerRecord("f", "", "added", ["dev"]))).IsError.ShouldBeTrue();
        PipelineTriggerValidation.Normalize(Document(
            new PipelineCompletionTriggerRecord("c", "not-a-guid", "Any", "Success", ["dev"]))).IsError.ShouldBeTrue();
    }

    [TestMethod]
    public void Normalize_When_MessageProviderPortUsesVariable_Then_AcceptsTrigger()
    {
        var provider = new RabbitMqProviderRecord("provider", "broker", "${RABBIT_PORT}", "pipeline", "${secret.PASSWORD}",
            "/", "control", "", "", []);

        var result = PipelineTriggerValidation.Normalize(Document(new ReactiveStartTriggerRecord("start", provider, ["dev"])));

        result.IsError.ShouldBeFalse();
    }
}
