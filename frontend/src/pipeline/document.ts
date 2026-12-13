import { columnTypes } from './types';
import { isProviderType, providerKind } from './providers';
import type { Workspace } from 'blockly/core';
import type { Column, DataProvider, Definition, PipelineDocument, PipelineTrigger, Step, TextExpression } from './types';

type WorkspaceTools = Pick<typeof import('../blockly/workspace'),
  'definitionToWorkspace' | 'restoreEnvironmentBlocks' | 'restoreTriggerBlocks' |
  'compileEnvironments' | 'saveWorkspace' | 'compileWorkspace' | 'compileTriggers'>;
export type PipelineDraftSnapshot = Pick<PipelineDocument, 'name' | 'workspace' | 'environments'>;

function hasUnavailablePluginKind(definition: Definition, triggers?: PipelineTrigger[]) {
  const providerSteps = definition.steps.flatMap(step => step.type === 'read' || step.type === 'write' ||
    step.type === 'lookup' || step.type === 'join' ? [step.provider] : []);
  const triggerProviders = (triggers ?? []).flatMap(trigger =>
    trigger.type === 'reactiveStart' || trigger.type === 'reactiveStop' ? [trigger.provider] : []);
  const unavailable = [...providerSteps, ...triggerProviders]
    .some(provider => provider.providerType === 'plugin' && !providerKind(provider.moduleId, provider.kindId));
  return unavailable;
}

export function restoreDesignerWorkspace(document: PipelineDocument, tools: WorkspaceTools) {
  const sourceWorkspace = hasUnavailablePluginKind(document.definition, document.triggers)
    ? tools.definitionToWorkspace(document.definition, document.workspace) : document.workspace;
  return { workspace: tools.restoreTriggerBlocks(
    tools.restoreEnvironmentBlocks(sourceWorkspace, document.environments, document.definition.secretNames), document.triggers) };
}

