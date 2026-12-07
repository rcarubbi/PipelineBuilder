import type { Workspace } from 'blockly/core';
import type { Column, DataProvider, Definition, PipelineDocument, PipelineTrigger, Step } from './types';
import { upgradeDefinition } from './upgrade';

type WorkspaceTools = Pick<typeof import('../blockly/workspace'),
  'definitionToWorkspace' | 'restoreEnvironmentBlocks' | 'restoreTriggerBlocks' |
  'compileEnvironments' | 'saveWorkspace' | 'compileWorkspace' | 'compileTriggers'>;
export type PipelineDraftSnapshot = Pick<PipelineDocument, 'name' | 'workspace' | 'environments'>;

export function restoreDesignerWorkspace(document: PipelineDocument, tools: WorkspaceTools) {
  const needsUpgrade = document.definition.formatVersion === 1;
  const workspace = needsUpgrade
    ? tools.definitionToWorkspace(document.definition, document.workspace)
    : document.workspace;
  return {
    needsUpgrade,
    workspace: tools.restoreTriggerBlocks(tools.restoreEnvironmentBlocks(workspace, document.environments), document.triggers),
  };
}

export function readPipelineDraft(name: string, workspace: Workspace, environment: string, tools: WorkspaceTools): PipelineDraftSnapshot {
  const environments = tools.compileEnvironments(workspace);
  if (Object.keys(environments).length === 0) environments[environment] = {};
  return { name, workspace: tools.saveWorkspace(workspace), environments };
}

export function compilePipelineDocument(draft: PipelineDraftSnapshot, workspace: Workspace, tools: WorkspaceTools): PipelineDocument {
  return { ...draft, definition: tools.compileWorkspace(workspace), triggers: tools.compileTriggers(workspace) };
}

const maxImportBytes = 1024 * 1024;
const isRecord = (value: unknown): value is Record<string, unknown> => !!value && typeof value === 'object' && !Array.isArray(value);

function normalizedColumn(value: unknown): Column {
  if (!isRecord(value)) throw new Error('Definition contains an invalid column.');
  return { ...value, nullable: value.nullable ?? false, precision: value.precision ?? 18, scale: value.scale ?? 2 } as Column;
}

