import * as Blockly from 'blockly/core';
import 'blockly/blocks';
import * as En from 'blockly/msg/en';
import { type Column, type DataProvider, type Definition, type DefinitionV2, type Mapping, type Predicate, type ReadCriterion, type V2Step, type ComparisonOperator, type TextExpression, type Aggregation, type PipelineTrigger } from '../pipeline/types';
import { upgradeDefinition } from '../pipeline/upgrade';
import { getBlockData, validColumn } from './blockData';
import { compileDataProvider, serializeProvider } from './providerAuthoring';
export { upgradeDefinition } from '../pipeline/upgrade';
export { getBlockData } from './blockData';

// Blockly's locale types include a synthetic default export; the ESM locale contains named strings.
Blockly.setLocale(Object.fromEntries(Object.entries(En).filter((entry): entry is [string, string] => typeof entry[1] === 'string')));
export const saveWorkspace = (workspace: Blockly.Workspace) =>
  Blockly.serialization.workspaces.save(workspace) as Record<string, unknown>;
let scheduleOptions: [string, string][] = [['Select schedule', '']];
let pipelineOptions: { id: string; name: string; environments: string[] }[] = [];
const currentOption = (options: [string, string][], value: string | null): [string, string][] => {
  const current = value ?? '';
  return current && !options.some(([, optionValue]) => optionValue === current)
    ? [...options, [`Missing: ${current}`, current]] : options;
};
const applyOptions = (field: Blockly.FieldDropdown, options: [string, string][]) => {
  const current = field.getValue();
  const previous = field.getOptions(false);
  if (previous.length === options.length && previous.every(([label, value], index) =>
    label === options[index][0] && value === options[index][1])) return;
  field.setOptions(currentOption(options, current));
  if (current) field.setValue(current);
};
const scheduleMenu = (): [string, string][] => [['Select schedule', ''], ...scheduleOptions];
const pipelineMenu = (): [string, string][] => [['Select pipeline', ''], ...pipelineOptions.map(item => [item.name, item.id] as [string, string])];
let environmentNames: string[] = [];
const targetEnvironmentMenu = (): [string, string][] => [['Select environment', ''], ...environmentNames.map(name => [name, name] as [string, string])];
const environmentMenu = (pipelineId: string) => {
  const source = pipelineOptions.find(item => item.id === pipelineId);
  return [['Any environment', 'Any'] as [string, string], ...(source?.environments ?? []).map(name => [name, name] as [string, string])];
};

