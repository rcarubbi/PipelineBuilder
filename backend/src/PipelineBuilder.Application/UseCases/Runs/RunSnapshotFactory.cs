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
            var declarations = validVariables.ToDictionary(variable => variable.Name, variable => variable.Value, StringComparer.Ordinal);
            var resolver = new TextResolver(environment, variables, declarations);
            string Evaluate(TextExpressionRecord? expression, int depth) => resolver.Expression(expression, depth);
            string Resolve(string path) => resolver.Text(path);
            bool ResolveBoolean(bool value, string? expression) => resolver.Boolean(value, expression);
            ColumnRecord ResolveColumn(ColumnRecord column) => resolver.Column(column);
            DataProviderRecord ResolveProvider(DataProviderRecord provider) => DataProviderModules.Resolve(provider, resolver);
            PredicateRecord ResolvePredicate(PredicateRecord predicate)
            {
                switch (predicate)
                {
                    case ComparisonRecord comparison:
                        var operatorName = comparison.OperatorVariable is null
                            ? comparison.Operator
                            : Resolve(comparison.OperatorVariable);
                        if (!Enum.TryParse<ComparisonOperator>(operatorName, true, out var comparisonOperator) ||
                            !Enum.IsDefined(comparisonOperator))
                            throw new PipelineDataException("Comparison operator variable did not resolve to a supported operator.");
                        return comparison with
                        {
                            Column = comparison.ColumnExpression is null ? Resolve(comparison.Column) : Evaluate(comparison.ColumnExpression, 0),
                            Value = comparison.ValueExpression is null ? Resolve(comparison.Value) : Evaluate(comparison.ValueExpression, 0),
                            Operator = operatorName,
                            ColumnExpression = null,
                            ValueExpression = null,
                            OperatorVariable = null
                        };
                    case NullRecord check:
                        return check with
                        {
                            Column = Resolve(check.Column),
                            IsNull = ResolveBoolean(check.IsNull, check.IsNullVariable),
                            IsNullVariable = null
                        };
                    case LogicalRecord logical:
                        return logical with { Children = logical.Children.Select(ResolvePredicate).ToArray() };
                    default:
                        return predicate;
                }
            }
            ReadCriteriaRecord ResolveCriteria(ReadCriteriaRecord criteria) => criteria switch
            {
                RowReadCriteriaRecord row => row with { Predicate = ResolvePredicate(row.Predicate) },
                LogicalReadCriteriaRecord logical => logical with { Children = logical.Children.Select(ResolveCriteria).ToArray() },
                _ => criteria
            };
            var definition = pipeline.Document.Definition with
            {
                Steps = pipeline.Document.Definition.Steps.Select(step => step switch
                {
                    ReadRecord read => read with
                    {
                        Provider = ResolveProvider(read.Provider),
                        Criteria = read.Criteria is null ? null : ResolveCriteria(read.Criteria),
                        BatchSize = read.BatchSize,
                        MaxBatchIntervalMilliseconds = read.MaxBatchIntervalMilliseconds
                    },
                    WriteRecord write => write with { Provider = ResolveProvider(write.Provider) },
                    CsvRecord csv => (StepRecord)(csv with { Path = csv.PathExpression is null ? Resolve(csv.Path) : Evaluate(csv.PathExpression, 0), Delimiter = Resolve(csv.Delimiter), HasHeader = ResolveBoolean(csv.HasHeader, csv.HasHeaderVariable), HasHeaderVariable = null, Schema = csv.Schema.Select(ResolveColumn).ToArray(), PathExpression = null }),
                    ParquetRecord output => output with { Path = output.PathExpression is null ? Resolve(output.Path) : Evaluate(output.PathExpression, 0), PathExpression = null },
                    CsvOutputRecord output => output with { Path = output.PathExpression is null ? Resolve(output.Path) : Evaluate(output.PathExpression, 0), Delimiter = Resolve(output.Delimiter), HasHeader = ResolveBoolean(output.HasHeader, output.HasHeaderVariable), HasHeaderVariable = null, PathExpression = null },
                    ParquetInputRecord input => input with { Path = input.PathExpression is null ? Resolve(input.Path) : Evaluate(input.PathExpression, 0), Schema = input.Schema.Select(ResolveColumn).ToArray(), PathExpression = null },
                    ExcelInputRecord input => input with { Path = input.PathExpression is null ? Resolve(input.Path) : Evaluate(input.PathExpression, 0), Sheet = Resolve(input.Sheet), HasHeader = ResolveBoolean(input.HasHeader, input.HasHeaderVariable), HasHeaderVariable = null, Schema = input.Schema.Select(ResolveColumn).ToArray(), PathExpression = null },
                    ExcelOutputRecord output => output with { Path = output.PathExpression is null ? Resolve(output.Path) : Evaluate(output.PathExpression, 0), Sheet = Resolve(output.Sheet), HasHeader = ResolveBoolean(output.HasHeader, output.HasHeaderVariable), HasHeaderVariable = null, PathExpression = null },
                    MapRecord map => map with { Mappings = map.Mappings.Select(m => m with { Source = Resolve(m.Source), Target = ResolveColumn(m.Target), Format = m.Format is null ? null : Resolve(m.Format) }).ToArray() },
                    GroupAggregateRecord aggregate => aggregate with
                    {
                        GroupBy = aggregate.GroupBy.Select(Resolve).ToArray(),
                        Aggregations = aggregate.Aggregations.Select(item => item with
                        {
                            Source = item.Source is null ? null : Resolve(item.Source),
                            Target = ResolveColumn(item.Target)
                        }).ToArray()
                    },
                    LookupRecord lookup when lookup.Provider is not null => lookup with
                    {
                        Provider = ResolveProvider(lookup.Provider), Key = Resolve(lookup.Key), LookupKey = Resolve(lookup.LookupKey),
                        Columns = (lookup.Columns ?? []).Select(m => m with { Source = Resolve(m.Source), Target = ResolveColumn(m.Target) }).ToArray()
                    },
                    LookupRecord lookup => lookup with
                    {
                        Path = lookup.PathExpression is null ? Resolve(lookup.Path ?? "") : Evaluate(lookup.PathExpression, 0),
                        PathExpression = null,
                        Delimiter = Resolve(lookup.Delimiter ?? ","),
                        Key = Resolve(lookup.Key),
                        LookupKey = Resolve(lookup.LookupKey),
                        Schema = (lookup.Schema ?? []).Select(ResolveColumn).ToArray(),
                        Columns = (lookup.Columns ?? []).Select(m => m with { Source = Resolve(m.Source), Target = ResolveColumn(m.Target) }).ToArray()
                    },
                    JoinRecord join when join.Provider is not null => join with
                    {
                        Provider = ResolveProvider(join.Provider),
                        Keys = (join.Keys ?? []).Select(key => key with { LeftColumn = Resolve(key.LeftColumn), RightColumn = Resolve(key.RightColumn) }).ToArray(),
                        Columns = (join.Columns ?? []).Select(column => column with { Source = Resolve(column.Source), Target = ResolveColumn(column.Target) }).ToArray()
                    },
                    JoinRecord join => join with
                    {
                        Path = join.PathExpression is null ? Resolve(join.Path ?? "") : Evaluate(join.PathExpression, 0),
                        PathExpression = null,
                        RightSchema = (join.RightSchema ?? []).Select(ResolveColumn).ToArray(),
                        Keys = (join.Keys ?? []).Select(key => key with
                        {
                            LeftColumn = Resolve(key.LeftColumn),
                            RightColumn = Resolve(key.RightColumn)
                        }).ToArray(),
                        Columns = (join.Columns ?? []).Select(column => column with
                        {
                            Source = Resolve(column.Source),
                            Target = ResolveColumn(column.Target)
                        }).ToArray()
                    },
                    ApiInputRecord api => api with
                    {
                        Url = Resolve(api.Url), Method = Resolve(api.Method), Format = Resolve(api.Format),
                        Authentication = Resolve(api.Authentication), DataPath = Resolve(api.DataPath), Username = Resolve(api.Username ?? ""),
                        Password = Resolve(api.Password ?? ""), Token = Resolve(api.Token ?? ""),
                        ApiKeyName = Resolve(api.ApiKeyName ?? ""), ApiKey = Resolve(api.ApiKey ?? ""),
                        OAuthTokenUrl = Resolve(api.OAuthTokenUrl ?? ""), ClientId = Resolve(api.ClientId ?? ""),
                        ClientSecret = Resolve(api.ClientSecret ?? ""), Scope = Resolve(api.Scope ?? ""),
                        NextPath = Resolve(api.NextPath ?? ""), Body = Resolve(api.Body ?? ""),
                        UseLinkHeader = ResolveBoolean(api.UseLinkHeader, api.UseLinkHeaderVariable), UseLinkHeaderVariable = null,
                        Headers = api.Headers?.ToDictionary(p => Resolve(p.Key), p => Resolve(p.Value), StringComparer.OrdinalIgnoreCase),
                        Schema = api.Schema.Select(ResolveColumn).ToArray()
                    },
                    PostgresInputRecord postgres => postgres with
                    {
                        Host = Resolve(postgres.Host), Port = Resolve(postgres.Port), Database = Resolve(postgres.Database),
                        Username = Resolve(postgres.Username), Password = Resolve(postgres.Password), SslMode = Resolve(postgres.SslMode),
                        Query = Resolve(postgres.Query), Schema = postgres.Schema.Select(ResolveColumn).ToArray()
                    },
                    FilterRecord filter => filter with { Criteria = ResolvePredicate(filter.Criteria) },
                    ValidateRowsRecord validate => validate with { Rules = validate.Rules.Select(rule => rule with { Criteria = ResolvePredicate(rule.Criteria) }).ToArray() },
                    _ => step
                }).ToArray()
            };
            var mappedDefinition = definition.MapTo();
            var analysis = PipelineValidation.Analyze(mappedDefinition);
            if (analysis.Issues.Length > 0) return analysis.Issues.Select(i => Error.Validation(i.BlockId, i.Message)).ToList();
            var stopTriggers = (pipeline.Document.Triggers ?? []).OfType<RabbitMqStopTriggerRecord>()
                .Where(item => item.Environments.Contains(environment, StringComparer.Ordinal)).ToArray();
            var isContinuous = mappedDefinition.Steps[0] is ReadStep read && read.EffectiveCriteria.IsContinuous;
            return new RunSnapshotRecord(definition, environment, new(variables), EngineVersion, trigger,
                StopTriggers: stopTriggers, IsContinuous: isContinuous);
        }
        catch (PipelineDataException ex) { return Error.Validation(ex.BlockId ?? "Run.Configuration", ex.Message); }
    }

}