function normalizeDefinition(value: unknown): Definition {
  if (!isRecord(value) || ![1, 2].includes(Number(value.formatVersion)) || !Array.isArray(value.steps))
    throw new Error('Definition must use a supported format version and contain steps.');
  const normalizeProvider = (raw: unknown): DataProvider => {
    if (!isRecord(raw) || typeof raw.id !== 'string' || typeof raw.providerType !== 'string') throw new Error('Definition contains an invalid data provider.');
    const provider = { ...raw };
    if ('path' in provider) Object.assign(provider, typeof provider.path === 'string' && provider.pathExpression === undefined
      ? { path: 'expression', pathExpression: { kind: 'literal', id: `${provider.id}-path`, value: provider.path } } : {});
    if (provider.schema !== undefined) {
      if (!Array.isArray(provider.schema)) throw new Error('Data provider schema must be an array.');
      provider.schema = provider.schema.map(normalizedColumn);
    }
    if (provider.providerType === 'csv' && typeof provider.delimiter !== 'string') provider.delimiter = ',';
    if ((provider.providerType === 'csv' || provider.providerType === 'excel') && typeof provider.hasHeader !== 'boolean') provider.hasHeader = true;
    if (provider.providerType === 'excel' && typeof provider.sheet !== 'string') provider.sheet = 'Sheet1';
    if (provider.providerType === 'api') {
      for (const field of ['dataPath', 'username', 'password', 'token', 'apiKeyName', 'apiKey', 'oauthTokenUrl', 'clientId', 'clientSecret', 'scope', 'nextPath', 'body'])
        if (typeof provider[field] !== 'string') provider[field] = '';
      if (typeof provider.method !== 'string') provider.method = 'GET';
      if (typeof provider.format !== 'string') provider.format = 'auto';
      if (typeof provider.authentication !== 'string') provider.authentication = 'none';
      if (typeof provider.useLinkHeader !== 'boolean') provider.useLinkHeader = false;
      if (provider.headers === undefined) provider.headers = {};
    }
    if (provider.providerType === 'rabbitmq') {
      if (typeof provider.idleTimeoutMilliseconds !== 'number') provider.idleTimeoutMilliseconds = 5000;
      if (typeof provider.acknowledgmentMode !== 'string') provider.acknowledgmentMode = 'AfterDownstreamCommit';
      if (typeof provider.invalidMessageBehavior !== 'string') provider.invalidMessageBehavior = 'Fail';
      if (typeof provider.sslEnabled !== 'boolean') provider.sslEnabled = false;
      if (typeof provider.publishUpdateEvents !== 'boolean') provider.publishUpdateEvents = false;
    }
    if (typeof provider.providerType !== 'string' || !['csv', 'excel', 'parquet', 'api', 'postgres', 'rabbitmq'].includes(provider.providerType)) throw new Error('Definition contains an unsupported data provider.');
    return provider as unknown as DataProvider;
  };
  const steps = value.steps.map((raw): Step => {
    if (!isRecord(raw) || typeof raw.id !== 'string') throw new Error('Definition contains an invalid step.');
    const path = (step: Record<string, unknown>) => typeof step.path === 'string' && step.pathExpression === undefined
      ? { path: 'expression', pathExpression: { kind: 'literal', id: `${step.id}-path`, value: step.path } }
      : {};
    if ((raw.type === 'read' || raw.type === 'write') && raw.provider !== undefined) {
      const step: Record<string, unknown> = { ...raw, provider: normalizeProvider(raw.provider) };
      if (raw.type === 'read' && raw.criteria === undefined) step.criteria = { kind: 'endOfInput' };
      return step as Step;
    }
    if ((raw.type === 'lookup' || raw.type === 'join') && raw.provider !== undefined) {
      const step: Record<string, unknown> = { ...raw, provider: normalizeProvider(raw.provider) };
      if (Array.isArray(raw.columns)) step.columns = raw.columns.map(item => {
        if (!isRecord(item)) throw new Error('Definition contains an invalid output mapping.');
        return { ...item, target: normalizedColumn(item.target) };
      });
      if (Array.isArray(raw.keys)) step.keys = raw.keys;
      return step as unknown as Step;
    }
    if (raw.type === 'csv' && Array.isArray(raw.schema))
      return { ...raw, ...path(raw), delimiter: raw.delimiter ?? ',', hasHeader: raw.hasHeader ?? true, schema: raw.schema.map(normalizedColumn) } as Step;
    if ((raw.type === 'parquetInput' || raw.type === 'excelInput') && Array.isArray(raw.schema))
      return { ...raw, ...path(raw), ...(raw.type === 'excelInput' ? { hasHeader: raw.hasHeader ?? true } : {}), schema: raw.schema.map(normalizedColumn) } as Step;
    if (raw.type === 'apiInput' && Array.isArray(raw.schema))
      return { ...raw, schema: raw.schema.map(normalizedColumn) } as Step;
    if (raw.type === 'postgresInput' && Array.isArray(raw.schema))
      return { ...raw, schema: raw.schema.map(normalizedColumn) } as Step;
    if (raw.type === 'map' && Array.isArray(raw.mappings))
      return { ...raw, mappings: raw.mappings.map(mapping => {
        if (!isRecord(mapping)) throw new Error('Definition contains an invalid mapping.');
        return { ...mapping, target: normalizedColumn(mapping.target), format: mapping.format ?? null };
      }) } as Step;
    if (raw.type === 'validateRows' && Array.isArray(raw.rules)) return raw as unknown as Step;
    if (raw.type === 'groupAggregate' && Array.isArray(raw.aggregations))
      return { ...raw, aggregations: raw.aggregations.map(item => {
        if (!isRecord(item)) throw new Error('Definition contains an invalid aggregation.');
        return { ...item, target: normalizedColumn(item.target) };
      }) } as unknown as Step;
    if (raw.type === 'lookup' && Array.isArray(raw.schema) && Array.isArray(raw.columns))
      return { ...raw, ...path(raw), schema: raw.schema.map(normalizedColumn), columns: raw.columns.map(item => {
        if (!isRecord(item)) throw new Error('Definition contains an invalid lookup mapping.');
        return { ...item, target: normalizedColumn(item.target) };
      }), delimiter: raw.delimiter ?? ',' } as unknown as Step;
    if (raw.type === 'join' && Array.isArray(raw.rightSchema) && Array.isArray(raw.columns))
      return { ...raw, ...path(raw), rightSchema: raw.rightSchema.map(normalizedColumn),
        columns: raw.columns.map(item => {
          if (!isRecord(item)) throw new Error('Definition contains an invalid join mapping.');
          return { ...item, target: normalizedColumn(item.target) };
        }), delimiter: raw.delimiter ?? ',', hasHeader: raw.hasHeader ?? true } as unknown as Step;
    if (raw.type === 'filter' && isRecord(raw.criteria)) return raw as unknown as Step;
    if (raw.type === 'parquet') return { ...raw, ...path(raw) } as Step;
    if (raw.type === 'csvOutput') return { ...raw, ...path(raw), delimiter: raw.delimiter ?? ',', hasHeader: raw.hasHeader ?? true } as Step;
    if (raw.type === 'excelOutput') return { ...raw, ...path(raw), hasHeader: raw.hasHeader ?? true } as Step;
    throw new Error(`Definition contains an invalid '${String(raw.type)}' step.`);
  });
  return { formatVersion: Number(value.formatVersion) as 1 | 2, steps, variables: Array.isArray(value.variables) ? value.variables as Definition['variables'] : [] };
}

