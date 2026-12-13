import './pluginKindFixture';
import * as Blockly from 'blockly/core';
import { compileEnvironments, compileTriggers, compileWorkspace, definitionToWorkspace, seedWorkspace, setTriggerBlockOptions } from '../blockly/workspace';
import { restoreEnvironmentBlocks, restoreTriggerBlocks } from '../blockly/workspace';
import * as workspaceTools from '../blockly/workspace';
import type { Definition, SavedPipeline } from './types';
import { downloadPipeline, parseImport } from './exchange';
import { restoreDesignerWorkspace } from './document';

afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

function pluginPipeline(moduleId: string, kindId: string, configVersion: number, config: unknown): SavedPipeline {
  const definition: Definition = { formatVersion: 1, steps: [
    { type: 'read', id: 'plugin-read', criteria: { kind: 'endOfInput' }, provider: {
      providerType: 'plugin', id: 'plugin-source', moduleId, kindId, configVersion, config,
      schema: [{ name: 'id', type: 'string', nullable: false, precision: 18, scale: 2 }],
    } },
    { type: 'write', id: 'csv-write', provider: {
      providerType: 'csv', id: 'csv-output', path: 'expression',
      pathExpression: { kind: 'literal', id: 'output-path', value: 'output.csv' },
      schema: [], delimiter: ',', hasHeader: true,
    } },
  ] };
  return { id: 'pipeline', revision: 1, document: {
    name: 'Plugin pipeline', definition, workspace: definitionToWorkspace(definition), environments: { default: {} },
  } };
}

function exportBlob(pipeline: SavedPipeline) {
  const createObjectURL = vi.fn().mockReturnValue('blob:plugin-export');
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
  downloadPipeline(pipeline);
  return createObjectURL.mock.calls[0][0] as Blob;
}

function findBlock(value: unknown, id: string): Record<string, unknown> | undefined {
  if (Array.isArray(value)) return value.map(item => findBlock(item, id)).find(Boolean);
  if (!value || typeof value !== 'object') return undefined;
  const record = value as Record<string, unknown>;
  if (record.id === id && typeof record.type === 'string') return record;
  return Object.values(record).map(item => findBlock(item, id)).find(Boolean);
}

let saved: SavedPipeline;
beforeEach(() => {
  const workspace = new Blockly.Workspace();
  seedWorkspace(workspace);
  const definition = compileWorkspace(workspace);
  const source = definition.steps[0];
  if (source.type === 'read' && source.provider.providerType === 'csv')
    source.provider.schema = source.provider.schema.map(column => ({ ...column, precision: 18, scale: 2 }));
  saved = { id: 'id-is-not-exported', revision: 3, document: {
    name: 'Customers', definition,
    workspace: Blockly.serialization.workspaces.save(workspace),
    environments: { test: { INPUT_FILE: 'customers.csv', OUTPUT_FILE: 'customers.parquet' } },
  } };
  workspace.dispose();
});

it('exports and restores the saved document without installation-specific fields', async () => {
  const createObjectURL = vi.fn().mockReturnValue('blob:export');
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

  expect(downloadPipeline(saved)).toBe('Customers.json');

  const blob = createObjectURL.mock.calls[0][0] as Blob;
  const exported = JSON.parse(await blob.text());
  expect(exported).toMatchObject({ format: 'pipeline-builder/pipeline', formatVersion: 1, pipeline: saved.document });
  expect(exported.exportedAt).toBeTruthy();
  expect(exported).not.toHaveProperty('id');
  expect(exported).not.toHaveProperty('revision');
  expect(click).toHaveBeenCalledOnce();
  const imported = await parseImport(await blob.text(), 'Customers.json');
  expect(imported).toMatchObject({
    name: saved.document.name,
    definition: saved.document.definition,
    environments: saved.document.environments,
  });
  expect(findBlock(imported.workspace, 'restored-environment-1')?.type).toBe('define_environment');
  expect(findBlock(imported.workspace, 'restored-environment-2')?.type).toBe('define_environment_variable');
});

