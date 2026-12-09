using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Infrastructure.Files;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
public sealed class MongoDatabaseProviderTests
{
    [TestMethod]
    [DataRow("[{\"$out\":\"other\"}]", DisplayName = "Reject output stage")]
    [DataRow("[{\"$merge\":\"other\"}]", DisplayName = "Reject merge stage")]
    [DataRow("[{\"$changeStream\":{}}]", DisplayName = "Reject change stream")]
    [DataRow("[{\"$match\":{},\"$limit\":1}]", DisplayName = "Reject multiple operators in one stage")]
    public void ParsePipeline_WhenStageCanWriteOrIsMalformed_ThenRejectsIt(string query)
    {
        var error = Should.Throw<PipelineDataException>(() => MongoDatabaseProvider.ParsePipeline(query));

        error.Message.ShouldContain("cannot contain write or change-stream stages");
    }

    [TestMethod]
    public void ParsePipeline_WhenStagesAreReadOnly_ThenPreservesBothStages()
    {
        var pipeline = MongoDatabaseProvider.ParsePipeline("[{\"$match\":{\"active\":true}},{\"$limit\":5}]");

        pipeline.Stages.Count().ShouldBe(2);
    }
}
