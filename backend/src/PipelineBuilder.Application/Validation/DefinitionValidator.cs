using FluentValidation;
using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Application.Validation;

public sealed class DefinitionValidator : AbstractValidator<DefinitionRecord>
{
    public DefinitionValidator()
    {
        RuleFor(definition => definition.FormatVersion).Equal(1)
            .WithMessage("Use pipeline definition format version 1.");
        RuleFor(definition => definition.Steps).NotNull().Must(steps => steps is { Length: >= 2 and <= 100 })
            .WithMessage("Use 2 to 100 steps.");
        RuleFor(definition => definition.EnvironmentExpressions).Must(items => items is null || items.All(item =>
            item is not null && !string.IsNullOrWhiteSpace(item.Environment) &&
            !string.IsNullOrWhiteSpace(item.Name) && item.Value is not null))
            .WithMessage("Environment expressions need an environment, variable name, and value.");
        RuleFor(definition => definition).Custom((definition, context) =>
        {
            if (definition.Steps is null || definition.Steps.Any(step => step is null)) return;
            var ids = definition.Steps.SelectMany(step => step.ConnectedProvider is { } provider
                    ? new[] { step.Id, provider.Id }
                    : [step.Id])
                .Where(id => !string.IsNullOrWhiteSpace(id)).ToArray();
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
                context.AddFailure("Action and provider block IDs must be unique.");
        });
        RuleForEach(definition => definition.Steps).Custom((step, context) =>
            DefinitionStepRules.Validate(step, context.AddFailure));
    }
}
