using System.Globalization;
using System.Text.RegularExpressions;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Providers;

/// <summary>The one place that turns <c>${env.X}</c>, <c>${var.X}</c> and text expressions into concrete text. Secrets are resolved only by infrastructure.</summary>
public sealed partial class TextResolver
{
    private const int MaxExpressionDepth = 32;
    private const int MaxTextLength = 4096;

    private readonly string _environment;
    private readonly IReadOnlyDictionary<string, string> _variables;
    private readonly IReadOnlyDictionary<string, TextExpressionRecord> _declarations;
    private readonly IReadOnlyDictionary<string, TextExpressionRecord> _environmentExpressions;
    private readonly DateTimeOffset _now;
    private readonly HashSet<string> _expressionActive = new(StringComparer.Ordinal);
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private readonly HashSet<string> _environmentActive = new(StringComparer.Ordinal);

    public TextResolver(string environment, IReadOnlyDictionary<string, string> variables,
        IReadOnlyDictionary<string, TextExpressionRecord>? declarations = null, DateTimeOffset? now = null,
        IReadOnlyDictionary<string, TextExpressionRecord>? environmentExpressions = null)
    {
        _environment = environment;
        _variables = variables;
        _declarations = declarations ?? new Dictionary<string, TextExpressionRecord>();
        _environmentExpressions = environmentExpressions ?? new Dictionary<string, TextExpressionRecord>();
        _now = now ?? DateTimeOffset.UtcNow;
    }

    public string Text(string? value) => VariablePattern().Replace(value ?? "", match =>
    {
        if (match.Groups[1].Success) return match.Value;
        var scope = match.Groups[2].Value;
            var name = match.Groups[3].Value;
        if (match.Value.StartsWith("${var.", StringComparison.Ordinal) && _declarations.TryGetValue(name, out var declaration))
        {
            if (!_active.Add(name)) throw new PipelineDataException($"Circular variable reference '{name}'.");
            try { return RuntimeTextResolver.Resolve(declaration, this); }
            finally { _active.Remove(name); }
        }
        if (match.Value.StartsWith("${env.", StringComparison.Ordinal) && _environmentExpressions.ContainsKey(name))
            return RuntimeEnvironmentValue(name);
        if (scope.Length == 0 && name == "CURRENT_ENVIRONMENT") return _environment;
        if (scope.Length == 0)
            return _variables.TryGetValue(name, out var unscoped) ? unscoped :
                throw new PipelineDataException($"Missing environment variable '{name}'.");
        if (scope == "secret") return match.Value;
        if (scope == "var")
        {
            if (!_declarations.TryGetValue(name, out var scopedDeclaration)) throw new PipelineDataException($"Missing pipeline variable '{name}'.");
            if (!_active.Add(name)) throw new PipelineDataException($"Circular variable reference '{name}'.");
            try { return RuntimeTextResolver.Resolve(scopedDeclaration, this); }
            finally { _active.Remove(name); }
        }
        if (scope == "env")
        {
            if (_environmentExpressions.ContainsKey(name))
                return RuntimeEnvironmentValue(name);
            return _variables.TryGetValue(name, out var scoped)
                ? RuntimeTextResolver.Resolve(new TextLiteralRecord(name, scoped), this)
                : throw new PipelineDataException($"Missing environment variable '{name}'.");
        }
        if (scope == "secret" || name == "CURRENT_ENVIRONMENT") return match.Value;
        return _variables.TryGetValue(name, out var value) ? value
            : throw new PipelineDataException($"Missing environment variable '{name}'.");
    }) is var result ? result : "";

    public string Environment => _environment;
    public IReadOnlyDictionary<string, TextExpressionRecord> Declarations => _declarations;
    public IReadOnlyDictionary<string, TextExpressionRecord> EnvironmentExpressions => _environmentExpressions;

    public string EnvironmentValue(string name, string? blockId = null)
    {
        if (_environmentExpressions.TryGetValue(name, out var expression))
        {
            if (!_environmentActive.Add(name)) throw new PipelineDataException($"Circular environment expression '{name}'.", blockId);
            try
            {
                var resolved = Expression(expression, 0);
                return resolved.Length > MaxTextLength
                    ? throw new PipelineDataException("Text expression exceeds 4096 characters.", blockId)
                    : resolved;
            }
            finally { _environmentActive.Remove(name); }
        }
        return _variables.TryGetValue(name, out var value) ? Text(value) :
            throw new PipelineDataException($"Missing environment variable '{name}'.", blockId);
    }

