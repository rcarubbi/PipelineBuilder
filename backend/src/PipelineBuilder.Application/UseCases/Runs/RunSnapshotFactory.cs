using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.UseCases.Runs;

public static class RunSnapshotFactory
{
    public const string EngineVersion = "1.0.0";

    public static ErrorOr<RunSnapshotRecord> Create(SavedPipelineRecord pipeline, string environment, string trigger)
    {
        if (!pipeline.Document.Environments.TryGetValue(environment, out var variables))
            return Error.Validation(ConfigurationErrorCodes.Environment, "Select an existing environment.");
        try
        {
            var configuredVariables = pipeline.Document.Definition.Variables ?? [];
            var validVariables = configuredVariables.OfType<VariableRecord>()
                .Where(variable => !string.IsNullOrWhiteSpace(variable.Name) && variable.Value is not null)
                .ToArray();
            if (validVariables.Length != configuredVariables.Length ||
                validVariables.Select(variable => variable.Name).Distinct(StringComparer.Ordinal).Count() != validVariables.Length)
                throw new PipelineDataException("Variable names must be nonempty and unique.");
            var environmentExpressions = (pipeline.Document.Definition.EnvironmentExpressions ?? [])
                .Where(item => item.Environment == environment)
                .ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);
            var definition = pipeline.Document.Definition with
            {
                EnvironmentExpressions = (pipeline.Document.Definition.EnvironmentExpressions ?? [])
                    .Where(item => item.Environment == environment).ToArray(),
                Variables = validVariables,
                Steps = pipeline.Document.Definition.Steps
            };
            var mappedDefinition = pipeline.Document.Definition.MapTo();
            var analysis = PipelineValidation.Analyze(mappedDefinition);
            if (analysis.Issues.Length > 0) return analysis.Issues.Select(i => Error.Validation(i.BlockId, i.Message)).ToList();
            var stopTriggers = (pipeline.Document.Triggers ?? []).OfType<ReactiveStopTriggerRecord>()
                .Where(item => item.Environments.Contains(environment, StringComparer.Ordinal))
                .ToArray();
            var isContinuous = mappedDefinition.Steps[0] is ReadStep read && read.EffectiveCriteria.IsContinuous;
            var snapshotDefinition = definition with
            {
                EnvironmentExpressions = []
            };
            return new RunSnapshotRecord(snapshotDefinition, environment, new(variables), EngineVersion, trigger,
                StopTriggers: stopTriggers, IsContinuous: isContinuous,
                EnvironmentExpressions: environmentExpressions.Select(item =>
                    new EnvironmentExpressionRecord(environment, item.Key, item.Value)).ToArray(),
                VariableExpressions: validVariables);
        }
        catch (PipelineDataException ex) { return Error.Validation(ex.BlockId ?? "Run.Configuration", ex.Message); }
    }

}