it('exports Blockly variable assignments and their values', async () => {
  const workspace = new Blockly.Workspace();
  seedWorkspace(workspace);
  const variable = workspace.getVariableMap().createVariable('filename');
  const assignment = workspace.newBlock('variables_set');
  assignment.setFieldValue(variable.getId(), 'VAR');
  const value = workspace.newBlock('value_literal');
  value.setFieldValue('customers.csv', 'VALUE');
  assignment.getInput('VALUE')!.connection!.connect(value.outputConnection!);
  const pipeline: SavedPipeline = { ...saved, document: { ...saved.document,
    definition: compileWorkspace(workspace), workspace: Blockly.serialization.workspaces.save(workspace) } };
  workspace.dispose();
  const createObjectURL = vi.fn().mockReturnValue('blob:export');
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

  downloadPipeline(pipeline);

  const text = await (createObjectURL.mock.calls[0][0] as Blob).text();
  const exported = JSON.parse(text);
  expect(exported.pipeline.definition.variables).toEqual([
    { name: 'filename', value: { kind: 'literal', id: value.id, value: 'customers.csv' } },
  ]);
  expect((await parseImport(text, 'pipeline.json')).definition.variables).toEqual(exported.pipeline.definition.variables);
});

it('exports environment definitions created with Blockly environment blocks', async () => {
  const workspace = new Blockly.Workspace();
  seedWorkspace(workspace);
  const environment = workspace.newBlock('define_environment');
  const environmentName = workspace.newBlock('value_literal');
  environmentName.setFieldValue('test', 'VALUE');
  environment.getInput('NAME')!.connection!.connect(environmentName.outputConnection!);
  const block = workspace.newBlock('define_environment_variable');
  for (const [input, value] of [['ENVIRONMENT', 'test'], ['NAME', 'INPUT_FILE'], ['VALUE', 'test.csv']]) {
    const literal = workspace.newBlock('value_literal');
    literal.setFieldValue(value, 'VALUE');
    block.getInput(input)!.connection!.connect(literal.outputConnection!);
  }
  const pipeline: SavedPipeline = { ...saved, document: { ...saved.document,
    definition: compileWorkspace(workspace), workspace: Blockly.serialization.workspaces.save(workspace),
    environments: compileEnvironments(workspace) } };
  workspace.dispose();
  const createObjectURL = vi.fn().mockReturnValue('blob:export');
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

  downloadPipeline(pipeline);

  const text = await (createObjectURL.mock.calls[0][0] as Blob).text();
  expect(JSON.parse(text).pipeline.environments).toEqual({ test: { INPUT_FILE: 'test.csv' } });
  expect((await parseImport(text, 'pipeline.json')).environments).toEqual({ test: { INPUT_FILE: 'test.csv' } });
});

it('imports an exported pipeline with an API input', async () => {
  const workspace = new Blockly.Workspace();
  const input = workspace.newBlock('pipeline_read');
  const provider = workspace.newBlock('provider_api');
  provider.data = JSON.stringify({
    schema: [{ name: 'id', type: 'string', nullable: false, precision: 18, scale: 2 }],
    api: { url: 'https://example.com/items', dataPath: 'items', method: 'GET', format: 'json', authentication: 'basic', username: 'user', password: 'pass', token: 'bearer-token' },
  });
  input.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
  const output = workspace.newBlock('pipeline_write');
  const outputProvider = workspace.newBlock('provider_parquet');
  const path = workspace.newBlock('value_literal');
  path.setFieldValue('items.parquet', 'VALUE');
  outputProvider.getInput('PATH')!.connection!.connect(path.outputConnection!);
  output.getInput('PROVIDER')!.connection!.connect(outputProvider.outputConnection!);
  input.nextConnection!.connect(output.previousConnection!);
  const document = {
    name: 'API pipeline', definition: compileWorkspace(workspace),
    workspace: Blockly.serialization.workspaces.save(workspace), environments: compileEnvironments(workspace),
  };
  workspace.dispose();

  const imported = await parseImport(JSON.stringify({ format: 'pipeline-builder/pipeline', formatVersion: 1, pipeline: document }), 'api.json');
  expect(imported.definition).toEqual(document.definition);
  expect(imported.name).toBe(document.name);
});