Blockly.Extensions.register('trigger_schedule_options', function () {
  applyOptions(this.getField('SCHEDULE') as Blockly.FieldDropdown, scheduleMenu());
  applyOptions(this.getField('ENVIRONMENT') as Blockly.FieldDropdown, targetEnvironmentMenu());
});
Blockly.Extensions.register('trigger_pipeline_options', function () {
  const pipeline = this.getField('SOURCE_PIPELINE') as Blockly.FieldDropdown;
  applyOptions(pipeline, pipelineMenu());
  applyOptions(this.getField('SOURCE_ENVIRONMENT') as Blockly.FieldDropdown, environmentMenu(pipeline.getValue() ?? ''));
  applyOptions(this.getField('ENVIRONMENT') as Blockly.FieldDropdown, targetEnvironmentMenu());
});
Blockly.Extensions.register('trigger_environment_options', function () {
  applyOptions(this.getField('ENVIRONMENT') as Blockly.FieldDropdown, targetEnvironmentMenu());
});
Blockly.common.defineBlocksWithJsonArray([
  { type: 'trigger_schedule', message0: 'When schedule %1 runs in environment %2', args0: [
    { type: 'field_dropdown', name: 'SCHEDULE', options: [['Select schedule', '']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_schedule_options', 'trigger_environment_options'], colour: 45, tooltip: 'Choose a saved schedule and target environment.' },
  { type: 'trigger_file', message0: 'When file %1 is %2 in environment %3', args0: [
    { type: 'field_input', name: 'PATH', text: '' },
    { type: 'field_dropdown', name: 'CHANGE', options: [['added', 'added'], ['updated', 'updated']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Watch a path in the backend input directory.' },
  { type: 'trigger_pipeline', message0: 'When pipeline %1 in environment %2 finishes with %3 in environment %4', args0: [
    { type: 'field_dropdown', name: 'SOURCE_PIPELINE', options: [['Select pipeline', '']] },
    { type: 'field_dropdown', name: 'SOURCE_ENVIRONMENT', options: [['Any environment', 'Any']] },
    { type: 'field_dropdown', name: 'RESULT', options: [['Success', 'Success'], ['Error', 'Error']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_pipeline_options', 'trigger_environment_options'], colour: 45, tooltip: 'Choose a source pipeline, source environment, and target environment.' },
  { type: 'trigger_rabbitmqStart', message0: 'When RabbitMQ Start message arrives in environment %1', args0: [
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], message1: 'using %1', args1: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }],
    extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Listen on this environment’s control queue (the provider queue) and start one run per message ID.' },
  { type: 'trigger_rabbitmqStop', message0: 'When RabbitMQ Stop message arrives in environment %1', args0: [
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], message1: 'using %1', args1: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }],
    extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Bind the provider exchange and routing key while a run is active; a Stop message drains that run.' },
  { type: 'pipeline_read', message0: 'Read %1', args0: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }],
    message1: 'until %1', args1: [{ type: 'input_value', name: 'CRITERIA', check: 'Boolean' }],
    nextStatement: 'Pipeline', colour: 165, tooltip: 'Read rows until the connected criterion is met; the stopping row is not emitted.' },
  { type: 'criteria_end_of_input', message0: 'end of input', output: 'Boolean', colour: 285,
    tooltip: 'Stop when the source has no more records; RabbitMQ ends after its idle timeout.' },
  { type: 'criteria_manual_stop', message0: 'manual stop', output: 'Boolean', colour: 285,
    tooltip: 'Keep reading through idle periods until an operator stops the run. Valid only for messaging providers.' },
  { type: 'pipeline_write', message0: 'Write %1', args0: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }], previousStatement: 'Pipeline', colour: 20, tooltip: 'Write rows to a connected data provider.' },
  { type: 'provider_csv', message0: 'CSV %1 delimiter %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' }, { type: 'field_input', name: 'DELIMITER', text: ',' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], output: 'DataProvider', colour: 165, tooltip: 'CSV data provider.' },
  { type: 'provider_excel', message0: 'Excel %1 sheet %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' }, { type: 'field_input', name: 'SHEET', text: 'Sheet1' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], output: 'DataProvider', colour: 165, tooltip: 'Excel data provider.' },
  { type: 'provider_parquet', message0: 'Parquet %1', args0: [{ type: 'input_value', name: 'PATH', check: 'String' }], output: 'DataProvider', colour: 165, tooltip: 'Parquet data provider.' },
  { type: 'provider_api', message0: 'API', output: 'DataProvider', colour: 165, tooltip: 'HTTP API data provider.' },
  { type: 'provider_postgres', message0: 'PostgreSQL', output: 'DataProvider', colour: 165, tooltip: 'PostgreSQL data provider.' },
  { type: 'provider_rabbitmq', message0: 'RabbitMQ', output: 'DataProvider', colour: 165, tooltip: 'Consume or publish JSON messages using RabbitMQ.' },
  { type: 'pipeline_csv', message0: 'CSV %1 delimiter %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' },
    { type: 'field_input', name: 'DELIMITER', text: ',' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], nextStatement: 'Pipeline', colour: 165, tooltip: 'Select this block to edit or discover its schema.' },
  { type: 'pipeline_map', message0: 'Map / Convert columns', previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 230, tooltip: 'Select this block to configure its output columns.' },
  { type: 'pipeline_filter', message0: 'Keep rows where %1', args0: [{ type: 'input_value', name: 'CRITERIA', check: 'Boolean' }], previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 230 },
  { type: 'pipeline_validateRows', message0: 'Validate rows: %1', args0: [{ type: 'input_value', name: 'CRITERIA', check: 'Boolean' }], previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 20 },
  { type: 'pipeline_groupAggregate', message0: 'Group & aggregate rows', previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 230, tooltip: 'Group rows and calculate Count, Sum, Min or Max.' },
  { type: 'pipeline_lookup', message0: 'Lookup using %1', args0: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }], previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 165, tooltip: 'Enrich rows from a provider with unique keys.' },
  { type: 'pipeline_join', message0: 'Join rows using %1', args0: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }], previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 165, tooltip: 'Join current rows to rows from a connected provider.' },
  { type: 'pipeline_parquet', message0: 'Write Parquet %1', args0: [{ type: 'input_value', name: 'PATH', check: 'String' }], previousStatement: 'Pipeline', colour: 20 },
  { type: 'pipeline_csvOutput', message0: 'Write CSV %1 delimiter %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' },
    { type: 'field_input', name: 'DELIMITER', text: ',' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], previousStatement: 'Pipeline', colour: 20 },
  { type: 'pipeline_parquetInput', message0: 'Read Parquet %1', args0: [{ type: 'input_value', name: 'PATH', check: 'String' }], nextStatement: 'Pipeline', colour: 165 },
  { type: 'pipeline_apiInput', message0: 'Fetch API', nextStatement: 'Pipeline', colour: 165, tooltip: 'Fetch JSON or XML data into rows.' },
  { type: 'pipeline_postgresInput', message0: 'Read PostgreSQL', nextStatement: 'Pipeline', colour: 165, tooltip: 'Read query results from an external PostgreSQL database.' },
  { type: 'pipeline_excelInput', message0: 'Read Excel %1 sheet %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' }, { type: 'field_input', name: 'SHEET', text: 'Sheet1' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], nextStatement: 'Pipeline', colour: 165 },
  { type: 'pipeline_excelOutput', message0: 'Write Excel %1 sheet %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' }, { type: 'field_input', name: 'SHEET', text: 'Sheet1' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], previousStatement: 'Pipeline', colour: 20 },
  { type: 'value_literal', message0: 'text %1', args0: [{ type: 'field_input', name: 'VALUE', text: '' }], output: 'String', colour: 160 },
  { type: 'value_concat', message0: 'join %1 and %2', args0: [{ type: 'input_value', name: 'LEFT', check: 'String' }, { type: 'input_value', name: 'RIGHT', check: 'String' }], output: 'String', colour: 160 },
  { type: 'value_utc', message0: 'UTC now format %1 override format %2', args0: [{ type: 'field_input', name: 'FORMAT', text: 'yyyyMMdd_HHmmss' }, { type: 'input_value', name: 'FORMAT_EXPRESSION', check: 'String' }], output: 'String', colour: 160 },
  { type: 'value_current_environment', message0: 'current environment', output: 'String', colour: 300 },
  { type: 'value_variable', message0: 'variable %1', args0: [{ type: 'field_input', name: 'NAME', text: 'name' }], output: 'String', colour: 300 },
  { type: 'value_environment', message0: 'environment variable %1', args0: [{ type: 'field_input', name: 'NAME', text: 'name' }], output: 'String', colour: 300 },
  { type: 'define_variable', message0: 'define variable %1 as %2', args0: [{ type: 'field_input', name: 'NAME', text: 'name' }, { type: 'input_value', name: 'VALUE', check: 'String' }], colour: 300 },
  { type: 'define_environment', message0: 'environment %1 variable %2 value %3', args0: [{ type: 'field_input', name: 'ENVIRONMENT', text: 'development' }, { type: 'field_input', name: 'NAME', text: 'name' }, { type: 'field_input', name: 'VALUE', text: '' }], colour: 300 },
  { type: 'predicate_compare', message0: 'column %1 override %2 %3 value %4 override %5', args0: [
    { type: 'field_input', name: 'COLUMN', text: 'age' },
    { type: 'input_value', name: 'COLUMN_EXPRESSION', check: 'String' },
    { type: 'field_dropdown', name: 'OP', options: [['=', 'equal'], ['≠', 'notEqual'], ['>', 'greater'], ['≥', 'greaterOrEqual'], ['<', 'less'], ['≤', 'lessOrEqual']] },
    { type: 'field_input', name: 'VALUE', text: '18' },
    { type: 'input_value', name: 'VALUE_EXPRESSION', check: 'String' },
  ], output: 'Boolean', colour: 285 },
  { type: 'predicate_logic', message0: '%1 %2 %3', args0: [
    { type: 'input_value', name: 'LEFT', check: 'Boolean' },
    { type: 'field_dropdown', name: 'OP', options: [['AND', 'and'], ['OR', 'or']] },
    { type: 'input_value', name: 'RIGHT', check: 'Boolean' },
  ], output: 'Boolean', colour: 285 },
  { type: 'predicate_not', message0: 'NOT %1', args0: [{ type: 'input_value', name: 'VALUE', check: 'Boolean' }], output: 'Boolean', colour: 285 },
  { type: 'predicate_null', message0: 'column %1 %2', args0: [
    { type: 'field_input', name: 'COLUMN', text: 'age' },
    { type: 'field_dropdown', name: 'IS_NULL', options: [['is null', 'TRUE'], ['is not null', 'FALSE']] },
  ], output: 'Boolean', colour: 285 },
]);