function normalizeEnvironments(value: unknown): PipelineDocument['environments'] {
  if (!isRecord(value)) throw new Error('Pipeline environments must be a JSON object.');
  return Object.fromEntries(Object.entries(value).map(([environment, rawVariables]) => {
    if (!environment.trim() || !isRecord(rawVariables) ||
        Object.entries(rawVariables).some(([name, item]) => !name.trim() || typeof item !== 'string'))
      throw new Error('Each environment must contain named variables with text values.');
    return [environment, rawVariables as Record<string, string>];
  }));
}

function normalizeTriggers(value: unknown): PipelineTrigger[] | undefined {
  if (value === undefined || value === null) return undefined;
  if (!Array.isArray(value)) throw new Error('Pipeline triggers must be an array.');
  return value.map(trigger => {
    if (!isRecord(trigger) || typeof trigger.id !== 'string' || typeof trigger.type !== 'string' ||
        !Array.isArray(trigger.environments) || trigger.environments.some(environment => typeof environment !== 'string'))
      throw new Error('Pipeline contains an invalid trigger.');
    if (trigger.type === 'schedule' && typeof trigger.schedule === 'string')
      return { id: trigger.id, type: 'schedule', schedule: trigger.schedule, environments: trigger.environments as string[] };
    if (trigger.type === 'file' && typeof trigger.path === 'string' && (trigger.change === 'added' || trigger.change === 'updated'))
      return { id: trigger.id, type: 'file', path: trigger.path, change: trigger.change, environments: trigger.environments as string[] };
    if (trigger.type === 'pipeline' && typeof trigger.sourcePipelineId === 'string' && typeof trigger.sourceEnvironment === 'string' &&
        (trigger.result === 'Success' || trigger.result === 'Error'))
      return { id: trigger.id, type: 'pipeline', sourcePipelineId: trigger.sourcePipelineId, sourceEnvironment: trigger.sourceEnvironment,
        result: trigger.result, environments: trigger.environments as string[] };
    if ((trigger.type === 'rabbitmqStart' || trigger.type === 'rabbitmqStop') && isRecord(trigger.provider))
      return { id: trigger.id, type: trigger.type, provider: trigger.provider as unknown as DataProvider,
        environments: trigger.environments as string[] };
    throw new Error('Pipeline contains an invalid trigger.');
  });
}

function stable(value: unknown): string {
  if (Array.isArray(value)) return `[${value.map(stable).join(',')}]`;
  if (isRecord(value)) return `{${Object.keys(value).filter(key => value[key] !== null).sort().map(key => `${JSON.stringify(key)}:${stable(value[key])}`).join(',')}}`;
  return JSON.stringify(value);
}