it('round-trips an exported PostgreSQL pipeline with secret and variable references', async () => {
  const definition = { formatVersion: 1 as const, variables: [], steps: [
    { type: 'read' as const, id: 'postgres', criteria: { kind: 'endOfInput' as const }, provider: { providerType: 'postgres' as const, id: 'postgres-provider', host: '${env.PG_HOST}', port: '5432', database: 'customers', username: 'reader',
      password: '${secret.PG_PASSWORD}', sslMode: 'Require', query: 'SELECT id FROM customers', schema: [
        { name: 'id', type: 'int64' as const, nullable: false, precision: 18, scale: 2 },
      ] } },
    { type: 'write' as const, id: 'output', provider: { providerType: 'parquet' as const, id: 'output-provider', path: 'expression', pathExpression: { kind: 'literal' as const, id: 'output-path', value: 'customers.parquet' } } },
  ] };
  const document = { name: 'PostgreSQL import', definition, workspace: definitionToWorkspace(definition), environments: { dev: { PG_HOST: 'db.example' } } };
  const envelope = { format: 'pipeline-builder/pipeline', formatVersion: 1, pipeline: document };

  const imported = await parseImport(JSON.stringify(envelope), 'postgres.json');
  expect(imported.definition).toEqual(definition);
  expect(imported.environments).toEqual(document.environments);
});

it('round-trips a RabbitMQ provider in an exported pipeline', async () => {
  const definition = { formatVersion: 1 as const, variables: [], steps: [
    { type: 'read' as const, id: 'read', provider: { providerType: 'rabbitmq' as const, id: 'source', host: 'broker', port: '5672',
      username: 'pipeline', password: '${secret.PASSWORD}', virtualHost: '/', queue: 'orders', exchange: '', routingKey: '',
      schema: [{ name: 'id', type: 'int64' as const, nullable: false, precision: 18, scale: 2 }], acknowledgmentMode: 'OnReceipt' as const } },
    { type: 'write' as const, id: 'write', provider: { providerType: 'csv' as const, id: 'destination', path: 'output.csv',
      schema: [], delimiter: ',', hasHeader: true } },
  ] };
  const document = { name: 'RabbitMQ pipeline', definition, workspace: definitionToWorkspace(definition), environments: { test: {} } };

  const imported = await parseImport(JSON.stringify({ format: 'pipeline-builder/pipeline', formatVersion: 1, pipeline: document }), 'rabbit.json');

  const read = imported.definition.steps[0];
  expect(read.type).toBe('read');
  if (read.type === 'read') expect(read.provider).toMatchObject({
    providerType: 'rabbitmq', id: 'source', host: 'broker', queue: 'orders', password: '${secret.PASSWORD}',
    schema: [{ name: 'id', type: 'int64' }],
  });
});

it('exports and imports a registered plugin kind with its opaque config', async () => {
  const config = { endpoint: '${env.ENDPOINT}', credential: '${secret.PASSWORD}', options: { enabled: true } };
  const source = pluginPipeline('fixture.module', 'source', 2, config);
  const blob = exportBlob(source);

  const imported = await parseImport(await blob.text(), 'plugin.json');

  expect(imported.definition.steps).toEqual(source.document.definition.steps);
  expect(imported.definition.steps[0]).toMatchObject({ provider: {
    providerType: 'plugin', moduleId: 'fixture.module', kindId: 'source', configVersion: 2, config,
  } });
});

it('exports and imports an unavailable plugin module without dropping its kind or config', async () => {
  const config = { connection: { endpoint: 'endpoint.example', credential: '${secret.PASSWORD}' }, mode: 'safe' };
  const source = pluginPipeline('missing.module', 'missing.kind', 7, config);
  const blob = exportBlob(source);

  const imported = await parseImport(await blob.text(), 'unavailable.json');

  expect(imported.definition.steps).toEqual(source.document.definition.steps);
  expect(imported.definition.steps[0]).toMatchObject({ provider: {
    providerType: 'plugin', moduleId: 'missing.module', kindId: 'missing.kind', configVersion: 7, config,
  } });
});

