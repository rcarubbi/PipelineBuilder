using FluentValidation;
using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Application.Validation;

public sealed class DefinitionValidator : AbstractValidator<DefinitionRecord>
{
    public DefinitionValidator()
    {
        RuleFor(definition => definition.FormatVersion).Must(version => version is 1 or 2)
            .WithMessage("Use a supported pipeline definition version.");
        RuleFor(definition => definition.Steps).NotNull().Must(steps => steps is { Length: >= 2 and <= 100 })
            .WithMessage("Use 2 to 100 steps.");
        RuleFor(definition => definition).Custom((definition, context) =>
        {
            if (definition.Steps is null || definition.Steps.Any(step => step is null)) return;
            if (definition.FormatVersion == 1)
            {
                if (definition.Steps.Any(step => step is ReadRecord or WriteRecord ||
                    step is LookupRecord { Provider: not null } or JoinRecord { Provider: not null }))
                    context.AddFailure("Version 1 definitions must use provider-specific step records.");
                return;
            }
            if (definition.FormatVersion != 2) return;
            if (definition.Steps.Any(step => step is CsvRecord or ParquetRecord or CsvOutputRecord or ParquetInputRecord or
                ExcelInputRecord or ExcelOutputRecord or ApiInputRecord or PostgresInputRecord ||
                step is LookupRecord { Provider: null } or JoinRecord { Provider: null }))
                context.AddFailure("Version 2 definitions must keep I/O settings on connected provider blocks.");
            var ids = definition.Steps.SelectMany(step => step.ConnectedProvider is { } provider
                    ? new[] { step.Id, provider.Id }
                    : [step.Id])
                .Where(id => !string.IsNullOrWhiteSpace(id)).ToArray();
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
                context.AddFailure("Action and provider block IDs must be unique.");
        });
        RuleForEach(definition => definition.Steps).Custom((step, context) =>
            DefinitionStepRouter.Validate(step, context.AddFailure));
    }
}
