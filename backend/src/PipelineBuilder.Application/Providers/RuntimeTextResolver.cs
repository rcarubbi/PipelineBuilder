using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.Providers;

/// <summary>Evaluates an expression while retaining secret references as opaque runtime placeholders.</summary>
public static class RuntimeTextResolver
{
    public static string Resolve(TextExpressionRecord? expression, TextResolver resolver, int depth = 0)
    {
        if (expression is null || depth >= 32)
            throw new PipelineDataException("Invalid or excessively nested text expression.", expression?.Id);

        switch (expression)
        {
            case TextLiteralRecord literal when literal.Value is not null:
                return ResolveLiteral(literal.Value, resolver);
            case TextLiteralRecord literal:
                throw new PipelineDataException("Text literal is invalid.", literal.Id);
            case TextSecretRecord secret when secret.Name is { Length: > 0 and <= 128 } &&
                                               secret.Name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'):
                return $"\u0001secret:{secret.Name}\u0001";
            case TextSecretRecord secret:
                throw new PipelineDataException("Secret name is invalid.", secret.Id);
            case TextConcatRecord concat:
                var combined = Resolve(concat.Left, resolver, depth + 1) + Resolve(concat.Right, resolver, depth + 1);
                if (combined.Length > 4096) throw new PipelineDataException("Text expression exceeds 4096 characters.", concat.Id);
                return combined;
            case TextEnvironmentRecord environment:
                return environment.Name == "CURRENT_ENVIRONMENT"
                    ? resolver.Environment
                    : resolver.EnvironmentExpressionRuntime(environment.Name, environment.Id, depth + 1);
            case TextVariableRecord variable:
                return resolver.VariableRuntime(variable.Name, variable.Id, depth + 1);
            case TextUtcRecord utc:
                var format = utc.FormatExpression is null ? utc.Format : Resolve(utc.FormatExpression, resolver, depth + 1);
                return resolver.Utc(format, utc.Id);
            default:
                return resolver.Expression(expression, depth);
        }
    }

    private static string ResolveLiteral(string value, TextResolver resolver)
    {
        var resolved = resolver.Text(value);
        return resolved.Length > 4096
            ? throw new PipelineDataException("Text expression exceeds 4096 characters.")
            : resolved;
    }
}
