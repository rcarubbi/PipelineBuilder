using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Validation;
using Shouldly;

namespace PipelineBuilder.Application.Tests.Validation;

[TestClass]
public sealed class PipelineTriggerValidationTests
{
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

        var result = PipelineTriggerValidation.Normalize(Document(new RabbitMqStartTriggerRecord("start", provider, ["dev"])));

        result.IsError.ShouldBeFalse();
    }
}