it('rebuilds a supplied export workspace with an unavailable module block from the executable definition', async () => {
  const config = { endpoint: '${env.PLUGIN_ENDPOINT}', credential: '${secret.PASSWORD}' };
  const source = pluginPipeline('missing.module', 'missing.kind', 7, config);
  const environments = { test: { PLUGIN_ENDPOINT: 'endpoint.example' } };
  const triggers = [{ id: 'schedule', type: 'schedule' as const, schedule: 'hourly', environments: ['test'] }];
  const workspace = restoreTriggerBlocks(restoreEnvironmentBlocks(source.document.workspace, environments), triggers);
  const oldProviderBlock = findBlock(workspace, 'plugin-source')!;
  oldProviderBlock.type = 'provider_retired_connector_source';
  oldProviderBlock.data = JSON.stringify({ stale: 'workspace-only config' });
  oldProviderBlock.x = 731;
  oldProviderBlock.y = 222;
  const oldReadBlock = findBlock(workspace, 'plugin-read')!;
  oldReadBlock.x = 321;
  oldReadBlock.y = 123;
  const blob = exportBlob({ ...source, document: { ...source.document, workspace, environments, triggers } });

  const imported = await parseImport(await blob.text(), 'unavailable-workspace.json');
  const providerBlock = findBlock(imported.workspace, 'plugin-source')!;

  expect(providerBlock).toMatchObject({ type: 'provider_plugin', x: 731, y: 222 });
  expect(JSON.parse(providerBlock.data as string)).toMatchObject({ moduleId: 'missing.module', kindId: 'missing.kind',
    configVersion: 7, config, schema: [{ name: 'id', type: 'string' }] });
  expect(findBlock(imported.workspace, 'plugin-read')).toMatchObject({ x: 321, y: 300 });
  expect(findBlock(imported.workspace, 'schedule')?.type).toBe('trigger_schedule');
  expect(findBlock(imported.workspace, 'restored-environment-1')?.type).toBe('define_environment');
  expect(imported.environments).toEqual(environments);
  expect(imported.triggers).toEqual(triggers);
});

it('rebuilds an unavailable saved Blockly provider from its executable definition', () => {
  const config = { endpoint: '${env.PLUGIN_ENDPOINT}', credential: '${secret.PASSWORD}' };
  const source = pluginPipeline('missing.module', 'missing.kind', 7, config);
  const triggers = [{ id: 'schedule', type: 'schedule' as const, schedule: 'hourly', environments: ['test'] }];
  const environments = { test: { PLUGIN_ENDPOINT: 'endpoint.example' } };
  const savedWorkspace = restoreTriggerBlocks(restoreEnvironmentBlocks(source.document.workspace, environments), triggers);
  const oldProviderBlock = findBlock(savedWorkspace, 'plugin-source')!;
  oldProviderBlock.type = 'provider_retired_connector_source';
  oldProviderBlock.data = JSON.stringify({ oldConfig: 'ignored' });
  oldProviderBlock.x = 731;
  oldProviderBlock.y = 222;
  const document = { ...source.document, workspace: savedWorkspace, environments, triggers };

  const restored = restoreDesignerWorkspace(document, workspaceTools).workspace;
  const providerBlock = findBlock(restored, 'plugin-source')!;

  expect(providerBlock).toMatchObject({ type: 'provider_plugin', x: 731, y: 222 });
  expect(JSON.parse(providerBlock.data as string)).toMatchObject({ moduleId: 'missing.module', kindId: 'missing.kind',
    configVersion: 7, config, schema: [{ name: 'id', type: 'string' }] });
  expect(findBlock(restored, 'schedule')?.type).toBe('trigger_schedule');
  expect(findBlock(restored, 'restored-environment-1')?.type).toBe('define_environment');

  const workspace = new Blockly.Workspace();
  try {
    Blockly.serialization.workspaces.load(restored as never, workspace);
    setTriggerBlockOptions(workspace, ['hourly'], [], 'pipeline', ['test']);
    workspace.getBlockById('schedule')!.setFieldValue('hourly', 'SCHEDULE');
    workspace.getBlockById('schedule')!.setFieldValue('test', 'ENVIRONMENT');
    expect(compileWorkspace(workspace).steps[0]).toMatchObject({ provider: {
      providerType: 'plugin', moduleId: 'missing.module', kindId: 'missing.kind', configVersion: 7, config,
    } });
    expect(compileTriggers(workspace)).toEqual(triggers);
    expect(compileEnvironments(workspace)).toEqual(environments);
  } finally { workspace.dispose(); }
});