    private string RuntimeEnvironmentValue(string name)
    {
        if (!_environmentExpressions.TryGetValue(name, out var expression))
            return _variables.TryGetValue(name, out var value) ? Text(value) :
                throw new PipelineDataException($"Missing environment variable '{name}'.");
        if (!_environmentActive.Add(name)) throw new PipelineDataException($"Circular environment expression '{name}'.");
        try
        {
            var resolved = RuntimeTextResolver.Resolve(expression, this);
            return resolved.Length <= MaxTextLength ? resolved :
                throw new PipelineDataException("Text expression exceeds 4096 characters.");
        }
        finally { _environmentActive.Remove(name); }
    }

    public string EnvironmentExpressionRuntime(string name, string? blockId, int depth)
    {
        if (!_environmentExpressions.TryGetValue(name, out var expression))
            return _variables.TryGetValue(name, out var value)
                ? RuntimeTextResolver.Resolve(new TextLiteralRecord(blockId ?? name, value), this, depth)
                : throw new PipelineDataException($"Missing environment variable '{name}'.", blockId);
        if (!_environmentActive.Add(name))
            throw new PipelineDataException($"Circular environment expression '{name}'.", blockId);
        try { return RuntimeTextResolver.Resolve(expression, this, depth); }
        finally { _environmentActive.Remove(name); }
    }

    public string VariableRuntime(string name, string? blockId, int depth)
    {
        if (string.IsNullOrWhiteSpace(name) || !_declarations.TryGetValue(name, out var declaration))
            throw new PipelineDataException($"Missing pipeline variable '{name}'.", blockId);
        if (!_active.Add(name)) throw new PipelineDataException($"Circular variable reference '{name}'.", blockId);
        try { return RuntimeTextResolver.Resolve(declaration, this, depth); }
        finally { _active.Remove(name); }
    }

    public string VariableText(string name)
    {
        if (!_declarations.TryGetValue(name, out var declaration))
            throw new PipelineDataException($"Missing pipeline variable '{name}'.");
        if (!_expressionActive.Add(name)) throw new PipelineDataException($"Circular variable reference '{name}'.");
        try { return RuntimeTextResolver.Resolve(declaration, this); }
        finally { _expressionActive.Remove(name); }
    }

    public string Utc(string format, string blockId)
    {
        if (string.IsNullOrEmpty(format)) throw new PipelineDataException("UTC date format is required.", blockId);
        try { return _now.ToString(format, CultureInfo.InvariantCulture); }
        catch (FormatException ex) { throw new PipelineDataException("Invalid UTC date format.", blockId, ex); }
    }

    public string Path(string path, TextExpressionRecord? expression) => Text(expression is null ? path : Expression(expression, 0));

    public string RuntimePath(string path, TextExpressionRecord? expression) =>
        expression is null ? Text(path) : RuntimeTextResolver.Resolve(expression, this);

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
            case TextEnvironmentRecord { Name: "CURRENT_ENVIRONMENT" }: return _environment;
            case TextEnvironmentRecord env when env.Name is not null && _environmentExpressions.ContainsKey(env.Name):
                return EnvironmentValue(env.Name, env.Id);
            case TextEnvironmentRecord env when env.Name is not null: return EnvironmentValue(env.Name, env.Id);
            case TextVariableRecord variable when variable.Name is not null && _declarations.TryGetValue(variable.Name, out var definition):
                if (!_active.Add(variable.Name)) throw new PipelineDataException($"Circular variable reference '{variable.Name}'.", variable.Id);
                try { return Expression(definition, depth + 1); }
                finally { _active.Remove(variable.Name); }
            case TextUtcRecord utc:
                var format = utc.FormatExpression is null ? utc.Format : Expression(utc.FormatExpression, depth + 1);
                return Utc(format, utc.Id);
            case TextSecretRecord:
                throw new PipelineDataException("Secret expression is available only during execution.", expression.Id);
            default: throw new PipelineDataException("Missing variable or invalid text expression.", expression.Id);
        }
    }

    public string ExpressionRuntime(TextExpressionRecord? expression, int depth = 0) =>
        RuntimeTextResolver.Resolve(expression, this, depth);

    [GeneratedRegex(@"\u0001secret:([A-Za-z0-9_]{1,128})\u0001|\$\{(?:(var|env|secret)\.)?([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex VariablePattern();
}
