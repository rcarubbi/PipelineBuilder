using System.Globalization;
using System.Text.RegularExpressions;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Providers;

/// <summary>The one place that turns <c>${env.X}</c>, <c>${var.X}</c> and text expressions into concrete text. <c>${secret.X}</c> is kept for the server to resolve.</summary>
public sealed partial class TextResolver
{
    private const int MaxExpressionDepth = 32;
    private const int MaxTextLength = 4096;

    private readonly string _environment;
    private readonly IReadOnlyDictionary<string, string> _variables;
    private readonly IReadOnlyDictionary<string, TextExpressionRecord> _declarations;
    private readonly DateTimeOffset _now;
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);

    public TextResolver(string environment, IReadOnlyDictionary<string, string> variables,
        IReadOnlyDictionary<string, TextExpressionRecord>? declarations = null, DateTimeOffset? now = null)
    {
        _environment = environment;
        _variables = variables;
        _declarations = declarations ?? new Dictionary<string, TextExpressionRecord>();
        _now = now ?? DateTimeOffset.UtcNow;
    }

    public string Text(string? value) => VariablePattern().Replace(value ?? "", match =>
    {
        var scope = match.Groups[1].Value;
        var name = match.Groups[2].Value;
        if (scope == "secret") return match.Value;
        if (scope == "var")
        {
            if (!_declarations.TryGetValue(name, out var declaration)) throw new PipelineDataException($"Missing pipeline variable '{name}'.");
            if (!_active.Add(name)) throw new PipelineDataException($"Circular variable reference '{name}'.");
            try { return Expression(declaration, 0); }
            finally { _active.Remove(name); }
        }
        if (scope == "env") return _variables.TryGetValue(name, out var scoped)
            ? scoped : throw new PipelineDataException($"Missing environment variable '{name}'.");
        if (name == "CURRENT_ENVIRONMENT") return _environment;
        return _variables.TryGetValue(name, out var value) ? value
            : throw new PipelineDataException($"Missing environment variable '{name}'.");
    });

    public string Path(string path, TextExpressionRecord? expression) => Text(expression is null ? path : Expression(expression, 0));

    public bool Boolean(bool value, string? expression)
    {
        if (expression is null) return value;
        if (bool.TryParse(Text(expression), out var resolved)) return resolved;
        throw new PipelineDataException("Boolean property variable must resolve to 'true' or 'false'.");
    }

    public int Integer(int value, string? expression)
    {
        if (expression is null) return value;
        if (int.TryParse(Text(expression), NumberStyles.Integer, CultureInfo.InvariantCulture, out var resolved)) return resolved;
        throw new PipelineDataException("Integer property variable did not resolve to a whole number.");
    }

    public ColumnRecord Column(ColumnRecord column)
    {
        var type = column.Type;
        if (column.TypeVariable is not null &&
            (!Enum.TryParse(Text(column.TypeVariable), true, out type) || !Enum.IsDefined(type)))
            throw new PipelineDataException("Column type variable did not resolve to a supported type.");
        return column with
        {
            Name = Text(column.Name), Type = type, Nullable = Boolean(column.Nullable, column.NullableVariable),
            Precision = Integer(column.Precision, column.PrecisionVariable), Scale = Integer(column.Scale, column.ScaleVariable),
            TypeVariable = null, NullableVariable = null, PrecisionVariable = null, ScaleVariable = null
        };
    }

    public ColumnRecord[] Columns(ColumnRecord[] columns) => columns.Select(Column).ToArray();

    public string Expression(TextExpressionRecord? expression, int depth)
    {
        if (expression is null || depth >= MaxExpressionDepth) throw new PipelineDataException("Invalid or excessively nested text expression.", expression?.Id);
        switch (expression)
        {
            case TextLiteralRecord literal when literal.Value is not null: return literal.Value;
            case TextConcatRecord concat:
                var left = Expression(concat.Left, depth + 1);
                var right = Expression(concat.Right, depth + 1);
                if (left.Length + (long)right.Length > MaxTextLength) throw new PipelineDataException("Text expression exceeds 4096 characters.", concat.Id);
                return left + right;
            case TextEnvironmentRecord env:
                var environmentName = Expression(env.Name, depth + 1);
                if (environmentName == "CURRENT_ENVIRONMENT") return _environment;
                return _variables.TryGetValue(environmentName, out var environmentValue) ? environmentValue
                    : throw new PipelineDataException($"Missing environment variable '{environmentName}'.", env.Id);
            case TextSecretRecord secret:
                var secretName = Expression(secret.Name, depth + 1);
                if (!System.Text.RegularExpressions.Regex.IsMatch(secretName, @"^[A-Za-z0-9_]{1,128}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                    throw new PipelineDataException("Secret name must contain only letters, numbers, and underscores.", secret.Id);
                return $"${{secret.{secretName}}}";
            case TextVariableRecord variable when variable.Name is not null && _declarations.TryGetValue(variable.Name, out var definition):
                if (!_active.Add(variable.Name)) throw new PipelineDataException($"Circular variable reference '{variable.Name}'.", variable.Id);
                try { return Expression(definition, depth + 1); }
                finally { _active.Remove(variable.Name); }
            case TextUtcRecord utc:
                var format = Expression(utc.Format, depth + 1);
                if (string.IsNullOrEmpty(format)) throw new PipelineDataException("UTC date format is required.", utc.Id);
                try { return _now.ToString(format, CultureInfo.InvariantCulture); }
                catch (FormatException ex) { throw new PipelineDataException("Invalid UTC date format.", utc.Id, ex); }
            default: throw new PipelineDataException("Missing variable or invalid text expression.", expression.Id);
        }
    }

    [GeneratedRegex(@"\$\{(?:(var|env|secret)\.)?([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex VariablePattern();
}
