using ErrorOr;
using FluentValidation;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;

namespace PipelineBuilder.Application.UseCases.Pipelines;

public sealed record ListPipelineSecretsInput(Guid PipelineId, string Environment) : IInput;
public sealed record ListPipelineSecretsOutput(PipelineSecretRecord[] Secrets);

public sealed class ListPipelineSecretsQuery(IDesignerQueries queries, IPipelineSecretRepository secrets)
    : IUseCase<ListPipelineSecretsInput, ListPipelineSecretsOutput>
{
    public async Task<ErrorOr<ListPipelineSecretsOutput>> Handle(ListPipelineSecretsInput input, CancellationToken ct)
    {
        var pipeline = await queries.GetPipeline(input.PipelineId, ct);
        if (pipeline is null) return Error.NotFound(PipelineErrorCodes.NotFound, "Pipeline not found.");
        if (!pipeline.Document.Environments.ContainsKey(input.Environment))
            return Error.Validation(ConfigurationErrorCodes.Environment, "Select an existing environment.");

        var configured = (await secrets.ListNames(input.PipelineId, input.Environment, ct)).ToHashSet(StringComparer.Ordinal);
        var referenced = PipelineSecretReferences.InDocument(pipeline.Document, input.Environment)
            .GroupBy(reference => reference.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(reference => reference.BlockId).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var names = configured.Concat(pipeline.Document.Definition.SecretNames ?? []).Concat(referenced.Keys)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return new ListPipelineSecretsOutput(names.Select(name => new PipelineSecretRecord(name, configured.Contains(name),
            referenced.GetValueOrDefault(name, []))).ToArray());
    }
}

public sealed class ListPipelineSecretsValidator : AbstractValidator<ListPipelineSecretsInput>
{
    public ListPipelineSecretsValidator()
    {
        RuleFor(input => input.PipelineId).NotEmpty();
        RuleFor(input => input.Environment).NotEmpty().MaximumLength(128);
    }
}