type ImportedWorkspace =
  | { kind: 'supplied'; workspace: Record<string, unknown> }
  | { kind: 'rebuild'; workspace?: Record<string, unknown> };

async function reconcileImportedWorkspace(definition: Definition, source: ImportedWorkspace): Promise<Record<string, unknown>> {
  const Blockly = await import('blockly/core');
  const { compileWorkspace, definitionToWorkspace, saveWorkspace } = await import('../blockly/workspace');
  const state = source.kind === 'supplied' ? source.workspace : definitionToWorkspace(definition, source.workspace);
  const workspace = new Blockly.Workspace();
  try {
    let compiled: Definition;
    try {
      Blockly.serialization.workspaces.load(state, workspace);
      compiled = normalizeDefinition(compileWorkspace(workspace));
    } catch (error) {
      if (source.kind === 'rebuild') throw error;
      throw new Error(`Could not restore Blockly workspace: ${error instanceof Error ? error.message : 'invalid workspace'}`);
    }
    if (stable(compiled) !== stable(definition)) throw new Error('Blockly workspace does not match the executable definition.');
    // Keep the supplied state so headless validation cannot strip canvas layout.
    return source.kind === 'supplied' ? state : saveWorkspace(workspace);
  } finally { workspace.dispose(); }
}

function fileNameWithoutExtension(fileName: string): string {
  const base = fileName.split(/[\\/]/).at(-1)?.replace(/\.json$/i, '').trim();
  return base || 'Imported pipeline';
}

function referencedVariables(definition: Definition): string[] {
  const variables = new Set<string>();
  const collect = (value: unknown) => {
    if (typeof value === 'string') {
      for (const match of value.matchAll(/\$\{(?:env\.)?([A-Za-z_][A-Za-z0-9_]*)\}/g)) variables.add(match[1]);
    } else if (Array.isArray(value)) value.forEach(collect);
    else if (isRecord(value)) Object.values(value).forEach(collect);
  };
  for (const step of definition.steps) {
    collect(step);
  }
  return [...variables].sort();
}

export async function parseImport(text: string, fileName: string): Promise<PipelineDocument> {
  if (new TextEncoder().encode(text).byteLength > maxImportBytes) throw new Error('JSON files must be 1 MiB or smaller.');
  let parsed: unknown;
  try { parsed = JSON.parse(text); } catch { throw new Error('The selected file is not valid JSON.'); }
  if (!isRecord(parsed)) throw new Error('JSON must contain a pipeline export or a definition.');

  if (parsed.format === 'pipeline-builder/pipeline') {
    if (parsed.formatVersion !== 1 || !isRecord(parsed.pipeline)) throw new Error('Unsupported pipeline export format or version.');
    const source = parsed.pipeline;
    if (typeof source.name !== 'string') throw new Error('Pipeline export is missing its name.');
    const storedDefinition = normalizeDefinition(source.definition);
    const definition = upgradeDefinition(storedDefinition);
    const workspace = await reconcileImportedWorkspace(definition, importWorkspaceSource(storedDefinition, source.workspace));
    return { name: source.name, definition, workspace, environments: normalizeEnvironments(source.environments), triggers: normalizeTriggers(source.triggers) };
  }

  if (parsed.format !== undefined) throw new Error('Unsupported pipeline export format.');
  const definition = upgradeDefinition(normalizeDefinition(parsed));
  return {
    name: fileNameWithoutExtension(fileName), definition,
    workspace: await reconcileImportedWorkspace(definition, { kind: 'rebuild' }),
    triggers: normalizeTriggers(parsed.triggers),
    environments: parsed.environments === undefined
      ? { default: Object.fromEntries(referencedVariables(definition).map(variable => [variable, ''])) }
      : normalizeEnvironments(parsed.environments),
  };
}

function importWorkspaceSource(definition: Definition, workspace: unknown): ImportedWorkspace {
  if (definition.formatVersion === 1 || workspace === undefined)
    return { kind: 'rebuild', workspace: isRecord(workspace) ? workspace : undefined };
  if (!isRecord(workspace)) throw new Error('Pipeline workspace must be a JSON object.');
  return { kind: 'supplied', workspace };
}