export function readPipelineDraft(name: string, workspace: Workspace, _environment: string, tools: WorkspaceTools): PipelineDraftSnapshot {
  const environments = tools.compileEnvironments(workspace);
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

function normalizePluginProvider(raw: unknown): Extract<DataProvider, { providerType: 'plugin' }> {
  if (!isRecord(raw) || raw.providerType !== 'plugin' || typeof raw.id !== 'string')
    throw new Error('Definition contains an invalid plugin provider.');
  const validId = (id: unknown) => typeof id === 'string' && /^[a-z0-9][a-z0-9.-]{0,127}$/.test(id);
  if (!validId(raw.moduleId) || !validId(raw.kindId) || typeof raw.configVersion !== 'number' ||
      !Number.isSafeInteger(raw.configVersion) || raw.configVersion < 1 || !Object.hasOwn(raw, 'config') ||
      !Array.isArray(raw.schema) || raw.schema.length < 1 || raw.schema.length > 200)
    throw new Error('Definition contains an invalid plugin provider.');
  const schema = raw.schema.map(normalizedColumn);
  if (schema.some(column => typeof column.name !== 'string' || !column.name.trim() || !columnTypes.includes(column.type) ||
      typeof column.nullable !== 'boolean') ||
      new Set(schema.map(column => column.name)).size !== schema.length ||
      schema.some(column => column.type === 'decimal' && (!Number.isInteger(column.precision) || column.precision! < 1 ||
        column.precision! > 28 || !Number.isInteger(column.scale) || column.scale! < 0 || column.scale! > column.precision!)))
    throw new Error('Plugin provider schema is invalid.');
  return {
    providerType: 'plugin', id: raw.id, moduleId: raw.moduleId as string, kindId: raw.kindId as string,
    configVersion: raw.configVersion as number, config: raw.config, schema,
  };
}

function normalizeDefinition(value: unknown): Definition {
  if (!isRecord(value) || value.formatVersion !== 1 || !Array.isArray(value.steps))
    throw new Error('Definition must use a supported format version and contain steps.');
  const normalizeProvider = (raw: unknown): DataProvider => {
    if (!isRecord(raw) || typeof raw.id !== 'string' || typeof raw.providerType !== 'string') throw new Error('Definition contains an invalid data provider.');
    if (raw.providerType === 'plugin') return normalizePluginProvider(raw);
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
    if (provider.providerType === 'kafka') {
      for (const [field, fallback] of Object.entries({ bootstrapServers: '', topic: '', groupId: '', securityProtocol: 'Plaintext',
        saslMechanism: 'Plain', username: '', password: '', initialOffset: 'Latest',
        acknowledgmentMode: 'AfterDownstreamCommit', invalidMessageBehavior: 'Fail' }))
        if (typeof provider[field] !== 'string') provider[field] = fallback;
      if (typeof provider.idleTimeoutMilliseconds !== 'number') provider.idleTimeoutMilliseconds = 5000;
      if (typeof provider.publishUpdateEvents !== 'boolean') provider.publishUpdateEvents = false;
      if (provider.keyColumn === undefined || provider.keyColumn === '') provider.keyColumn = null;
      if (provider.schema === undefined) provider.schema = [];
    }
    if (!isProviderType(provider.providerType)) throw new Error('Definition contains an unsupported data provider.');
    return provider as unknown as DataProvider;
  };
  const steps = value.steps.map((raw): Step => {
    if (!isRecord(raw) || typeof raw.id !== 'string') throw new Error('Definition contains an invalid step.');
    if ((raw.type === 'read' || raw.type === 'write') && raw.provider !== undefined) {
      const step: Record<string, unknown> = { ...raw, provider: normalizeProvider(raw.provider) };
      if (raw.type === 'read' && raw.criteria === undefined) step.criteria = { kind: 'endOfInput' };
      return step as Step;
    }
    if (raw.type === 'lookup' || raw.type === 'join') {
      const step: Record<string, unknown> = { ...raw, provider: normalizeProvider(raw.provider) };
      if (Array.isArray(raw.columns)) step.columns = raw.columns.map(item => {
        if (!isRecord(item)) throw new Error('Definition contains an invalid output mapping.');
        return { ...item, target: normalizedColumn(item.target) };
      });
      if (Array.isArray(raw.keys)) step.keys = raw.keys;
      return step as unknown as Step;
    }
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
    if (raw.type === 'filter' && isRecord(raw.criteria)) return raw as unknown as Step;
    throw new Error(`Definition contains an invalid '${String(raw.type)}' step.`);
  });
  return { formatVersion: 1, steps, variables: Array.isArray(value.variables) ? value.variables as Definition['variables'] : [],
    ...(Array.isArray(value.secretNames) && value.secretNames.length ? { secretNames: value.secretNames as string[] } : {}) };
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
      return { id: trigger.id, type: 'file', path: trigger.path,
        ...(isRecord(trigger.pathExpression) ? { pathExpression: trigger.pathExpression as unknown as TextExpression } : {}),
        change: trigger.change, environments: trigger.environments as string[] };
    if (trigger.type === 'pipeline' && typeof trigger.sourcePipelineId === 'string' && typeof trigger.sourceEnvironment === 'string' &&
        (trigger.result === 'Success' || trigger.result === 'Error'))
      return { id: trigger.id, type: 'pipeline', sourcePipelineId: trigger.sourcePipelineId, sourceEnvironment: trigger.sourceEnvironment,
        result: trigger.result, environments: trigger.environments as string[] };
    if ((trigger.type === 'reactiveStart' || trigger.type === 'reactiveStop') && isRecord(trigger.provider))
      return { id: trigger.id, type: trigger.type,
        provider: trigger.provider.providerType === 'plugin' ? normalizePluginProvider(trigger.provider) : trigger.provider as unknown as DataProvider,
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

async function reconcileImportedWorkspace(definition: Definition, source: ImportedWorkspace,
  environments: PipelineDocument['environments'], triggers?: PipelineTrigger[]): Promise<Record<string, unknown>> {
  const Blockly = await import('blockly/core');
  const { compileWorkspace, definitionToWorkspace, restoreEnvironmentBlocks, restoreTriggerBlocks, saveWorkspace } =
    await import('../blockly/workspace');
  const unavailable = hasUnavailablePluginKind(definition, triggers);
  let state = source.kind === 'supplied' && !unavailable ? source.workspace : definitionToWorkspace(definition, source.workspace);
  state = restoreTriggerBlocks(restoreEnvironmentBlocks(state, environments, definition.secretNames), triggers);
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
    const definition = normalizeDefinition(source.definition);
    const environments = normalizeEnvironments(source.environments);
    const triggers = normalizeTriggers(source.triggers);
    const workspace = await reconcileImportedWorkspace(definition, importWorkspaceSource(source.workspace), environments, triggers);
    return { name: source.name, definition, workspace, environments, triggers };
  }

  if (parsed.format !== undefined) throw new Error('Unsupported pipeline export format.');
  const definition = normalizeDefinition(parsed);
  const triggers = normalizeTriggers(parsed.triggers);
  const environments = parsed.environments === undefined
    ? { default: Object.fromEntries(referencedVariables(definition).map(variable => [variable, ''])) }
    : normalizeEnvironments(parsed.environments);
  return {
    name: fileNameWithoutExtension(fileName), definition,
    workspace: await reconcileImportedWorkspace(definition, { kind: 'rebuild' }, environments, triggers),
    triggers,
    environments,
  };
}

function importWorkspaceSource(workspace: unknown): ImportedWorkspace {
  if (workspace === undefined)
    return { kind: 'rebuild', workspace: isRecord(workspace) ? workspace : undefined };
  if (!isRecord(workspace)) throw new Error('Pipeline workspace must be a JSON object.');
  return { kind: 'supplied', workspace };
}