export const toolbox = {
  kind: 'categoryToolbox', contents: [
    { kind: 'category', name: 'Triggers', colour: '45', contents: ['trigger_schedule', 'trigger_file', 'trigger_pipeline', 'trigger_rabbitmqStart', 'trigger_rabbitmqStop'].map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Actions', colour: '230', contents: ['pipeline_read', 'pipeline_map', 'pipeline_filter', 'pipeline_validateRows', 'pipeline_groupAggregate', 'pipeline_lookup', 'pipeline_join', 'pipeline_write'].map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Data providers', colour: '165', contents: ['provider_csv', 'provider_excel', 'provider_parquet', 'provider_api', 'provider_postgres', 'provider_rabbitmq'].map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Criteria', colour: '285', contents: ['predicate_compare', 'predicate_logic', 'predicate_not', 'predicate_null', 'criteria_end_of_input', 'criteria_manual_stop'].map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Values', colour: '160', contents: ['value_literal', 'value_concat', 'value_utc', 'value_current_environment', 'value_environment', 'define_environment'].map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Variables', colour: '330', custom: 'VARIABLE' },
  ],
};

export function setTriggerBlockOptions(
  workspace: Blockly.Workspace,
  schedules: string[],
  pipelines: { id: string; name: string; environments: string[] }[],
  currentPipelineId: string,
  environments: string[] = [],
): void {
  scheduleOptions = schedules.map(alias => [alias, alias] as [string, string]);
  pipelineOptions = pipelines.filter(pipeline => pipeline.id !== currentPipelineId);
  setTriggerEnvironmentOptions(workspace, environments);
  for (const block of workspace.getAllBlocks(false)) {
    if (block.type === 'trigger_schedule')
      applyOptions(block.getField('SCHEDULE') as Blockly.FieldDropdown, scheduleMenu());
    if (block.type === 'trigger_pipeline') {
      const source = block.getField('SOURCE_PIPELINE') as Blockly.FieldDropdown;
      applyOptions(source, pipelineMenu());
      applyOptions(block.getField('SOURCE_ENVIRONMENT') as Blockly.FieldDropdown, environmentMenu(source.getValue() ?? ''));
    }
  }
}

export function setTriggerEnvironmentOptions(workspace: Blockly.Workspace, environments: string[]): void {
  environmentNames = [...new Set(environments)];
  for (const block of workspace.getAllBlocks(false)) {
    if (['trigger_schedule', 'trigger_file', 'trigger_pipeline', 'trigger_rabbitmqStart', 'trigger_rabbitmqStop'].includes(block.type)) {
      const field = block.getField('ENVIRONMENT') as Blockly.FieldDropdown;
      if (field) applyOptions(field, targetEnvironmentMenu());
    }
  }
}

export function schemaBefore(block: Blockly.Block): Column[] {
  let step = block;
  while (!step.type.startsWith('pipeline_') && step.getParent()) step = step.getParent()!;
  const previous: Blockly.Block[] = [];
  for (let cursor = step.getPreviousBlock(); cursor; cursor = cursor.getPreviousBlock()) previous.unshift(cursor);
  let schema: Column[] = [];
  for (const cursor of previous) {
    if (cursor.type === 'pipeline_read') {
      const provider = cursor.getInputTargetBlock('PROVIDER');
      schema = provider ? getBlockData(provider).schema ?? [] : [];
    }
    if (['pipeline_csv', 'pipeline_parquetInput', 'pipeline_excelInput', 'pipeline_apiInput', 'pipeline_postgresInput'].includes(cursor.type)) schema = getBlockData(cursor).schema ?? [];
    if (cursor.type === 'pipeline_map') schema = (getBlockData(cursor).mappings ?? []).map(m => m.target);
    if (cursor.type === 'pipeline_groupAggregate') {
      const data = getBlockData(cursor);
      schema = [
        ...(data.groupBy ?? []).flatMap((name: string) => { const column = schema.find(c => c.name === name); return column ? [column] : []; }),
        ...(data.aggregations ?? []).map((aggregation: Aggregation) => aggregation.target),
      ];
    }
    if (cursor.type === 'pipeline_lookup') schema = [...schema, ...(getBlockData(cursor).columns ?? []).map((m: Mapping) => m.target)];
    if (cursor.type === 'pipeline_join') schema = [...schema, ...(getBlockData(cursor).joinColumns ?? []).map(column => column.target)];
  }
  return schema;
}

export function compileWorkspace(workspace: Blockly.Workspace): DefinitionV2 {
  const roots = workspace.getTopBlocks(false);
  const inputTypes = ['pipeline_read'];
  const pipelines = roots.filter(block => inputTypes.includes(block.type));
  const triggerTypes = ['trigger_schedule', 'trigger_file', 'trigger_pipeline', 'trigger_rabbitmqStart', 'trigger_rabbitmqStop'];
  if (pipelines.length !== 1 || roots.some(block => ![...inputTypes, ...triggerTypes, 'define_variable', 'define_environment', 'variables_set'].includes(block.type))) throw new Error('Connect all blocks into one pipeline chain starting with an input, and keep triggers separate.');
  for (const root of roots.filter(block => block.type === 'variables_set'))
    for (let block: Blockly.Block | null = root; block; block = block.getNextBlock())
      if (block.type !== 'variables_set') throw new Error('Only variable assignments can be connected together.');
  compileEnvironments(workspace);
  const steps: V2Step[] = [];
  let block: Blockly.Block | null = pipelines[0];
  while (block) {
    switch (block.type) {
      case 'pipeline_read': {
        const providerBlock = block.getInputTargetBlock('PROVIDER');
        if (!providerBlock) throw new Error('Connect a data provider to Read.');
        const data = getBlockData(block);
        steps.push({
          type: 'read', id: block.id, provider: compileProvider(providerBlock, 'read'),
          criteria: compileCriteria(block.getInputTargetBlock('CRITERIA'), 0),
          ...(Number(data.maxRecords) > 0 ? { maxRecords: Number(data.maxRecords) } : {}),
          ...(Number(data.batchSize) > 0 ? { batchSize: Number(data.batchSize) } : {}),
          ...(Number(data.maxBatchIntervalMilliseconds) > 0 && Number(data.maxBatchIntervalMilliseconds) !== 1000
            ? { maxBatchIntervalMilliseconds: Number(data.maxBatchIntervalMilliseconds) } : {}),
        });
        break;
      }
      case 'pipeline_write': {
        const providerBlock = block.getInputTargetBlock('PROVIDER');
        if (!providerBlock) throw new Error('Connect a destination provider to Write.');
        const provider = compileProvider(providerBlock, 'write');
        if (!['csv', 'excel', 'parquet', 'api', 'postgres', 'rabbitmq'].includes(provider.providerType)) throw new Error('Write supports CSV, Excel, Parquet, API, PostgreSQL, or RabbitMQ providers.');
        steps.push({ type: 'write', id: block.id, provider });
        break;
      }
      case 'pipeline_map': {
        const mappings = getBlockData(block).mappings;
        if (!mappings?.length || !mappings.every(m => m && typeof m.source === 'string' && validColumn(m.target))) throw new Error('Configure at least one valid mapping.');
        steps.push({ type: 'map', id: block.id, mappings });
        break;
      }
      case 'pipeline_filter': steps.push({ type: 'filter', id: block.id, criteria: compilePredicate(block.getInputTargetBlock('CRITERIA'), 0) }); break;
      case 'pipeline_validateRows': {
        const data = getBlockData(block);
        steps.push({ type: 'validateRows', id: block.id, rules: [{ name: String(data.ruleName || 'Valid row'), criteria: compilePredicate(block.getInputTargetBlock('CRITERIA'), 0) }],
          onInvalid: data.onInvalid === 'Skip' ? 'Skip' : 'Fail' });
        break;
      }
      case 'pipeline_groupAggregate': {
        const data = getBlockData(block);
        const groupBy = data.groupBy ?? [];
        const aggregations = data.aggregations ?? [];
        if (!Array.isArray(groupBy) || !Array.isArray(aggregations) || !aggregations.length ||
            !aggregations.every((item: Aggregation) => item && ['Count', 'Sum', 'Min', 'Max'].includes(item.operation) && validColumn(item.target)))
          throw new Error('Configure at least one valid aggregation.');
        steps.push({ type: 'groupAggregate', id: block.id, groupBy, aggregations, maxGroups: Number(data.maxGroups ?? 10000),
          ...(data.aggregateMode === 'running' ? { mode: 'running' as const } : {}) });
        break;
      }
      case 'pipeline_lookup': {
        const data = getBlockData(block);
        const providerBlock = block.getInputTargetBlock('PROVIDER');
        if (!providerBlock) throw new Error('Connect a CSV provider to Lookup.');
        const provider = compileProvider(providerBlock, 'reference');
        if (provider.providerType !== 'csv') throw new Error('Lookup currently supports CSV providers.');
        const schema = provider.schema;
        const columns = data.columns;
        if (!schema?.length || !schema.every(validColumn) || !columns?.length ||
            !columns.every((m: Mapping) => m && typeof m.source === 'string' && validColumn(m.target)))
          throw new Error('Configure a reference schema and at least one lookup output column.');
        steps.push({ type: 'lookup', id: block.id, provider, key: String(data.key ?? ''), lookupKey: String(data.lookupKey ?? ''), columns,
          onMissing: data.onMissing === 'Keep' || data.onMissing === 'Skip' ? data.onMissing : 'Fail' });
        break;
      }
      case 'pipeline_join': {
        const data = getBlockData(block);
        const providerBlock = block.getInputTargetBlock('PROVIDER');
        if (!providerBlock) throw new Error('Connect a CSV or Parquet provider to Join.');
        const provider = compileProvider(providerBlock, 'reference');
        if (provider.providerType !== 'csv' && provider.providerType !== 'parquet') throw new Error('Join supports CSV or Parquet providers.');
        const rightSchema = provider.schema ?? [];
        const keys = data.keys ?? [];
        const columns = data.joinColumns ?? [];
        if (!rightSchema.length || !rightSchema.every(validColumn) || !keys.length || !columns.length ||
            !columns.every(column => column && typeof column.source === 'string' && validColumn(column.target)))
          throw new Error('Discover a join schema and select join keys and output columns.');
        steps.push({ type: 'join', id: block.id, provider, keys, columns,
          joinType: data.joinType === 'Inner' ? 'Inner' : 'Left' });
        break;
      }
       case 'variables_set': break;
      default: throw new Error(`Unsupported block '${block.type}'.`);
    }
    block = block.getNextBlock();
  }
  const variables = compileVariables(workspace);
  if (steps.length > 100 || steps.at(-1)?.type !== 'write') throw new Error('Finish the chain with an output (maximum 100 steps).');
  validateRunningAggregation(steps);
  return { formatVersion: 2, steps, variables };
}

function validateRunningAggregation(steps: V2Step[]) {
  const read = steps[0];
  const write = steps.at(-1);
  const has = (candidate: ReadCriterion | undefined, kind: ReadCriterion['kind']): boolean =>
    candidate !== undefined && (candidate.kind === kind ||
      (candidate.kind === 'logical' && candidate.children.some(child => has(child, kind))));
  const continuous = (criterion: ReadCriterion | undefined): boolean => has(criterion, 'manualStop') && !has(criterion, 'endOfInput');
  if (read.type === 'read' && has(read.criteria, 'manualStop') && read.provider.providerType !== 'rabbitmq')
    throw new Error('Manual stop is valid only for messaging providers such as RabbitMQ.');
  const readIsContinuous = read.type === 'read' && continuous(read.criteria);
  if (steps.some(step => step.type === 'groupAggregate') && read.type === 'read' && read.provider.providerType === 'rabbitmq') {
    if (!read.maxRecords) throw new Error('RabbitMQ grouping requires a hard source record limit.');
    if (readIsContinuous) throw new Error('RabbitMQ grouping cannot use a manual-stop-only read.');
  }
  for (const [index, step] of steps.entries()) {
    if (step.type !== 'groupAggregate') continue;
    if (step.mode !== 'running') {
      if (readIsContinuous)
        throw new Error('Whole-run aggregation cannot finish on a manual-stop-only read; choose Running aggregation.');
      if (read.type === 'read' && read.provider.providerType === 'rabbitmq' && read.provider.acknowledgmentMode !== 'OnReceipt')
        throw new Error('Whole-run aggregation on RabbitMQ requires On receipt acknowledgments.');
      continue;
    }
    if (read.type !== 'read' || !read.batchSize) throw new Error('Running aggregation requires Read batching.');
    if (index !== steps.length - 2 || write?.type !== 'write') throw new Error('Running aggregation must feed Write directly.');
    const provider = write.provider;
    if (provider.providerType === 'api') throw new Error('Running aggregation does not support API output.');
    if (provider.providerType === 'rabbitmq' && !provider.publishUpdateEvents)
      throw new Error('Enable Publish update events for RabbitMQ running aggregation.');
    if (provider.providerType === 'postgres' && provider.writeMode !== 'Upsert')
      throw new Error('PostgreSQL running aggregation requires Upsert output.');
  }
}

export function compileTriggers(workspace: Blockly.Workspace): PipelineTrigger[] {
  const targetEnvironment = (block: Blockly.Block) => {
    const value = (block.getFieldValue('ENVIRONMENT') as string).trim();
    if (!value) throw new Error('Select an environment for every trigger.');
    return [value];
  };
  const blocks = workspace.getAllBlocks(false);
  const triggers = blocks.flatMap((block): PipelineTrigger[] => {
      if (block.type === 'trigger_schedule') {
        const schedule = (block.getFieldValue('SCHEDULE') as string).trim();
        if (!schedule) throw new Error('Select a schedule for every schedule trigger.');
        return [{ id: block.id, type: 'schedule', schedule, environments: targetEnvironment(block) }];
      }
      if (block.type === 'trigger_file') {
        const path = (block.getFieldValue('PATH') as string).trim();
        if (!path) throw new Error('Enter a file path for every file trigger.');
        return [{ id: block.id, type: 'file', path, change: block.getFieldValue('CHANGE') as 'added' | 'updated', environments: targetEnvironment(block) }];
      }
      if (block.type === 'trigger_pipeline') {
        const sourcePipelineId = (block.getFieldValue('SOURCE_PIPELINE') as string).trim();
        const sourceEnvironment = (block.getFieldValue('SOURCE_ENVIRONMENT') as string).trim();
        if (!sourcePipelineId || !sourceEnvironment) throw new Error('Select a source pipeline and environment for every completion trigger.');
        return [{ id: block.id, type: 'pipeline', sourcePipelineId, sourceEnvironment, result: block.getFieldValue('RESULT') as 'Success' | 'Error', environments: targetEnvironment(block) }];
      }
      if (block.type === 'trigger_rabbitmqStart' || block.type === 'trigger_rabbitmqStop') {
        const providerBlock = block.getInputTargetBlock('PROVIDER');
        if (!providerBlock || providerBlock.type !== 'provider_rabbitmq')
          throw new Error('Connect a RabbitMQ provider to every RabbitMQ trigger.');
        const provider = compileProvider(providerBlock, block.type === 'trigger_rabbitmqStop' ? 'write' : 'read');
        if (provider.providerType !== 'rabbitmq') throw new Error('RabbitMQ triggers require a RabbitMQ provider.');
        if (block.type === 'trigger_rabbitmqStart' && !provider.queue)
          throw new Error('Set the control queue on the RabbitMQ provider for every Start trigger.');
        if (block.type === 'trigger_rabbitmqStop' && (!provider.exchange || !provider.routingKey))
          throw new Error('Set the exchange and routing key on the RabbitMQ provider for every Stop trigger.');
        return [block.type === 'trigger_rabbitmqStart'
          ? { id: block.id, type: 'rabbitmqStart', provider, environments: targetEnvironment(block) }
          : { id: block.id, type: 'rabbitmqStop', provider, environments: targetEnvironment(block) }];
      }
      return [];
    });
  const fileWatches = new Set<string>();
  for (const trigger of triggers) {
    if (trigger.type !== 'file') continue;
    const key = `${trigger.change}:${trigger.path.replaceAll('\\', '/').replace(/^\/+|\/+$/g, '').toLowerCase()}`;
    if (fileWatches.has(key)) throw new Error(`File trigger '${trigger.path}' (${trigger.change}) is duplicated.`);
    fileWatches.add(key);
  }
  return triggers;
}

export function compileVariables(workspace: Blockly.Workspace): NonNullable<Definition['variables']> {
  const roots = workspace.getTopBlocks(false);
  const assignments = workspace.getAllBlocks(false).filter(block => block.type === 'variables_set');
  const variables = [
    ...roots.filter(block => block.type === 'define_variable').map(block => ({ name: block.getFieldValue('NAME') as string, value: compileText(block.getInputTargetBlock('VALUE')) })),
    ...assignments.map(block => ({ name: variableName(block), value: compileText(block.getInputTargetBlock('VALUE')) })),
  ];
  if (variables.some(variable => !variable.name.trim()) || new Set(variables.map(variable => variable.name)).size !== variables.length)
    throw new Error('Variable names must be nonempty and unique.');
  return variables;
}

export function resolveWorkspaceText(value: string, workspace: Blockly.Workspace,
  environments: Record<string, Record<string, string>>, environment: string): string {
  const variables = new Map(compileVariables(workspace).map(variable => [variable.name, variable.value]));
  const active = new Set<string>();
  const evaluate = (expression: TextExpression, depth = 0): string => {
    if (!expression || depth >= 32) throw new Error('Variable expression is missing or too deeply nested.');
    switch (expression.kind) {
      case 'literal': return expression.value;
      case 'concat': return evaluate(expression.left, depth + 1) + evaluate(expression.right, depth + 1);
      case 'environment':
        if (expression.name === 'CURRENT_ENVIRONMENT') return environment;
        return environments[environment]?.[expression.name] ?? throwMissing(expression.name);
      case 'variable': {
        const definition = variables.get(expression.name);
        if (!definition || active.has(expression.name)) throw new Error(`Missing or circular pipeline variable '${expression.name}'.`);
        active.add(expression.name);
        try { return evaluate(definition, depth + 1); } finally { active.delete(expression.name); }
      }
      case 'utc': {
        const format = expression.formatExpression ? evaluate(expression.formatExpression, depth + 1) : expression.format;
        if (format === 'O') return new Date().toISOString();
        const now = new Date();
        // shortcut: discovery supports common UTC format tokens; expand when connection/query templates need other .NET formats.
        const parts: Record<string, string> = {
          yyyy: String(now.getUTCFullYear()).padStart(4, '0'), MM: String(now.getUTCMonth() + 1).padStart(2, '0'),
          dd: String(now.getUTCDate()).padStart(2, '0'), HH: String(now.getUTCHours()).padStart(2, '0'),
          mm: String(now.getUTCMinutes()).padStart(2, '0'), ss: String(now.getUTCSeconds()).padStart(2, '0'),
          fff: String(now.getUTCMilliseconds()).padStart(3, '0'),
        };
        return format.replace(/yyyy|fff|MM|dd|HH|mm|ss/g, token => parts[token]);
      }
    }
  };
  const throwMissing = (name: string): never => { throw new Error(`Missing environment variable '${name}'.`); };
  return value.replace(/\$\{(?:(var|env|secret)\.)?([A-Za-z_][A-Za-z0-9_]*)\}/g, (match, scope: string | undefined, name: string) => {
    if (scope === 'secret') return match;
    if (scope === 'var') {
      const definition = variables.get(name);
      if (!definition || active.has(name)) throw new Error(`Missing or circular pipeline variable '${name}'.`);
      active.add(name);
      try { return evaluate(definition); } finally { active.delete(name); }
    }
    if (name === 'CURRENT_ENVIRONMENT') return environment;
    return environments[environment]?.[name] ?? throwMissing(name);
  });
}

export function compileText(block: Blockly.Block | null, depth = 0): TextExpression {
  if (!block || depth >= 32) throw new Error('Connect a text value (maximum depth 32).');
  const id = block.id;
  switch (block.type) {
    case 'value_literal': return { kind: 'literal', id, value: block.getFieldValue('VALUE') };
    case 'value_concat': return { kind: 'concat', id, left: compileText(block.getInputTargetBlock('LEFT'), depth + 1), right: compileText(block.getInputTargetBlock('RIGHT'), depth + 1) };
    case 'value_utc': return { kind: 'utc', id, format: block.getFieldValue('FORMAT'), ...(block.getInputTargetBlock('FORMAT_EXPRESSION') ? { formatExpression: compileText(block.getInputTargetBlock('FORMAT_EXPRESSION'), depth + 1) } : {}) };
    case 'value_current_environment': return { kind: 'environment', id, name: 'CURRENT_ENVIRONMENT' };
    case 'value_variable': return { kind: 'variable', id, name: block.getFieldValue('NAME') };
    case 'variables_get': return { kind: 'variable', id, name: variableName(block) };
    case 'value_environment': return { kind: 'environment', id, name: block.getFieldValue('NAME') };
    default: throw new Error('Unsupported text value.');
  }
}

function variableName(block: Blockly.Block): string {
  const variable = block.workspace.getVariableMap().getVariableById(block.getFieldValue('VAR'));
  if (!variable) throw new Error('Select an existing variable.');
  return variable.getName();
}

export function compileEnvironments(workspace: Blockly.Workspace): Record<string, Record<string, string>> {
  const result: Record<string, Record<string, string>> = Object.create(null);
  for (const block of workspace.getTopBlocks(false).filter(b => b.type === 'define_environment')) {
    const environment = (block.getFieldValue('ENVIRONMENT') as string).trim();
    const name = (block.getFieldValue('NAME') as string).trim();
    if (!environment || !name) throw new Error('Environment and variable names are required.');
    const values = result[environment] ??= Object.create(null);
    if (Object.hasOwn(values, name)) throw new Error(`Duplicate environment variable '${name}' in '${environment}'.`);
    values[name] = block.getFieldValue('VALUE');
  }
  return result;
}

/** Migrates environment values from older pipeline documents into editable Blockly declaration blocks. */
export function restoreEnvironmentBlocks(
  workspaceState: Record<string, unknown>,
  environments: Record<string, Record<string, string>>,
): Record<string, unknown> {
  const restored = sanitizeWorkspaceState(workspaceState);
  const serializedBlocks = (restored.blocks ??= { languageVersion: 0, blocks: [] }) as { languageVersion?: number; blocks?: Record<string, unknown>[] };
  serializedBlocks.languageVersion ??= 0;
  serializedBlocks.blocks ??= [];
  const blocks = serializedBlocks.blocks;
  const declared = new Set(blocks.filter(block => block.type === 'define_environment').map(block => {
    const fields = block.fields as Record<string, string> | undefined;
    return `${fields?.ENVIRONMENT}\0${fields?.NAME}`;
  }));
  const usedIds = new Set(blocks.map(block => block.id).filter((id): id is string => typeof id === 'string'));
  let index = 0;
  for (const [environment, values] of Object.entries(environments)) for (const [name, value] of Object.entries(values)) {
    const key = `${environment}\0${name}`;
    if (declared.has(key)) continue;
    let id: string;
    do { id = `restored-environment-${++index}`; } while (usedIds.has(id));
    usedIds.add(id);
    declared.add(key);
    blocks.push({ type: 'define_environment', id, x: 40 + index * 20, y: 40 + index * 20,
      fields: { ENVIRONMENT: environment, NAME: name, VALUE: value } });
  }
  return restored;
}

const knownBlockTypes = new Set<string>([
  'trigger_schedule', 'trigger_file', 'trigger_pipeline', 'trigger_rabbitmqStart', 'trigger_rabbitmqStop',
  'pipeline_read', 'pipeline_write', 'provider_csv', 'provider_excel', 'provider_parquet', 'provider_api', 'provider_postgres', 'provider_rabbitmq',
  'pipeline_csv', 'pipeline_map', 'pipeline_filter', 'pipeline_validateRows', 'pipeline_groupAggregate',
  'pipeline_lookup', 'pipeline_join', 'pipeline_parquet', 'pipeline_parquetInput', 'pipeline_excelInput',
  'pipeline_csvOutput', 'pipeline_excelOutput', 'pipeline_apiInput', 'pipeline_postgresInput',
  'predicate_compare', 'predicate_null', 'predicate_logic', 'predicate_not', 'criteria_end_of_input', 'criteria_manual_stop',
  'value_literal', 'value_concat', 'value_utc', 'value_environment', 'value_current_environment',
  'variables_get', 'variables_set', 'define_environment',
]);

export function compileProvider(block: Blockly.Block, action: 'read' | 'write' | 'reference' = 'read'): DataProvider {
  return compileDataProvider(block, action, { compileText, schemaBefore });
}

function removeUnknownBlocks(blocks: unknown[]): unknown[] {
  return blocks.flatMap(raw => {
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return [];
    const block = raw as Record<string, unknown>;
    if (typeof block.type !== 'string' || !knownBlockTypes.has(block.type)) return [];
    const inputs = block.inputs && typeof block.inputs === 'object' && !Array.isArray(block.inputs)
      ? Object.fromEntries(Object.entries(block.inputs as Record<string, unknown>).flatMap(([name, rawInput]) => {
        if (!rawInput || typeof rawInput !== 'object' || Array.isArray(rawInput)) return [];
        const input = { ...(rawInput as Record<string, unknown>) };
        for (const key of ['block', 'shadow']) {
          const child = input[key];
          if (child && typeof child === 'object' && !Array.isArray(child)) {
            const sanitized = removeUnknownBlocks([child]);
            if (sanitized.length) input[key] = sanitized[0];
            else delete input[key];
          }
        }
        return [[name, input]];
      }))
      : block.inputs;
    const next = block.next && typeof block.next === 'object' && !Array.isArray(block.next)
      ? removeUnknownBlocks([(block.next as Record<string, unknown>).block]).map(child => ({ block: child }))[0]
      : undefined;
    return [{ ...block, ...(inputs === undefined ? {} : { inputs }), ...(next ? { next } : { next: undefined }) }];
  });
}

/** Removes blocks from older/newer workspace formats that this editor cannot instantiate. */
export function sanitizeWorkspaceState(workspaceState: Record<string, unknown>): Record<string, unknown> {
  const restored = structuredClone(workspaceState);
  const serialized = restored.blocks;
  if (!serialized || typeof serialized !== 'object' || Array.isArray(serialized)) return restored;
  const state = serialized as Record<string, unknown>;
  if (Array.isArray(state.blocks)) state.blocks = removeUnknownBlocks(state.blocks);
  return restored;
}

/** Restores persisted trigger definitions into editable Blockly blocks. */
export function restoreTriggerBlocks(workspaceState: Record<string, unknown>, triggers?: PipelineTrigger[]): Record<string, unknown> {
  const restored = sanitizeWorkspaceState(workspaceState);
  const serialized = (restored.blocks ??= { languageVersion: 0, blocks: [] }) as { languageVersion?: number; blocks?: Record<string, unknown>[] };
  serialized.languageVersion ??= 0;
  serialized.blocks ??= [];
  const blocks = serialized.blocks;
  const existing = new Set(blocks.map(block => block.id).filter((id): id is string => typeof id === 'string'));
  for (const trigger of triggers ?? []) {
    if (existing.has(trigger.id)) continue;
    const environment = trigger.environments[0] ?? '';
    const fields = trigger.type === 'schedule' ? { SCHEDULE: trigger.schedule, ENVIRONMENT: environment }
      : trigger.type === 'file' ? { PATH: trigger.path, CHANGE: trigger.change, ENVIRONMENT: environment }
        : trigger.type === 'rabbitmqStart' || trigger.type === 'rabbitmqStop' ? { ENVIRONMENT: environment }
          : { SOURCE_PIPELINE: trigger.sourcePipelineId, SOURCE_ENVIRONMENT: trigger.sourceEnvironment, RESULT: trigger.result, ENVIRONMENT: environment };
    const existingBlock = blocks.find(block => block.id === trigger.id);
    const type = trigger.type === 'schedule' ? 'trigger_schedule' : trigger.type === 'file' ? 'trigger_file'
      : trigger.type === 'rabbitmqStart' ? 'trigger_rabbitmqStart' : trigger.type === 'rabbitmqStop' ? 'trigger_rabbitmqStop'
        : 'trigger_pipeline';
    const provider = trigger.type === 'rabbitmqStart' || trigger.type === 'rabbitmqStop'
      ? { block: serializeProvider(trigger.provider, () => ({ block: { type: 'value_literal', fields: { VALUE: '' } } })) }
      : null;
    const inputs = provider ? { PROVIDER: provider } : {};
    if (existingBlock) {
      existingBlock.type = type;
      existingBlock.fields = fields;
      if (provider) existingBlock.inputs = inputs;
      continue;
    }
    blocks.push({ type,
      id: trigger.id, x: 30 + blocks.length * 30, y: 360 + blocks.length * 30, fields, ...(provider ? { inputs } : {}) });
    existing.add(trigger.id);
  }
  return restored;
}

function compileCriteria(block: Blockly.Block | null, depth: number): ReadCriterion {
  if (!block) return { kind: 'endOfInput' };
  if (depth >= 12) throw new Error('Read criteria cannot exceed 12 levels.');
  if (block.type === 'criteria_end_of_input') return { kind: 'endOfInput' };
  if (block.type === 'criteria_manual_stop') return { kind: 'manualStop' };
  if (block.type === 'predicate_logic') {
    return { kind: 'logical', operator: block.getFieldValue('OP') as 'and' | 'or', children: [
      compileCriteria(block.getInputTargetBlock('LEFT'), depth + 1),
      compileCriteria(block.getInputTargetBlock('RIGHT'), depth + 1),
    ] };
  }
  if (block.type === 'predicate_not')
    return { kind: 'logical', operator: 'not', children: [compileCriteria(block.getInputTargetBlock('VALUE'), depth + 1)] };
  return { kind: 'row', predicate: compilePredicate(block, depth) };
}

function compilePredicate(block: Blockly.Block | null, depth: number): Predicate {
  if (!block) throw new Error('Connect a boolean criterion to every filter and expression socket.');
  if (depth >= 12) throw new Error('Filter expressions cannot exceed 12 levels.');
  switch (block.type) {
    case 'predicate_compare': return { kind: 'compare', column: block.getFieldValue('COLUMN'), operator: block.getFieldValue('OP') as ComparisonOperator, value: block.getFieldValue('VALUE'), ...(block.getInputTargetBlock('COLUMN_EXPRESSION') ? { columnExpression: compileText(block.getInputTargetBlock('COLUMN_EXPRESSION')) } : {}), ...(block.getInputTargetBlock('VALUE_EXPRESSION') ? { valueExpression: compileText(block.getInputTargetBlock('VALUE_EXPRESSION')) } : {}), ...(getBlockData(block).predicate?.operatorVariable ? { operatorVariable: String(getBlockData(block).predicate!.operatorVariable) } : {}) };
    case 'predicate_null': return { kind: 'null', column: block.getFieldValue('COLUMN'), isNull: block.getFieldValue('IS_NULL') === 'TRUE', ...(getBlockData(block).predicate?.isNullVariable ? { isNullVariable: String(getBlockData(block).predicate!.isNullVariable) } : {}) };
    case 'predicate_logic': return { kind: 'logical', operator: block.getFieldValue('OP') as 'and' | 'or', children: [compilePredicate(block.getInputTargetBlock('LEFT'), depth + 1), compilePredicate(block.getInputTargetBlock('RIGHT'), depth + 1)] };
    case 'predicate_not': return { kind: 'logical', operator: 'not', children: [compilePredicate(block.getInputTargetBlock('VALUE'), depth + 1)] };
    default: throw new Error('Unsupported boolean expression.');
  }
}

export function seedWorkspace(workspace: Blockly.Workspace): void {
  Blockly.serialization.workspaces.load({ blocks: { languageVersion: 0, blocks: [{
    type: 'pipeline_read', id: 'csv', x: 30, y: 30,
    inputs: { PROVIDER: { block: { type: 'provider_csv', id: 'csv-provider', fields: { DELIMITER: ',', HEADER: 'TRUE' },
      inputs: { PATH: { block: { type: 'value_literal', fields: { VALUE: 'customers.csv' } } } },
      data: JSON.stringify({ schema: [
        { name: 'id', type: 'int64', nullable: false }, { name: 'name', type: 'string', nullable: false },
        { name: 'age', type: 'int64', nullable: false }, { name: 'country', type: 'string', nullable: false },
      ] }) } } },
    next: { block: { type: 'pipeline_filter', id: 'adults', inputs: { CRITERIA: { block: {
      type: 'predicate_compare', fields: { COLUMN: 'age', OP: 'greaterOrEqual', VALUE: '18' },
    } } }, next: { block: { type: 'pipeline_write', id: 'parquet', inputs: { PROVIDER: { block: { type: 'provider_parquet', id: 'parquet-provider', inputs: { PATH: { block: { type: 'value_literal', fields: { VALUE: 'customers.parquet' } } } } } } } } } } },
  }] } }, workspace);
}

export function definitionToWorkspace(source: Definition, previousWorkspace?: Record<string, unknown>): Record<string, unknown> {
  const definition = upgradeDefinition(source);
  const ids = new Set(definition.steps.flatMap(step => [step.id, ...(step.type === 'read' || step.type === 'write' || (step.type === 'join' || step.type === 'lookup') && step.provider ? [step.provider.id] : [])]));
  let nextId = 0;
  const variableIds = new Map<string, string>();
  const variableId = (name: string) => {
    if (!variableIds.has(name)) variableIds.set(name, `variable-${variableIds.size + 1}`);
    return variableIds.get(name)!;
  };
  const textBlock = (expression: TextExpression): Record<string, unknown> => {
    switch (expression.kind) {
      case 'literal': return { type: 'value_literal', id: expression.id, fields: { VALUE: expression.value } };
      case 'utc': return { type: 'value_utc', id: expression.id, fields: { FORMAT: expression.format }, ...(expression.formatExpression ? { inputs: { FORMAT_EXPRESSION: { block: textBlock(expression.formatExpression) } } } : {}) };
      case 'variable': return { type: 'variables_get', id: expression.id, fields: { VAR: { id: variableId(expression.name) } } };
      case 'environment': return expression.name === 'CURRENT_ENVIRONMENT' ? { type: 'value_current_environment', id: expression.id } : { type: 'value_environment', id: expression.id, fields: { NAME: expression.name } };
      case 'concat': return { type: 'value_concat', id: expression.id, inputs: { LEFT: { block: textBlock(expression.left) }, RIGHT: { block: textBlock(expression.right) } } };
    }
  };
  const predicateBlock = (predicate: Predicate): Record<string, unknown> => {
    const id = () => {
      let candidate: string;
      do { candidate = `predicate-${++nextId}`; } while (ids.has(candidate));
      ids.add(candidate);
      return candidate;
    };
    switch (predicate.kind) {
      case 'compare': return { type: 'predicate_compare', id: id(), data: JSON.stringify({ predicate: { operatorVariable: predicate.operatorVariable ?? '' } }), fields: { COLUMN: predicate.column, OP: predicate.operator, VALUE: predicate.value }, inputs: { ...(predicate.columnExpression ? { COLUMN_EXPRESSION: { block: textBlock(predicate.columnExpression) } } : {}), ...(predicate.valueExpression ? { VALUE_EXPRESSION: { block: textBlock(predicate.valueExpression) } } : {}) } };
      case 'null': return { type: 'predicate_null', id: id(), data: JSON.stringify({ predicate: { isNullVariable: predicate.isNullVariable ?? '' } }), fields: { COLUMN: predicate.column, IS_NULL: predicate.isNull ? 'TRUE' : 'FALSE' } };
      case 'logical':
        if (predicate.operator === 'not' && predicate.children.length === 1)
          return { type: 'predicate_not', id: id(), inputs: { VALUE: { block: predicateBlock(predicate.children[0]) } } };
        if ((predicate.operator === 'and' || predicate.operator === 'or') && predicate.children.length === 2)
          return { type: 'predicate_logic', id: id(), fields: { OP: predicate.operator }, inputs: {
            LEFT: { block: predicateBlock(predicate.children[0]) }, RIGHT: { block: predicateBlock(predicate.children[1]) },
          } };
        throw new Error('Invalid logical expression in definition.');
      default: throw new Error('Unsupported predicate in definition.');
    }
  };
  const criteriaBlock = (criterion: ReadCriterion): Record<string, unknown> => {
    const id = () => {
      let candidate: string;
      do { candidate = `criteria-${++nextId}`; } while (ids.has(candidate));
      ids.add(candidate);
      return candidate;
    };
    switch (criterion.kind) {
      case 'endOfInput': return { type: 'criteria_end_of_input', id: id() };
      case 'manualStop': return { type: 'criteria_manual_stop', id: id() };
      case 'row': return predicateBlock(criterion.predicate);
      case 'logical':
        if (criterion.operator === 'not' && criterion.children.length === 1)
          return { type: 'predicate_not', id: id(), inputs: { VALUE: { block: criteriaBlock(criterion.children[0]) } } };
        if ((criterion.operator === 'and' || criterion.operator === 'or') && criterion.children.length === 2)
          return { type: 'predicate_logic', id: id(), fields: { OP: criterion.operator }, inputs: {
            LEFT: { block: criteriaBlock(criterion.children[0]) }, RIGHT: { block: criteriaBlock(criterion.children[1]) },
          } };
        throw new Error('Invalid logical Read criterion.');
    }
  };
  const blocks = definition.steps.map((step, index): Record<string, unknown> => {
    const block: Record<string, unknown> = { type: `pipeline_${step.type}`, id: step.id };
    if (index === 0) { block.x = 30; block.y = 30; }
    if (step.type === 'read') {
      block.inputs = { PROVIDER: { block: serializeProvider(step.provider, textBlock, step.type) },
        CRITERIA: { block: criteriaBlock(step.criteria ?? { kind: 'endOfInput' }) } };
      block.data = JSON.stringify({
        ...(step.maxRecords ? { maxRecords: step.maxRecords } : {}),
        ...(step.batchSize ? { batchSize: step.batchSize } : {}),
        ...(step.maxBatchIntervalMilliseconds && step.maxBatchIntervalMilliseconds !== 1000
          ? { maxBatchIntervalMilliseconds: step.maxBatchIntervalMilliseconds } : {}),
      });
    }
    else if (step.type === 'write') block.inputs = { PROVIDER: { block: serializeProvider(step.provider, textBlock, step.type) } };
    else if (step.type === 'map') block.data = JSON.stringify({ mappings: step.mappings });
    else if (step.type === 'filter') block.inputs = { CRITERIA: { block: predicateBlock(step.criteria) } };
    else if (step.type === 'validateRows') {
      block.inputs = { CRITERIA: { block: predicateBlock(step.rules[0].criteria) } };
      block.data = JSON.stringify({ ruleName: step.rules[0].name, onInvalid: step.onInvalid });
    }
    else if (step.type === 'groupAggregate') block.data = JSON.stringify({ groupBy: step.groupBy, aggregations: step.aggregations, maxGroups: step.maxGroups,
      ...(step.mode === 'running' ? { aggregateMode: 'running' } : {}) });
    else if (step.type === 'lookup') {
      if (!step.provider) throw new Error('Lookup is missing its provider.');
      block.inputs = { PROVIDER: { block: serializeProvider(step.provider, textBlock) } };
      block.data = JSON.stringify({ key: step.key, lookupKey: step.lookupKey, columns: step.columns, onMissing: step.onMissing });
    }
    else if (step.type === 'join') {
      if (!step.provider) throw new Error('Join is missing its provider.');
      block.inputs = { PROVIDER: { block: serializeProvider(step.provider, textBlock) } };
      block.data = JSON.stringify({ keys: step.keys, joinColumns: step.columns, joinType: step.joinType });
    }
    return block;
  });
  for (let index = blocks.length - 2; index >= 0; index--) blocks[index].next = { block: blocks[index + 1] };
  const previous = previousWorkspace ? sanitizeWorkspaceState(previousWorkspace) : null;
  const serializedPrevious = previous?.blocks;
  const previousBlocks = serializedPrevious && typeof serializedPrevious === 'object' && !Array.isArray(serializedPrevious) &&
    Array.isArray((serializedPrevious as Record<string, unknown>).blocks)
    ? (serializedPrevious as { blocks: Record<string, unknown>[] }).blocks : [];
  const positions = new Map<string, { x: number; y: number }>();
  const collectPositions = (raw: unknown) => {
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return;
    const item = raw as Record<string, unknown>;
    if (typeof item.id === 'string' && typeof item.x === 'number' && typeof item.y === 'number') positions.set(item.id, { x: item.x, y: item.y });
    if (item.next && typeof item.next === 'object' && !Array.isArray(item.next)) collectPositions((item.next as Record<string, unknown>).block);
    if (item.inputs && typeof item.inputs === 'object' && !Array.isArray(item.inputs))
      for (const input of Object.values(item.inputs as Record<string, unknown>)) if (input && typeof input === 'object' && !Array.isArray(input)) {
        const connection = input as Record<string, unknown>;
        collectPositions(connection.block);
        collectPositions(connection.shadow);
      }
  };
  previousBlocks.forEach(collectPositions);
  for (const block of blocks) if (typeof block.id === 'string' && positions.has(block.id)) Object.assign(block, positions.get(block.id));
  const surroundingBlocks = previousBlocks.filter(block => typeof block.type === 'string' &&
    (block.type.startsWith('trigger_') || block.type === 'define_environment'));
  const variables = (definition.variables ?? []).map((variable, index) => ({
    type: 'variables_set', x: 400, y: 30 + index * 80, fields: { VAR: { id: variableId(variable.name) } }, inputs: { VALUE: { block: textBlock(variable.value) } },
  }));
  return { variables: [...variableIds].map(([name, id]) => ({ name, id })), blocks: { languageVersion: 0, blocks: [
    ...blocks.slice(0, 1), ...variables, ...surroundingBlocks,
  ] } };
}
