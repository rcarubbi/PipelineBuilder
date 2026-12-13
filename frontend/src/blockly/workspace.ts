import { isTriggerProviderBlockType, providerBlockTypes } from '../pipeline/providers';
import { validateRabbitTrigger, validateRunningAggregation } from '../pipeline/rules';
import * as Blockly from 'blockly/core';
import 'blockly/blocks';
import * as En from 'blockly/msg/en';
import { type Column, type DataProvider, type Definition, type Mapping, type Predicate, type ReadCriterion, type Step, type ComparisonOperator, type TextExpression, type Aggregation, type PipelineTrigger } from '../pipeline/types';
import { stepCompilers } from './stepCompilers';
import { blockDefinitions, createRestoreContext, restoreStepBlock, triggerBlockTypes } from './blocks';
import { textToBlock } from './blocks/values';
import { getBlockData } from './blockData';
import { compileDataProvider, serializeProvider } from './providerAuthoring';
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
Blockly.Extensions.register('utc_format_shadow', function () {
  this.getInput('FORMAT')?.connection?.setShadowState({
    type: 'value_literal',
    fields: { VALUE: 'yyyyMMdd_HHmmss' },
  });
});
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
Blockly.common.defineBlocksWithJsonArray(blockDefinitions);

export const toolbox = {
  kind: 'categoryToolbox', contents: [
    { kind: 'category', name: 'Triggers', colour: '45', contents: ['trigger_schedule', 'trigger_file', 'trigger_pipeline', 'trigger_reactiveStart', 'trigger_reactiveStop'].map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Actions', colour: '230', contents: ['pipeline_read', 'pipeline_map', 'pipeline_filter', 'pipeline_validateRows', 'pipeline_groupAggregate', 'pipeline_lookup', 'pipeline_join', 'pipeline_write'].map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Data providers', colour: '165', contents: providerBlockTypes().map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Criteria', colour: '285', contents: ['predicate_compare', 'predicate_logic', 'predicate_not', 'predicate_null', 'criteria_end_of_input', 'criteria_manual_stop'].map(type => ({ kind: 'block', type })) },
    { kind: 'category', name: 'Values', colour: '160', contents: ['value_literal', 'value_concat', 'value_utc', 'value_current_environment', 'value_environment', 'value_secret', 'define_environment', 'define_environment_variable', 'define_secret'].map(type => ({ kind: 'block', type })) },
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
    if (triggerBlockTypes.includes(block.type)) {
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

export function compileWorkspace(workspace: Blockly.Workspace): Definition {
  const roots = workspace.getTopBlocks(false);
  const secrets = roots.filter(block => block.type === 'define_secret').map(block => staticText(block.getInputTargetBlock('NAME'), 'Secret name').trim());
  const inputTypes = ['pipeline_read'];
  const pipelines = roots.filter(block => inputTypes.includes(block.type));
  if (pipelines.length !== 1 || roots.some(block => ![...inputTypes, ...triggerBlockTypes, 'define_environment', 'define_environment_variable', 'define_secret', 'variables_set'].includes(block.type))) throw new Error('Connect all blocks into one pipeline chain starting with an input, and keep triggers separate.');
  for (const root of roots.filter(block => block.type === 'variables_set'))
    for (let block: Blockly.Block | null = root; block; block = block.getNextBlock())
      if (block.type !== 'variables_set') throw new Error('Only variable assignments can be connected together.');
  compileEnvironments(workspace);
  const steps: Step[] = [];
  let block: Blockly.Block | null = pipelines[0];
  while (block) {
    const compile = stepCompilers[block.type];
    if (!compile) throw new Error(`Unsupported block '${block.type}'.`);
    compile(block, steps, { compileProvider, compileCriteria, compilePredicate });
    block = block.getNextBlock();
  }
  const variables = compileVariables(workspace);
  if (steps.length > 100 || steps.at(-1)?.type !== 'write') throw new Error('Finish the chain with an output (maximum 100 steps).');
  validateRunningAggregation(steps);
  if (secrets.some(name => !/^[A-Za-z0-9_]{1,128}$/.test(name)) || new Set(secrets).size !== secrets.length)
    throw new Error('Secret names must be unique and contain only letters, numbers, and underscores.');
  return { formatVersion: 1, steps, variables, ...(secrets.length ? { secretNames: secrets } : {}) };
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
        const pathExpression = compileText(block.getInputTargetBlock('PATH'));
        const path = pathExpression.kind === 'literal' ? pathExpression.value : '';
        if (!path.trim() && pathExpression.kind === 'literal') throw new Error('Enter a file path for every file trigger.');
        return [{ id: block.id, type: 'file', path, ...(pathExpression.kind !== 'literal' ? { pathExpression } : {}),
          change: block.getFieldValue('CHANGE') as 'added' | 'updated', environments: targetEnvironment(block) }];
      }
      if (block.type === 'trigger_pipeline') {
        const sourcePipelineId = (block.getFieldValue('SOURCE_PIPELINE') as string).trim();
        const sourceEnvironment = (block.getFieldValue('SOURCE_ENVIRONMENT') as string).trim();
        if (!sourcePipelineId || !sourceEnvironment) throw new Error('Select a source pipeline and environment for every completion trigger.');
        return [{ id: block.id, type: 'pipeline', sourcePipelineId, sourceEnvironment, result: block.getFieldValue('RESULT') as 'Success' | 'Error', environments: targetEnvironment(block) }];
      }
      if (block.type === 'trigger_reactiveStart' || block.type === 'trigger_reactiveStop') {
        const providerBlock = block.getInputTargetBlock('PROVIDER');
        const triggerKind = block.type === 'trigger_reactiveStart' ? 'start' : 'stop';
        if (!providerBlock || !isTriggerProviderBlockType(providerBlock.type, triggerKind))
          throw new Error('Connect a provider with the matching trigger capability to every reactive trigger.');
        const provider = compileProvider(providerBlock, block.type === 'trigger_reactiveStop' ? 'write' : 'read');
        if (provider.providerType === 'rabbitmq') validateRabbitTrigger(block.type === 'trigger_reactiveStart' ? 'start' : 'stop', provider);
        return [block.type === 'trigger_reactiveStart'
          ? { id: block.id, type: 'reactiveStart', provider, environments: targetEnvironment(block) }
          : { id: block.id, type: 'reactiveStop', provider, environments: targetEnvironment(block) }];
      }
      return [];
    });
  const fileWatches = new Set<string>();
  for (const trigger of triggers) {
    if (trigger.type !== 'file') continue;
    const normalizedPath = trigger.pathExpression
      ? JSON.stringify(trigger.pathExpression, (property, value) => property === 'id' ? undefined : value)
      : trigger.path.replaceAll('\\', '/').replace(/^\/+|\/+$/g, '').toLowerCase();
    const key = `${trigger.change}:${normalizedPath}`;
    if (fileWatches.has(key)) throw new Error(`File trigger '${trigger.path}' (${trigger.change}) is duplicated.`);
    fileWatches.add(key);
  }
  return triggers;
}

function compileVariables(workspace: Blockly.Workspace): NonNullable<Definition['variables']> {
  const assignments = workspace.getAllBlocks(false).filter(block => block.type === 'variables_set');
  const variables = [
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
      case 'environment': {
        const name = evaluate(expression.name, depth + 1);
        if (name === 'CURRENT_ENVIRONMENT') return environment;
        return environments[environment]?.[name] ?? throwMissing(name);
      }
      case 'variable': {
        const definition = variables.get(expression.name);
        if (!definition || active.has(expression.name)) throw new Error(`Missing or circular pipeline variable '${expression.name}'.`);
        active.add(expression.name);
        try { return evaluate(definition, depth + 1); } finally { active.delete(expression.name); }
      }
      case 'secret': return `\${secret.${evaluate(expression.name, depth + 1)}}`;
      case 'utc': {
        const format = evaluate(expression.format, depth + 1);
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
    case 'value_literal': {
      const value = String(block.getFieldValue('VALUE'));
      if (/\$\{(?:secret|env|var)\.[^{}]*\}/.test(value))
        throw new Error('Use Environment Variable, Secret, or variable value blocks instead of textual references.');
      return { kind: 'literal', id, value };
    }
    case 'value_concat': return { kind: 'concat', id, left: compileText(block.getInputTargetBlock('LEFT'), depth + 1), right: compileText(block.getInputTargetBlock('RIGHT'), depth + 1) };
    case 'value_utc': return { kind: 'utc', id, format: compileText(block.getInputTargetBlock('FORMAT'), depth + 1) };
    case 'value_current_environment': return { kind: 'environment', id, name: { kind: 'literal', id: `${id}-name`, value: 'CURRENT_ENVIRONMENT' } };
    case 'variables_get': return { kind: 'variable', id, name: variableName(block) };
    case 'value_environment': return { kind: 'environment', id, name: compileText(block.getInputTargetBlock('NAME'), depth + 1) };
    case 'value_secret': {
      return { kind: 'secret', id, name: compileText(block.getInputTargetBlock('NAME'), depth + 1) };
    }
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
  const blocks = workspace.getTopBlocks(false);
  for (const block of blocks.filter(b => b.type === 'define_environment')) {
    const environment = staticText(block.getInputTargetBlock('NAME'), 'Environment name').trim();
    if (!environment) throw new Error('Environment names are required.');
    if (Object.hasOwn(result, environment)) throw new Error(`Duplicate environment '${environment}'.`);
    result[environment] = Object.create(null);
  }
  for (const block of blocks.filter(b => b.type === 'define_environment_variable')) {
    const environment = staticText(block.getInputTargetBlock('ENVIRONMENT'), 'Environment name').trim();
    const name = staticText(block.getInputTargetBlock('NAME'), 'Environment variable name').trim();
    const value = staticText(block.getInputTargetBlock('VALUE'), 'Environment variable value');
    if (!environment || !name) throw new Error('Environment and variable names are required.');
    const values = result[environment];
    if (!values) throw new Error(`Define environment '${environment}' before its variables.`);
    if (Object.hasOwn(values, name)) throw new Error(`Duplicate environment variable '${name}' in '${environment}'.`);
    values[name] = value;
  }
  return result;
}

function staticText(block: Blockly.Block | null, label: string): string {
  const expression = compileText(block);
  const evaluate = (value: TextExpression): string => {
    if (value.kind === 'literal') return value.value;
    if (value.kind === 'concat') return evaluate(value.left) + evaluate(value.right);
    throw new Error(`${label} must use only Text and Join blocks.`);
  };
  return evaluate(expression);
}

/** Restores environment values into editable Blockly declaration blocks. */
export function restoreEnvironmentBlocks(
  workspaceState: Record<string, unknown>,
  environments: Record<string, Record<string, string>>,
  secretNames: string[] = [],
): Record<string, unknown> {
  const restored = structuredClone(workspaceState);
  const serializedBlocks = (restored.blocks ??= { languageVersion: 0, blocks: [] }) as { languageVersion?: number; blocks?: Record<string, unknown>[] };
  serializedBlocks.languageVersion ??= 0;
  serializedBlocks.blocks ??= [];
  const blocks = serializedBlocks.blocks;
  const serializedText = (raw: unknown): string | null => {
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return null;
    const block = raw as Record<string, unknown>;
    if (block.type === 'value_literal') {
      const fields = block.fields as Record<string, unknown> | undefined;
      return typeof fields?.VALUE === 'string' ? fields.VALUE : null;
    }
    if (block.type === 'value_concat') {
      const inputs = block.inputs as Record<string, { block?: unknown }> | undefined;
      const left = serializedText(inputs?.LEFT?.block);
      const right = serializedText(inputs?.RIGHT?.block);
      return left === null || right === null ? null : left + right;
    }
    return null;
  };
  const inputText = (block: Record<string, unknown>, input: string) => {
    const inputs = block.inputs as Record<string, { block?: unknown }> | undefined;
    return serializedText(inputs?.[input]?.block);
  };
  const declaredEnvironments = new Set(blocks.filter(block => block.type === 'define_environment')
    .map(block => inputText(block, 'NAME')).filter((name): name is string => name !== null));
  const declaredVariables = new Set(blocks.filter(block => block.type === 'define_environment_variable')
    .map(block => `${inputText(block, 'ENVIRONMENT')}\0${inputText(block, 'NAME')}`));
  const declaredSecrets = new Set(blocks.filter(block => block.type === 'define_secret')
    .map(block => inputText(block, 'NAME')).filter((name): name is string => name !== null));
  const usedIds = new Set(blocks.map(block => block.id).filter((id): id is string => typeof id === 'string'));
  let index = 0;
  for (const [environment, values] of Object.entries(environments)) {
    if (!declaredEnvironments.has(environment)) {
      let id: string;
      do { id = `restored-environment-${++index}`; } while (usedIds.has(id));
      usedIds.add(id);
      blocks.push({ type: 'define_environment', id, x: 30 + (index % 3) * 300, y: 30 + Math.floor(index / 3) * 80,
        inputs: { NAME: { block: { type: 'value_literal', fields: { VALUE: environment } } } } });
      declaredEnvironments.add(environment);
    }
    for (const [name, value] of Object.entries(values)) {
    const key = `${environment}\0${name}`;
    if (declaredVariables.has(key)) continue;
    let id: string;
    do { id = `restored-environment-${++index}`; } while (usedIds.has(id));
    usedIds.add(id);
    declaredVariables.add(key);
    blocks.push({ type: 'define_environment_variable', id, x: 30 + (index % 3) * 300, y: 30 + Math.floor(index / 3) * 80,
      inputs: {
        ENVIRONMENT: { block: { type: 'value_literal', fields: { VALUE: environment } } },
        NAME: { block: { type: 'value_literal', fields: { VALUE: name } } },
        VALUE: { block: { type: 'value_literal', fields: { VALUE: value } } },
      } });
    }
  }
  for (const name of secretNames) {
    if (declaredSecrets.has(name)) continue;
    let id: string;
    do { id = `restored-secret-${++index}`; } while (usedIds.has(id));
    usedIds.add(id);
    declaredSecrets.add(name);
    blocks.push({ type: 'define_secret', id,
      inputs: { NAME: { block: { type: 'value_literal', fields: { VALUE: name } } } } });
  }
  arrangeDeclarationsAbovePipeline(blocks);
  return restored;
}

function arrangeDeclarationsAbovePipeline(blocks: Record<string, unknown>[]): void {
  const declarations = blocks.filter(block => ['define_environment', 'define_environment_variable', 'define_secret'].includes(String(block.type)));
  declarations.forEach((block, index) => {
    block.x = 30 + (index % 3) * 300;
    block.y = 30 + Math.floor(index / 3) * 80;
  });
  const pipelineY = Math.max(300, 110 + Math.ceil(declarations.length / 3) * 80);
  const firstStep = blocks.find(block => typeof block.type === 'string' && String(block.type).startsWith('pipeline_'));
  if (firstStep) firstStep.y = pipelineY;
}

export function compileProvider(block: Blockly.Block, action: 'read' | 'write' | 'reference' = 'read'): DataProvider {
  return compileDataProvider(block, action, { compileText, schemaBefore });
}

/** Restores persisted trigger definitions into editable Blockly blocks. */
export function restoreTriggerBlocks(workspaceState: Record<string, unknown>, triggers?: PipelineTrigger[]): Record<string, unknown> {
  const restored = structuredClone(workspaceState);
  const serialized = (restored.blocks ??= { languageVersion: 0, blocks: [] }) as { languageVersion?: number; blocks?: Record<string, unknown>[] };
  serialized.languageVersion ??= 0;
  serialized.blocks ??= [];
  const blocks = serialized.blocks;
  const existing = new Set(blocks.map(block => block.id).filter((id): id is string => typeof id === 'string'));
  for (const trigger of triggers ?? []) {
    if (existing.has(trigger.id)) continue;
    const environment = trigger.environments[0] ?? '';
    const fields = trigger.type === 'schedule' ? { SCHEDULE: trigger.schedule, ENVIRONMENT: environment }
      : trigger.type === 'file' ? { CHANGE: trigger.change, ENVIRONMENT: environment }
        : trigger.type === 'reactiveStart' || trigger.type === 'reactiveStop' ? { ENVIRONMENT: environment }
          : { SOURCE_PIPELINE: trigger.sourcePipelineId, SOURCE_ENVIRONMENT: trigger.sourceEnvironment, RESULT: trigger.result, ENVIRONMENT: environment };
    const existingBlock = blocks.find(block => block.id === trigger.id);
    const type = trigger.type === 'schedule' ? 'trigger_schedule' : trigger.type === 'file' ? 'trigger_file'
      : trigger.type === 'reactiveStart' ? 'trigger_reactiveStart' : trigger.type === 'reactiveStop' ? 'trigger_reactiveStop'
        : 'trigger_pipeline';
    const provider = trigger.type === 'reactiveStart' || trigger.type === 'reactiveStop'
      ? { block: serializeProvider(trigger.provider, () => ({ block: { type: 'value_literal', fields: { VALUE: '' } } }),
        trigger.type === 'reactiveStop' ? 'write' : 'read') }
      : null;
    const variableId = (name: string) => {
      const variables = restored.variables as { name?: string; id?: string }[] | undefined;
      return variables?.find(variable => variable.name === name)?.id ?? `missing-variable-${name}`;
    };
    const filePathExpression = trigger.type === 'file' && !trigger.pathExpression
      ? /^\$\{(secret|env|var)\.([A-Za-z_][A-Za-z0-9_]*)\}$/.exec(trigger.path)
      : null;
    const pathExpression: TextExpression = trigger.type !== 'file' ? { kind: 'literal', id: '', value: '' }
      : trigger.pathExpression ?? (filePathExpression
          ? filePathExpression[1] === 'secret' ? { kind: 'secret', id: `${trigger.id}-path`, name: { kind: 'literal', id: `${trigger.id}-path-name`, value: filePathExpression[2] } }
            : filePathExpression[1] === 'var' ? { kind: 'variable', id: `${trigger.id}-path`, name: filePathExpression[2] }
              : { kind: 'environment', id: `${trigger.id}-path`, name: { kind: 'literal', id: `${trigger.id}-path-name`, value: filePathExpression[2] } }
        : { kind: 'literal', id: `${trigger.id}-path`, value: trigger.path });
    const inputs = provider ? { PROVIDER: provider } : trigger.type === 'file'
      ? { PATH: { block: textToBlock(pathExpression, variableId) } } : {};
    if (existingBlock) {
      existingBlock.type = type;
      existingBlock.fields = fields;
      if (provider || trigger.type === 'file') existingBlock.inputs = inputs;
      continue;
    }
    blocks.push({ type,
      id: trigger.id, x: 30 + blocks.length * 30, y: 360 + blocks.length * 30, fields, ...(provider || trigger.type === 'file' ? { inputs } : {}) });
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
    case 'predicate_compare': {
      const columnExpression = compileText(block.getInputTargetBlock('COLUMN'));
      const valueExpression = compileText(block.getInputTargetBlock('VALUE'));
      return { kind: 'compare', column: columnExpression.kind === 'literal' ? columnExpression.value : '',
        operator: block.getFieldValue('OP') as ComparisonOperator,
        value: valueExpression.kind === 'literal' ? valueExpression.value : '',
        ...(columnExpression.kind !== 'literal' ? { columnExpression } : {}),
        ...(valueExpression.kind !== 'literal' ? { valueExpression } : {}),
        ...(getBlockData(block).predicate?.operatorVariable ? { operatorVariable: String(getBlockData(block).predicate!.operatorVariable) } : {}) };
    }
    case 'predicate_null': {
      const columnExpression = compileText(block.getInputTargetBlock('COLUMN'));
      return { kind: 'null', column: columnExpression.kind === 'literal' ? columnExpression.value : '',
        ...(columnExpression.kind !== 'literal' ? { columnExpression } : {}),
        isNull: block.getFieldValue('IS_NULL') === 'TRUE',
        ...(getBlockData(block).predicate?.isNullVariable ? { isNullVariable: String(getBlockData(block).predicate!.isNullVariable) } : {}) };
    }
    case 'predicate_logic': return { kind: 'logical', operator: block.getFieldValue('OP') as 'and' | 'or', children: [compilePredicate(block.getInputTargetBlock('LEFT'), depth + 1), compilePredicate(block.getInputTargetBlock('RIGHT'), depth + 1)] };
    case 'predicate_not': return { kind: 'logical', operator: 'not', children: [compilePredicate(block.getInputTargetBlock('VALUE'), depth + 1)] };
    default: throw new Error('Unsupported boolean expression.');
  }
}

export function seedWorkspace(workspace: Blockly.Workspace): void {
  Blockly.serialization.workspaces.load({ blocks: { languageVersion: 0, blocks: [{
    type: 'pipeline_read', id: 'csv', x: 30, y: 30,
    inputs: { PROVIDER: { block: { type: 'provider_csv', id: 'csv-provider', fields: { HEADER: 'TRUE' },
      inputs: { PATH: { block: { type: 'value_literal', fields: { VALUE: 'customers.csv' } } },
        DELIMITER: { block: { type: 'value_literal', fields: { VALUE: ',' } } } },
      data: JSON.stringify({ schema: [
        { name: 'id', type: 'int64', nullable: false }, { name: 'name', type: 'string', nullable: false },
        { name: 'age', type: 'int64', nullable: false }, { name: 'country', type: 'string', nullable: false },
      ] }) } } },
    next: { block: { type: 'pipeline_filter', id: 'adults', inputs: { CRITERIA: { block: {
      type: 'predicate_compare', fields: { OP: 'greaterOrEqual' }, inputs: {
        COLUMN: { block: { type: 'value_literal', fields: { VALUE: 'age' } } },
        VALUE: { block: { type: 'value_literal', fields: { VALUE: '18' } } },
      },
    } } }, next: { block: { type: 'pipeline_write', id: 'parquet', inputs: { PROVIDER: { block: { type: 'provider_parquet', id: 'parquet-provider', inputs: { PATH: { block: { type: 'value_literal', fields: { VALUE: 'customers.parquet' } } } } } } } } } } },
  }] } }, workspace);
}

export function definitionToWorkspace(definition: Definition, previousWorkspace?: Record<string, unknown>): Record<string, unknown> {
  const { ctx, variableIds, variableId } = createRestoreContext(definition);
  const blocks = definition.steps.map((step, index): Record<string, unknown> => {
    const block: Record<string, unknown> = { type: `pipeline_${step.type}`, id: step.id };
    if (index === 0) { block.x = 30; block.y = 300; }
    restoreStepBlock(step, block, ctx);
    return block;
  });
  for (let index = blocks.length - 2; index >= 0; index--) blocks[index].next = { block: blocks[index + 1] };
  const serializedPrevious = previousWorkspace?.blocks;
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
  const applyPositions = (raw: unknown) => {
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return;
    const item = raw as Record<string, unknown>;
    if (typeof item.id === 'string' && positions.has(item.id)) Object.assign(item, positions.get(item.id));
    if (item.next && typeof item.next === 'object' && !Array.isArray(item.next)) applyPositions((item.next as Record<string, unknown>).block);
    if (item.inputs && typeof item.inputs === 'object' && !Array.isArray(item.inputs))
      for (const input of Object.values(item.inputs as Record<string, unknown>)) if (input && typeof input === 'object' && !Array.isArray(input)) {
        const connection = input as Record<string, unknown>;
        applyPositions(connection.block);
        applyPositions(connection.shadow);
      }
  };
  blocks.forEach(applyPositions);
  const surroundingBlocks = previousBlocks.filter(block => typeof block.type === 'string' &&
    (block.type.startsWith('trigger_') || block.type === 'define_environment' || block.type === 'define_environment_variable'));
  const variables = (definition.variables ?? []).map((variable, index) => ({
    type: 'variables_set', x: 400, y: 30 + index * 80, fields: { VAR: { id: variableId(variable.name) } }, inputs: { VALUE: { block: ctx.textBlock(variable.value) } },
  }));
  const secrets = (definition.secretNames ?? []).map((name, index) => ({
    type: 'define_secret', id: `secret-${index + 1}`, x: 30, y: 30 + (variables.length + index) * 80,
    inputs: { NAME: { block: { type: 'value_literal', fields: { VALUE: name } } } },
  }));
  const existingSecretBlocks = surroundingBlocks.filter(block => block.type === 'define_secret');
  const declarations = existingSecretBlocks.length ? existingSecretBlocks : secrets;
  const restoredBlocks = [
    ...blocks.slice(0, 1), ...variables, ...surroundingBlocks.filter(block => block.type !== 'define_secret'), ...declarations,
  ];
  arrangeDeclarationsAbovePipeline(restoredBlocks);
  return { variables: [...variableIds].map(([name, id]) => ({ name, id })), blocks: { languageVersion: 0, blocks: restoredBlocks } };
}