it('rebuilds Blockly and default variables from a definition-only file', async () => {
  const definition = structuredClone(saved.document.definition);
  const read = definition.steps[0];
  if (read.type === 'read' && read.provider.providerType === 'csv') {
    delete read.provider.pathExpression;
    read.provider.path = '${INPUT_FILE}';
    read.provider.schema = read.provider.schema.map(({ name, type }) => ({ name, type } as typeof read.provider.schema[number]));
  }

  const imported = await parseImport(JSON.stringify(definition), 'customers-template.json');
  const workspace = new Blockly.Workspace();
  try {
    Blockly.serialization.workspaces.load(imported.workspace, workspace);
    expect(compileWorkspace(workspace)).toEqual(imported.definition);
    expect(imported.name).toBe('customers-template');
    expect(imported.environments).toEqual({ default: { INPUT_FILE: '' } });
  } finally { workspace.dispose(); }
});

it('preserves environments attached to a bare definition import', async () => {
  const definition = structuredClone(saved.document.definition);
  const imported = await parseImport(JSON.stringify({
    ...definition,
    environments: { development: { name: '' } },
  }), 'join-example.json');

  expect(imported.environments).toEqual({ development: { name: '' } });
});

it('rejects malformed environment values on a bare definition import', async () => {
  const definition = structuredClone(saved.document.definition);

  await expect(parseImport(JSON.stringify({ ...definition, environments: { development: { name: 7 } } }), 'invalid.json'))
    .rejects.toThrow('Each environment must contain named variables with text values.');
});

it('rejects an exported workspace that disagrees with its executable definition', async () => {
  const workspace = new Blockly.Workspace();
  Blockly.serialization.workspaces.load(saved.document.workspace, workspace);
  workspace.getBlockById('csv-provider')!.getInputTargetBlock('PATH')!.setFieldValue('different.csv', 'VALUE');
  const mismatched = { format: 'pipeline-builder/pipeline', formatVersion: 1, pipeline: {
    ...saved.document, workspace: Blockly.serialization.workspaces.save(workspace),
  } };
  workspace.dispose();

  await expect(parseImport(JSON.stringify(mismatched), 'Customers.json')).rejects.toThrow('does not match');
});

it('imports backend exports with null optional fields omitted from Blockly data', async () => {
  const document = structuredClone(saved.document);
  const definition = document.definition as unknown as Record<string, any>;
  const read = definition.steps[0];
  if (read.type === 'read' && read.provider.providerType === 'csv') {
    read.provider.hasHeaderVariable = null as unknown as string;
    read.provider.schema[0].typeVariable = null as unknown as string;
    read.provider.schema[0].nullableVariable = null as unknown as string;
  }
  const filter = definition.steps[1];
  filter.criteria.columnExpression = null;
  filter.criteria.valueExpression = null;
  filter.criteria.operatorVariable = null;

  expect((await parseImport(JSON.stringify({ format: 'pipeline-builder/pipeline', formatVersion: 1, pipeline: { ...document, definition } }), 'Customers.json')).name).toBe('Customers');
});

it('rejects unsupported formats and files larger than one mebibyte', async () => {
  await expect(parseImport('{"format":"other"}', 'pipeline.json')).rejects.toThrow('Unsupported');
  await expect(parseImport(' '.repeat(1024 * 1024 + 1), 'large.json')).rejects.toThrow('1 MiB');
});
