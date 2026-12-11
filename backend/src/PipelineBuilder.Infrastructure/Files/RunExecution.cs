using CsvHelper;
using System.Text;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Providers;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.Files;

/// <summary>Runs one pipeline end to end and attributes any failure to the block that was active.</summary>
internal sealed class RunExecution(IRowEndpoints endpoints, ReferenceLoader references, ProviderPluginRegistry? plugins = null,
    IProviderPluginHttpClientFactory? pluginHttpClientFactory = null,
    IProviderPluginEndpointPolicy? pluginEndpointPolicy = null)
{
    public async Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition, string environment,
        IReadOnlyDictionary<string, string> variables, IReadOnlyList<EnvironmentExpressionRecord> environmentExpressions,
        IReadOnlyList<VariableRecord> variableExpressions,
        IReadOnlyDictionary<string, string> secrets,
        Func<CancellationToken, Task<bool>> isCancelled, Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct)
    {
        var selectedEnvironmentExpressions = environmentExpressions
            .GroupBy(item => item.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
        var declarations = variableExpressions.ToDictionary(variable => variable.Name, variable => variable.Value, StringComparer.Ordinal);
        // Keep the declarations as expression trees while providers are prepared. Secret leaves remain
        // opaque until the provider/step boundary, where secret values are substituted into runtime-only data.
        var textResolver = new TextResolver(environment, variables, declarations,
            environmentExpressions: selectedEnvironmentExpressions);
        var runtimeDefinition = definition with { EnvironmentExpressions = [], Variables = [] };
        PluginProviderRecord ResolvePluginConfiguration(PluginProviderRecord plugin)
        {
            if (plugins?.TryGetKind(plugin.ModuleId, plugin.KindId, out var loaded) != true)
                throw new PipelineDataException($"Provider kind '{plugin.ModuleId}/{plugin.KindId}' is unavailable.", plugin.Id);
            using var config = System.Text.Json.JsonDocument.Parse(plugin.Config.GetRawText());
            var textOnlyResolved = ReplacePluginExpressions(config.RootElement, loaded.Manifest, null, plugin.Id);
            var prepared = ProviderPluginConfigurationResolver.Prepare(loaded, plugin.ConfigVersion,
                textOnlyResolved, new Dictionary<string, string>(), plugin.Id, textResolver);
            using var resolved = System.Text.Json.JsonDocument.Parse(prepared.Json);
            var runtimeConfig = PipelineSecretResolver.ResolvePluginTextProperties(resolved.RootElement,
                loaded.Manifest, secrets, plugin.Id);
            return plugin with { ConfigVersion = prepared.Version,
                Config = System.Text.Json.JsonSerializer.SerializeToElement(runtimeConfig) };
        }

        string ReplacePluginExpressions(System.Text.Json.JsonElement element, ProviderPluginKindManifest manifest,
            string? path, string blockId)
        {
            if (element.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                var result = new System.Text.Json.Nodes.JsonObject();
                foreach (var property in element.EnumerateObject())
                {
                    var childPath = path is null ? property.Name : $"{path}.{property.Name}";
                    result.Add(property.Name, System.Text.Json.Nodes.JsonNode.Parse(
                        ReplacePluginExpressions(property.Value, manifest, childPath, blockId)));
                }
                return result.ToJsonString();
            }
            if (element.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var result = new System.Text.Json.Nodes.JsonArray();
                foreach (var item in element.EnumerateArray())
                    result.Add(System.Text.Json.Nodes.JsonNode.Parse(ReplacePluginExpressions(item, manifest, path, blockId)));
                return result.ToJsonString();
            }
            if (element.ValueKind != System.Text.Json.JsonValueKind.String || path is null ||
                !manifest.TextProperties!.Contains(path, StringComparer.Ordinal))
                return element.GetRawText();
            try
            {
                var text = textResolver.Text(element.GetString());
                return System.Text.Json.JsonSerializer.Serialize(text
                    .Replace("\u0001secret:", "${secret.", StringComparison.Ordinal)
                    .Replace("\u0001", "}", StringComparison.Ordinal));
            }
            catch (PipelineDataException ex) { throw new PipelineDataException(ex.Message, blockId, ex); }
        }

        DataProviderRecord ResolveProvider(DataProviderRecord provider)
        {
            if (provider is PluginProviderRecord plugin) return ResolvePluginConfiguration(plugin);
            try
            {
                var expressionResolved = provider switch
                {
                    CsvProviderRecord csv => csv with
                    {
                        Path = ResolveRuntimeText(textResolver.RuntimePath(csv.Path, csv.PathExpression), csv.Id),
                        Delimiter = csv.DelimiterExpression is null ? ResolveRuntimeText(textResolver.Text(csv.Delimiter), csv.Id) :
                            ResolveRuntimeText(RuntimeTextResolver.Resolve(csv.DelimiterExpression, textResolver), csv.Id),
                        PathExpression = null, DelimiterExpression = null
                    },
                    ExcelProviderRecord excel => excel with
                    {
                        Path = ResolveRuntimeText(textResolver.RuntimePath(excel.Path, excel.PathExpression), excel.Id),
                        Sheet = excel.SheetExpression is null ? ResolveRuntimeText(textResolver.Text(excel.Sheet), excel.Id) :
                            ResolveRuntimeText(RuntimeTextResolver.Resolve(excel.SheetExpression, textResolver), excel.Id),
                        PathExpression = null, SheetExpression = null
                    },
                    ParquetProviderRecord parquet => parquet with
                    {
                        Path = ResolveRuntimeText(textResolver.RuntimePath(parquet.Path, parquet.PathExpression), parquet.Id),
                        PathExpression = null
                    },
                    _ => DataProviderModules.Resolve(provider, textResolver)
                };
                var secretsResolved = PipelineSecretResolver.ResolveProvider(expressionResolved, secrets);
                var resolved = secretsResolved switch
                {
                    ApiProviderRecord api => api with
                    {
                        UseLinkHeader = textResolver.Boolean(api.UseLinkHeader, api.UseLinkHeaderVariable),
                        UseLinkHeaderVariable = null
                    },
                    _ => secretsResolved
                };
                return resolved;
            }
            catch (PipelineDataException ex) when (ex.BlockId is null)
            {
                throw ex.Message.Contains("Missing environment variable", StringComparison.Ordinal) ||
                      ex.Message.Contains("Missing pipeline variable", StringComparison.Ordinal) ||
                      ex.Message.Contains("Circular", StringComparison.Ordinal)
                    ? new PipelineDataException(ex.Message, provider.Id, ex)
                    : ex;
            }
        }

        string ResolveRuntimeText(string value, string blockId) =>
            ResolveTextReferences(value, blockId);

        string ResolveText(string? text, string? blockId = null)
        {
            try
            {
                var runtimeText = textResolver.Text(text);
                runtimeText = ResolveTextReferences(runtimeText, blockId);
                return runtimeText;
            }
            catch (PipelineDataException ex) when (blockId is not null && ex.BlockId is null)
            {
                throw new PipelineDataException(ex.Message, blockId, ex);
            }
        }
        string ResolveTextExpression(TextExpressionRecord expression, string? blockId = null) =>
            ResolveTextReferences(RuntimeTextResolver.Resolve(expression, textResolver), blockId ?? expression.Id);

        string ResolveTextReferences(string value, string? blockId) =>
            value.Contains('\u0001') ? PipelineSecretResolver.ResolveExpression(value, secrets, blockId) :
                PipelineSecretResolver.Resolve(value, secrets, blockId) ?? "";

        string ResolveValue(string literal, TextExpressionRecord? expression, string? blockId = null) =>
            expression is null ? ResolveText(literal, blockId) : ResolveTextExpression(expression, blockId);

        ColumnRecord ResolveColumn(ColumnRecord column) => textResolver.Column(column) with
        {
            TypeVariable = null, NullableVariable = null, PrecisionVariable = null, ScaleVariable = null
        };

        PredicateRecord ResolvePredicate(PredicateRecord predicate) => predicate switch
        {
            ComparisonRecord comparison => ResolveComparison(comparison),
            NullRecord check => check with
            {
                Column = ResolveText(check.Column),
                IsNull = textResolver.Boolean(check.IsNull, check.IsNullVariable),
                IsNullVariable = null
            },
            LogicalRecord logical => logical with { Children = logical.Children.Select(ResolvePredicate).ToArray() },
            _ => predicate
        };

        ComparisonRecord ResolveComparison(ComparisonRecord comparison)
        {
            var operatorName = comparison.OperatorVariable is null ? comparison.Operator : ResolveText(comparison.OperatorVariable);
            if (!Enum.TryParse<ComparisonOperator>(operatorName, true, out var op) || !Enum.IsDefined(op))
                throw new PipelineDataException("Comparison operator variable did not resolve to a supported operator.");
            var column = ResolveValue(comparison.Column, comparison.ColumnExpression, comparison.ColumnExpression?.Id);
            var value = ResolveValue(comparison.Value, comparison.ValueExpression, comparison.ValueExpression?.Id);
            return comparison with
            {
                Column = column,
                Value = value,
                Operator = operatorName, ColumnExpression = null, ValueExpression = null, OperatorVariable = null
            };
        }

        ReadCriteriaRecord ResolveCriteria(ReadCriteriaRecord criteria) => criteria switch
        {
            RowReadCriteriaRecord row => row with { Predicate = ResolvePredicate(row.Predicate) },
            LogicalReadCriteriaRecord logical => logical with { Children = logical.Children.Select(ResolveCriteria).ToArray() },
            _ => criteria
        };

        StepRecord ResolveStep(StepRecord step) => step switch
        {
            ReadRecord read => read with
            {
                Provider = ResolveProvider(read.Provider),
                Criteria = read.Criteria is null ? null : ResolveCriteria(read.Criteria),
                MaxRecords = read.MaxRecords
            },
            WriteRecord write => write with { Provider = ResolveProvider(write.Provider) },
            MapRecord map => map with { Mappings = map.Mappings.Select(mapping => mapping with
                { Source = ResolveText(mapping.Source), Target = ResolveColumn(mapping.Target),
                    Format = mapping.Format is null ? null : ResolveText(mapping.Format) }).ToArray() },
            GroupAggregateRecord aggregate => aggregate with
            {
                GroupBy = aggregate.GroupBy.Select(item => ResolveText(item)).ToArray(),
                Aggregations = aggregate.Aggregations.Select(item => item with
                {
                    Source = item.Source is null ? null : ResolveText(item.Source),
                    Target = ResolveColumn(item.Target)
                }).ToArray()
            },
            LookupRecord lookup => lookup with { Provider = ResolveProvider(lookup.Provider),
                Key = ResolveText(lookup.Key), LookupKey = ResolveText(lookup.LookupKey),
                Columns = (lookup.Columns ?? []).Select(mapping => mapping with
                    { Source = ResolveText(mapping.Source), Target = ResolveColumn(mapping.Target) }).ToArray() },
            JoinRecord join => join with { Provider = ResolveProvider(join.Provider),
                Keys = (join.Keys ?? []).Select(key => key with
                    { LeftColumn = ResolveText(key.LeftColumn), RightColumn = ResolveText(key.RightColumn) }).ToArray(),
                Columns = (join.Columns ?? []).Select(column => column with
                    { Source = ResolveText(column.Source), Target = ResolveColumn(column.Target) }).ToArray() },
            FilterRecord filter => filter with { Criteria = ResolvePredicate(filter.Criteria) },
            ValidateRowsRecord validate => validate with { Rules = validate.Rules.Select(rule =>
                rule with { Criteria = ResolvePredicate(rule.Criteria) }).ToArray() },
            _ => step
        };

        runtimeDefinition = runtimeDefinition with { Steps = definition.Steps.Select(ResolveStep).ToArray() };
        var pipeline = runtimeDefinition.MapTo();
        var analysis = PipelineValidation.Analyze(pipeline);
        if (analysis.Issues.Length > 0) throw new PipelineDataException("Run snapshot has an invalid definition.");
        var input = pipeline.Steps[0];
        var inputProvider = input.ConnectedProvider ?? throw new PipelineDataException("Unsupported input.", input.Id);
        var output = pipeline.Steps[^1];
        var outputProvider = output.ConnectedProvider ?? throw new PipelineDataException("Unsupported output.", output.Id);
        var readStep = input as ReadStep;
        var batchSize = readStep?.BatchSize ?? 0;
        var sourceStepRecord = definition.Steps.OfType<ReadRecord>().FirstOrDefault();
        var destinationStepRecord = definition.Steps.OfType<WriteRecord>().LastOrDefault();
        var sourceProviderId = sourceStepRecord?.Provider.Id ?? inputProvider.Id;
        var destinationProviderId = destinationStepRecord?.Provider.Id ?? outputProvider.Id;
        var activeBlock = input.Id;
        var activeErrorBlock = sourceProviderId;
        var writing = false;
        var stepLogs = new StepExecutionTracker(pipeline.Steps, definition.Steps, recordStepLog);
        (string Step, string Block) FailureLocation()
        {
            var failed = stepLogs.FailedStep;
            if (failed is not null) return (failed.Id,
                failed.Id == output.Id ? destinationProviderId :
                failed.Id == input.Id ? sourceProviderId : failed.ConnectedProvider?.Id ?? failed.Id);
            return writing ? (output.Id, destinationProviderId) : (activeBlock, activeErrorBlock);
        }
        try
        {
            await using var source = inputProvider is PluginDataProvider pluginInput &&
                plugins?.TryGetKind(pluginInput.ModuleId, pluginInput.KindId, out var sourceKind) == true
                ? new PluginRowSource(sourceKind, pluginInput, secrets, textResolver,
                    pluginHttpClientFactory ?? ProviderPluginHttpClientFactory.Unavailable,
                    pluginEndpointPolicy ?? ProviderPluginEndpointPolicy.Unavailable,
                    plugins.Dependencies(pluginInput.ModuleId))
                : endpoints.CreateSource(inputProvider, readStep, secrets);
            using var sink = endpoints.CreateSink(new SinkRequest(outputProvider, output.Id, analysis.Schemas[^1].Input, runId, batchSize, secrets,
                pipeline.Steps.Length >= 2 && pipeline.Steps[^2] is GroupAggregateStep { Mode: AggregateMode.Running }, isCancelled,
                textResolver));
            await source.Open(ct);
            var state = new RunState();
            var sourceRows = RowSourceReader.Read(source, readStep, (inputProvider as IProviderSchema)?.Schema ?? [], state,
                () => (activeBlock, activeErrorBlock) = (input.Id, sourceProviderId), isCancelled, isStopRequested, ct);
            IAsyncEnumerable<PipelineRow> rows = stepLogs.Track(sourceRows, input, ct);
            for (var i = 1; i < pipeline.Steps.Length - 1; i++)
            {
                var step = pipeline.Steps[i];
                activeBlock = step.Id;
                activeErrorBlock = step.ConnectedProvider?.Id ?? step.Id;
                if (step is ReferenceStep referenceStep)
                {
                    await stepLogs.Start(step, ct);
                    var matching = ReferenceLoader.ReferenceMatching.Create(referenceStep);
                    var reference = await references.Load(referenceStep, matching, secrets, isCancelled, ct);
                    rows = ReferenceLoader.Apply(rows, referenceStep, matching, reference, isCancelled, ct);
                }
                else if (step is GroupAggregateStep aggregate)
                    rows = RowTransforms.ApplyAggregate(rows, aggregate, isCancelled, ct, aggregate.Mode == AggregateMode.Running);
                else
                    rows = RowTransforms.ApplyRowTransform(rows, step, analysis.Schemas[i].Input, state, isCancelled, ct);
                rows = stepLogs.Track(rows, step, ct);
            }
            activeBlock = output.Id;
            activeErrorBlock = destinationProviderId;
            await stepLogs.Start(output, ct);
            writing = true;
            var result = await sink.Write(rows, ct);
            writing = false;
            await stepLogs.Finish(output, ct);

            var parts = result.Parts?.ToArray() ?? [];
            if (runId != Guid.Empty && parts.Length == 0 && result.Finalized is not null) parts = [result.Finalized];
            return new(state.Read, result.Written, state.Rejected)
            {
                Output = runId != Guid.Empty ? parts.FirstOrDefault() : result.Finalized,
                Outputs = parts.Length > 0 ? parts : null
            };
        }
        catch (PipelineDataException ex)
        {
            if (ex.BlockId is null)
            {
                var (step, block) = FailureLocation();
                await stepLogs.Fail(step, ex, ct);
                throw new PipelineDataException(ex.Message, block, ex);
            }
            await stepLogs.Fail(ex.BlockId, ex, ct);
            throw;
        }
        catch (Exception ex) when (ex is CsvHelperException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            if (writing && ex is IOException)
            {
                var (failedStep, failedBlock) = FailureLocation();
                await stepLogs.Fail(failedStep, ex, ct);
                throw new PipelineDataException("File processing failed. Check access, CSV structure and whether the output already exists.",
                    failedBlock, ex);
            }
            var (step, block) = FailureLocation();
            await stepLogs.Fail(step, ex, ct);
            throw new PipelineDataException("File processing failed. Check access, CSV structure and whether the output already exists.",
                block, ex);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            var (step, block) = FailureLocation();
            await stepLogs.Fail(step, ex, ct);
            throw new PipelineDataException("File processing failed. Check the file format, schema, sheet name and supported value types.",
                block, ex);
        }
        catch (HttpRequestException ex)
        {
            var (step, block) = FailureLocation();
            await stepLogs.Fail(step, ex, ct);
            throw new PipelineDataException("API request failed. Check destination connectivity and retry later.",
                block, ex);
        }
        catch (OperationCanceledException ex) when (inputProvider is HttpDataProvider && !ct.IsCancellationRequested)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            if (await isCancelled(ct)) throw;
            throw new PipelineDataException("API request exceeded its timeout.", inputProvider.Id, ex);
        }
        catch (OperationCanceledException ex)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            throw;
        }

    }
}

