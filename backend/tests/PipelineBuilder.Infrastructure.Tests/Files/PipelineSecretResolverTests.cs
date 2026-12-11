using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Infrastructure.Files;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
public sealed class PipelineSecretResolverTests
{
    [TestMethod]
    public void ResolveExpression_WhenSecretPlaceholderIsComposedWithLiteral_ThenSubstitutesAtExecution()
    {
        PipelineSecretResolver.ResolveExpression("prefix:\u0001secret:API_KEY\u0001:suffix",
            new Dictionary<string, string> { ["API_KEY"] = "runtime-value" }, "provider")
            .ShouldBe("prefix:runtime-value:suffix");
    }

    [TestMethod]
    public void Resolve_WhenOnlyProcessEnvironmentContainsAValue_ThenDoesNotFallBack()
    {
        var name = $"PIPELINE_TEST_SECRET_{Guid.NewGuid():N}";
        var previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, "process-only-value");
        try
        {
            var error = Should.Throw<PipelineDataException>(() => PipelineSecretResolver.Resolve(
                $"${{secret.{name}}}", new Dictionary<string, string>(StringComparer.Ordinal), "provider"));

            error.Message.ShouldBe($"Pipeline secret '{name}' is not configured for the selected environment.");
        }
        finally { Environment.SetEnvironmentVariable(name, previous); }
    }
}
