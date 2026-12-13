import * as Blockly from 'blockly/core';
import { vi } from 'vitest';
import { compileEnvironments, compileText, compileTriggers, compileWorkspace, definitionToWorkspace, resolveWorkspaceText, restoreEnvironmentBlocks, restoreTriggerBlocks, schemaBefore, seedWorkspace, setTriggerBlockOptions } from './workspace';
import { inferSchemas, type Definition } from '../pipeline/types';
import { pipelineTemplates } from '../pipeline/templates';

function fileProvider(workspace: Blockly.Workspace, type: 'provider_csv' | 'provider_excel' | 'provider_parquet', id: string, path: string, data: Record<string, unknown> = {}) {
  const provider = workspace.newBlock(type, id);
  provider.data = JSON.stringify(data);
  const value = workspace.newBlock('value_literal');
  value.setFieldValue(path, 'VALUE');
  provider.getInput('PATH')!.connection!.connect(value.outputConnection!);
  if (type === 'provider_csv' || type === 'provider_excel') {
    const setting = workspace.newBlock('value_literal');
    setting.setFieldValue(type === 'provider_csv' ? ',' : 'Sheet1', 'VALUE');
    provider.getInput(type === 'provider_csv' ? 'DELIMITER' : 'SHEET')!.connection!.connect(setting.outputConnection!);
  }
  return provider;
}

function connectProvider(action: Blockly.Block, provider: Blockly.Block) {
  action.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
}

function writeAction(workspace: Blockly.Workspace, type: 'provider_csv' | 'provider_excel' | 'provider_parquet', id: string, path: string, data: Record<string, unknown> = {}) {
  const action = workspace.newBlock('pipeline_write', id);
  connectProvider(action, fileProvider(workspace, type, `${id}-provider`, path, data));
  return action;
}

describe('pipeline workspace', () => {
  let workspace: Blockly.Workspace;
  beforeEach(() => { workspace = new Blockly.Workspace(); seedWorkspace(workspace); });
  afterEach(() => workspace.dispose());

  it('compiles a typed pipeline without generating executable code', () => {
    const definition = compileWorkspace(workspace);
    expect(definition.steps.map(s => s.type)).toEqual(['read', 'filter', 'write']);
    expect(definition.steps[1]).toMatchObject({ criteria: { kind: 'compare', column: 'age', operator: 'greaterOrEqual', value: '18' } });
    expect(definition.steps[0]).toMatchObject({ provider: { providerType: 'csv', schema: [{ name: 'id', type: 'int64' }, { name: 'name', type: 'string' }, { name: 'age', type: 'int64' }, { name: 'country', type: 'string' }] } });
  });

  it('compiles declared secret value blocks as secret expressions', () => {
    const declaration = workspace.newBlock('define_secret');
    const declarationName = workspace.newBlock('value_literal');
    declarationName.setFieldValue('DB_PASSWORD', 'VALUE');
    declaration.getInput('NAME')!.connection!.connect(declarationName.outputConnection!);
    compileWorkspace(workspace);
    const provider = workspace.getBlockById('csv-provider')!;
    provider.getInputTargetBlock('PATH')!.dispose();
    const secret = workspace.newBlock('value_secret');
    const secretName = workspace.newBlock('value_literal');
    secretName.setFieldValue('DB_PASSWORD', 'VALUE');
    secret.getInput('NAME')!.connection!.connect(secretName.outputConnection!);
    provider.getInput('PATH')!.connection!.connect(secret.outputConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.secretNames).toEqual(['DB_PASSWORD']);
    expect(definition.steps[0]).toMatchObject({ provider: { pathExpression: {
      kind: 'secret', name: { kind: 'literal', value: 'DB_PASSWORD' },
    } } });
  });

  it('uses connected expressions for environment and secret names', () => {
    const environmentValue = workspace.newBlock('value_environment');
    const environmentName = workspace.newBlock('value_concat');
    const envPrefix = workspace.newBlock('value_literal');
    envPrefix.setFieldValue('INPUT_', 'VALUE');
    const envSuffix = workspace.newBlock('value_literal');
    envSuffix.setFieldValue('FILE', 'VALUE');
    environmentName.getInput('LEFT')!.connection!.connect(envPrefix.outputConnection!);
    environmentName.getInput('RIGHT')!.connection!.connect(envSuffix.outputConnection!);
    environmentValue.getInput('NAME')!.connection!.connect(environmentName.outputConnection!);
    expect(compileText(environmentValue)).toMatchObject({
      kind: 'environment', name: { kind: 'concat' },
    });
    environmentValue.dispose(true);

    const provider = workspace.getBlockById('csv-provider')!;
    provider.getInputTargetBlock('PATH')!.dispose();
    const secret = workspace.newBlock('value_secret');
    const secretName = workspace.newBlock('value_concat');
    const secretPrefix = workspace.newBlock('value_literal');
    secretPrefix.setFieldValue('DB_', 'VALUE');
    const secretSuffix = workspace.newBlock('value_literal');
    secretSuffix.setFieldValue('PASSWORD', 'VALUE');
    secretName.getInput('LEFT')!.connection!.connect(secretPrefix.outputConnection!);
    secretName.getInput('RIGHT')!.connection!.connect(secretSuffix.outputConnection!);
    secret.getInput('NAME')!.connection!.connect(secretName.outputConnection!);
    provider.getInput('PATH')!.connection!.connect(secret.outputConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps[0]).toMatchObject({ provider: { pathExpression: {
      kind: 'secret', name: { kind: 'concat', left: { kind: 'literal', value: 'DB_' },
        right: { kind: 'literal', value: 'PASSWORD' } },
    } } });
  });


  it('compiles and restores Read condition and count limit', () => {
    workspace.clear();
    const read = workspace.newBlock('pipeline_read');
    read.data = JSON.stringify({ maxRecords: 100 });
    const provider = fileProvider(workspace, 'provider_csv', 'source', 'input.csv', { schema: [
      { name: 'age', type: 'int64', nullable: false },
    ] });
    connectProvider(read, provider);
    const condition = workspace.newBlock('predicate_compare');
    condition.setFieldValue('less', 'OP');
    const column = workspace.newBlock('value_literal');
    column.setFieldValue('age', 'VALUE');
    condition.getInput('COLUMN')!.connection!.connect(column.outputConnection!);
    const value = workspace.newBlock('value_literal');
    value.setFieldValue('18', 'VALUE');
    condition.getInput('VALUE')!.connection!.connect(value.outputConnection!);
    read.getInput('CRITERIA')!.connection!.connect(condition.outputConnection!);
    const output = writeAction(workspace, 'provider_csv', 'output', 'output.csv');
    read.nextConnection!.connect(output.previousConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps[0]).toMatchObject({
      type: 'read', maxRecords: 100,
      criteria: { kind: 'row', predicate: { kind: 'compare', column: 'age', operator: 'less', value: '18' } },
    });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('preserves stable IDs and custom configuration through serialization', () => {
    const state = Blockly.serialization.workspaces.save(workspace);
    const expected = compileWorkspace(workspace);
    workspace.clear();
    Blockly.serialization.workspaces.load(state, workspace);
    expect(compileWorkspace(workspace)).toEqual(expected);
  });

  it('compiles asynchronous trigger blocks with environment properties', () => {
    setTriggerBlockOptions(workspace, ['weekday-morning'], [
      { id: 'pipeline-source-id', name: 'Source pipeline', environments: ['production'] },
    ], 'pipeline-target-id', ['development', 'test']);
    const schedule = workspace.newBlock('trigger_schedule');
    expect((schedule.getField('SCHEDULE') as Blockly.FieldDropdown).getOptions(false).map(([, value]) => value))
      .toEqual(['', 'weekday-morning']);
    expect((schedule.getField('ENVIRONMENT') as Blockly.FieldDropdown).getOptions(false).map(([, value]) => value))
      .toEqual(['', 'development', 'test']);
    schedule.setFieldValue('weekday-morning', 'SCHEDULE');
    schedule.setFieldValue('test', 'ENVIRONMENT');
    const file = workspace.newBlock('trigger_file');
    const filePath = workspace.newBlock('value_literal');
    filePath.setFieldValue('incoming/orders.csv', 'VALUE');
    file.getInput('PATH')!.connection!.connect(filePath.outputConnection!);
    file.setFieldValue('updated', 'CHANGE');
    file.setFieldValue('development', 'ENVIRONMENT');
    const pipeline = workspace.newBlock('trigger_pipeline');
    pipeline.setFieldValue('pipeline-source-id', 'SOURCE_PIPELINE');
    setTriggerBlockOptions(workspace, ['weekday-morning'], [
      { id: 'pipeline-source-id', name: 'Source pipeline', environments: ['production'] },
    ], 'pipeline-target-id', ['development', 'test']);
    expect((pipeline.getField('SOURCE_ENVIRONMENT') as Blockly.FieldDropdown).getOptions(false).map(([, value]) => value))
      .toEqual(['Any', 'production']);
    expect((pipeline.getField('ENVIRONMENT') as Blockly.FieldDropdown).getOptions(false).map(([, value]) => value))
      .toEqual(['', 'development', 'test']);
    pipeline.setFieldValue('production', 'SOURCE_ENVIRONMENT');
    pipeline.setFieldValue('Error', 'RESULT');
    pipeline.setFieldValue('test', 'ENVIRONMENT');

    expect(compileTriggers(workspace)).toEqual([
      { id: schedule.id, type: 'schedule', schedule: 'weekday-morning', environments: ['test'] },
      { id: file.id, type: 'file', path: 'incoming/orders.csv', change: 'updated', environments: ['development'] },
      { id: pipeline.id, type: 'pipeline', sourcePipelineId: 'pipeline-source-id', sourceEnvironment: 'production', result: 'Error', environments: ['test'] },
    ]);
  });

  it('compiles and restores RabbitMQ Start and Stop triggers from their provider blocks', () => {
    setTriggerBlockOptions(workspace, [], [], 'target', ['test']);
    const start = workspace.newBlock('trigger_reactiveStart');
    start.setFieldValue('test', 'ENVIRONMENT');
    const startProvider = workspace.newBlock('provider_rabbitmq');
    startProvider.data = JSON.stringify({ rabbitmq: {
      host: '', hostVariable: '${env.RABBIT_HOST}', port: '5672', portVariable: '', username: 'pipeline', usernameVariable: '',
      password: '${secret.RABBIT_PASSWORD}', passwordVariable: '', virtualHost: '/', virtualHostVariable: '',
      queue: 'starts-test', sslEnabled: false,
    } });
    connectProvider(start, startProvider);
    const stop = workspace.newBlock('trigger_reactiveStop');
    stop.setFieldValue('test', 'ENVIRONMENT');
    const stopProvider = workspace.newBlock('provider_rabbitmq');
    stopProvider.data = JSON.stringify({ rabbitmq: {
      host: 'broker.example', hostVariable: '', port: '5672', portVariable: '', username: 'pipeline', usernameVariable: '',
      password: '${secret.RABBIT_PASSWORD}', passwordVariable: '', virtualHost: '/', virtualHostVariable: '',
      exchange: 'control', routingKey: 'stops-test', sslEnabled: false,
    } });
    connectProvider(stop, stopProvider);

    const triggers = compileTriggers(workspace);

    expect(triggers).toEqual([
      expect.objectContaining({ type: 'reactiveStart', environments: ['test'],
        provider: expect.objectContaining({ providerType: 'rabbitmq', host: '${env.RABBIT_HOST}', queue: 'starts-test' }) }),
      expect.objectContaining({ type: 'reactiveStop', environments: ['test'],
        provider: expect.objectContaining({ providerType: 'rabbitmq', host: 'broker.example', exchange: 'control', routingKey: 'stops-test' }) }),
    ]);
    const restored = restoreTriggerBlocks({ blocks: { languageVersion: 0, blocks: [] } }, triggers);
    const blocks = (restored.blocks as { blocks: { type: string; inputs?: Record<string, { block: { type: string; data?: string } }> }[] }).blocks;
    expect(blocks.map(block => block.type)).toEqual(['trigger_reactiveStart', 'trigger_reactiveStop']);
    expect(blocks[1].inputs!.PROVIDER.block.type).toBe('provider_rabbitmq');
    expect(JSON.parse(blocks[1].inputs!.PROVIDER.block.data!).rabbitmq).toMatchObject({ exchange: 'control', routingKey: 'stops-test' });
  });

  it('round-trips Kafka reactive Start and Stop providers without message schemas', () => {
    setTriggerBlockOptions(workspace, [], [], 'target', ['test']);
    for (const type of ['trigger_reactiveStart', 'trigger_reactiveStop']) {
      const trigger = workspace.newBlock(type);
      trigger.setFieldValue('test', 'ENVIRONMENT');
      const provider = workspace.newBlock('provider_kafka');
      provider.data = JSON.stringify({ kafka: { bootstrapServers: 'kafka:19092', topic: type, groupId: '',
        securityProtocol: 'SaslSsl', saslMechanism: 'ScramSha256', username: 'user',
        password: '${secret.KAFKA_PASSWORD}', initialOffset: 'Earliest' } });
      connectProvider(trigger, provider);
    }
    const triggers = compileTriggers(workspace);
    expect(triggers.map(trigger => trigger.type)).toEqual(['reactiveStart', 'reactiveStop']);
    for (const trigger of triggers) expect(trigger).toMatchObject({ provider: { providerType: 'kafka', schema: [],
      bootstrapServers: 'kafka:19092', groupId: '', password: '${secret.KAFKA_PASSWORD}', initialOffset: 'Earliest' } });
    const restored = new Blockly.Workspace();
    try {
      setTriggerBlockOptions(restored, [], [], 'target', ['test']);
      Blockly.serialization.workspaces.load(restoreTriggerBlocks({ blocks: { languageVersion: 0, blocks: [] } }, triggers), restored);
      expect(compileTriggers(restored)).toEqual(triggers);
    } finally { restored.dispose(); }
  });

  it.each(['trigger_reactiveStart', 'trigger_reactiveStop'])('validates Kafka control settings for %s', type => {
    setTriggerBlockOptions(workspace, [], [], 'target', ['test']);
    const trigger = workspace.newBlock(type);
    trigger.setFieldValue('test', 'ENVIRONMENT');
    const provider = workspace.newBlock('provider_kafka');
    connectProvider(trigger, provider);
    const configure = (settings: Record<string, string>) => { provider.data = JSON.stringify({ kafka: settings }); };
    configure({ bootstrapServers: 'kafka:19092', topic: '' });
    expect(() => compileTriggers(workspace)).toThrow('bootstrap servers and a topic');
    configure({ bootstrapServers: 'kafka:19092', topic: 'control', securityProtocol: 'invalid' });
    expect(() => compileTriggers(workspace)).toThrow('security protocol');
    configure({ bootstrapServers: 'kafka:19092', topic: 'control', saslMechanism: 'invalid' });
    expect(() => compileTriggers(workspace)).toThrow('SASL mechanism');
    configure({ bootstrapServers: 'kafka:19092', topic: 'control', password: 'plaintext' });
    expect(() => compileTriggers(workspace)).toThrow('secret reference');
    configure({ bootstrapServers: 'kafka:19092', topic: 'control', initialOffset: 'invalid' });
    expect(() => compileTriggers(workspace)).toThrow('initial offset');
    configure({ bootstrapServers: 'kafka:19092', topic: 'control', groupId: '' });
    expect(compileTriggers(workspace)[0]).toMatchObject({ provider: { groupId: '', schema: [] } });
  });

  it.each(['trigger_reactiveStart', 'trigger_reactiveStop'])('requires Kafka SASL credentials for %s', type => {
    setTriggerBlockOptions(workspace, [], [], 'target', ['test']);
    const trigger = workspace.newBlock(type);
    trigger.setFieldValue('test', 'ENVIRONMENT');
    const provider = workspace.newBlock('provider_kafka');
    connectProvider(trigger, provider);
    const configure = (settings: Record<string, string>) => {
      provider.data = JSON.stringify({ kafka: { bootstrapServers: 'kafka:19092', topic: 'control', ...settings } });
    };
    for (const securityProtocol of ['SaslPlaintext', 'SaslSsl']) {
      configure({ securityProtocol });
      expect(() => compileTriggers(workspace)).toThrow('username and password secret');
      configure({ securityProtocol, username: 'client' });
      expect(() => compileTriggers(workspace)).toThrow('username and password secret');
      configure({ securityProtocol, password: '${secret.KAFKA_PASSWORD}' });
      expect(() => compileTriggers(workspace)).toThrow('username and password secret');
      configure({ securityProtocol, username: 'client', password: 'plaintext' });
      expect(() => compileTriggers(workspace)).toThrow('secret reference');
      configure({ securityProtocol, username: 'client', password: '${secret.KAFKA_PASSWORD}', saslMechanism: 'invalid' });
      expect(() => compileTriggers(workspace)).toThrow('SASL mechanism');
      configure({ securityProtocol, username: 'client', password: '${secret.KAFKA_PASSWORD}', saslMechanism: 'ScramSha512' });
      expect(compileTriggers(workspace)[0]).toMatchObject({ provider: { securityProtocol, username: 'client', password: '${secret.KAFKA_PASSWORD}' } });
    }
  });

  it('rejects non-messaging providers on reactive triggers', () => {
    const trigger = workspace.newBlock('trigger_reactiveStart');
    connectProvider(trigger, workspace.newBlock('provider_csv'));
    expect(() => compileTriggers(workspace)).toThrow('matching trigger capability');
  });

  it('provides a Kafka Compose template using the demo input and output topics', () => {
    const template = pipelineTemplates.find(item => item.id === 'kafka-to-kafka')!;
    expect(template.definition.steps).toMatchObject([
      { type: 'read', provider: { providerType: 'kafka', bootstrapServers: '${env.KAFKA_BOOTSTRAP_SERVERS}', topic: '${env.INPUT_TOPIC}' } },
      { type: 'write', provider: { providerType: 'kafka', bootstrapServers: '${env.KAFKA_BOOTSTRAP_SERVERS}', topic: '${env.OUTPUT_TOPIC}' } },
    ]);
    expect(template.environments).toEqual({ development: {
      KAFKA_BOOTSTRAP_SERVERS: 'kafka:19092', INPUT_TOPIC: 'pipeline-in', OUTPUT_TOPIC: 'pipeline-out', CONSUMER_GROUP: 'pipeline-builder-demo',
    } });
  });

  it('does not rewrite an unchanged schedule dropdown after environment selection', () => {
    setTriggerBlockOptions(workspace, ['weekday-morning'], [], 'target', ['test']);
    const schedule = workspace.newBlock('trigger_schedule');
    const environment = schedule.getField('ENVIRONMENT') as Blockly.FieldDropdown;
    environment.setValue('test');
    const setOptions = vi.spyOn(environment, 'setOptions');

    setTriggerBlockOptions(workspace, ['weekday-morning'], [], 'target', ['test']);

    expect(environment.getValue()).toBe('test');
    expect(setOptions).not.toHaveBeenCalled();
  });

  it('rejects incomplete trigger configuration', () => {
    const file = workspace.newBlock('trigger_file');
    const path = workspace.newBlock('value_literal');
    path.setFieldValue('orders.csv', 'VALUE');
    file.getInput('PATH')!.connection!.connect(path.outputConnection!);
    expect(() => compileTriggers(workspace)).toThrow('Select an environment');
  });

  it('rejects duplicate file triggers for the same path and change', () => {
    workspace.clear();
    setTriggerBlockOptions(workspace, [], [], 'target', ['development', 'test']);
    for (const path of ['incoming/orders.csv', 'incoming/orders.csv']) {
      const file = workspace.newBlock('trigger_file');
      const value = workspace.newBlock('value_literal');
      value.setFieldValue(path, 'VALUE');
      file.getInput('PATH')!.connection!.connect(value.outputConnection!);
      file.setFieldValue('added', 'CHANGE');
      file.setFieldValue('test', 'ENVIRONMENT');
    }

    expect(() => compileTriggers(workspace)).toThrow("File trigger 'incoming/orders.csv' (added) is duplicated.");
  });

  it('compares file-trigger value expressions semantically', () => {
    workspace.clear();
    setTriggerBlockOptions(workspace, [], [], 'target', ['test']);
    for (const name of ['FIRST_PATH', 'SECOND_PATH']) {
      const trigger = workspace.newBlock('trigger_file');
      const expression = workspace.newBlock('value_environment');
      const variableName = workspace.newBlock('value_literal');
      variableName.setFieldValue(name, 'VALUE');
      expression.getInput('NAME')!.connection!.connect(variableName.outputConnection!);
      trigger.getInput('PATH')!.connection!.connect(expression.outputConnection!);
      trigger.setFieldValue('added', 'CHANGE');
      trigger.setFieldValue('test', 'ENVIRONMENT');
    }
    expect(compileTriggers(workspace)).toHaveLength(2);
  });

  it('restores trigger metadata with selected environments', () => {
    const restored = restoreTriggerBlocks({ blocks: { languageVersion: 0, blocks: [] } }, [
      { id: 'schedule-trigger', type: 'schedule', schedule: 'nightly', environments: ['test'] },
      { id: 'file-trigger', type: 'file', path: 'incoming.csv', change: 'added', environments: ['test'] },
    ]);
    const blocks = (restored.blocks as { blocks: Record<string, unknown>[] }).blocks;

    expect(blocks).toEqual(expect.arrayContaining([
      expect.objectContaining({ type: 'trigger_schedule', id: 'schedule-trigger', fields: { SCHEDULE: 'nightly', ENVIRONMENT: 'test' } }),
      expect.objectContaining({ type: 'trigger_file', id: 'file-trigger', fields: { CHANGE: 'added', ENVIRONMENT: 'test' },
        inputs: { PATH: { block: expect.objectContaining({ type: 'value_literal', fields: { VALUE: 'incoming.csv' } }) } } }),
    ]));
  });

  it('restores and compiles value expressions on file triggers', () => {
    const expression = { kind: 'concat', id: 'path-join', left: { kind: 'literal', id: 'path-prefix', value: 'incoming/' },
      right: { kind: 'environment', id: 'path-name', name: { kind: 'literal', id: 'path-name-expression', value: 'FILE_NAME' } } } as const;
    const restored = restoreTriggerBlocks({ blocks: { languageVersion: 0, blocks: [] } }, [
      { id: 'file-expression', type: 'file', path: '', pathExpression: expression, change: 'added', environments: ['test'] },
    ]);
    const state = (restored.blocks as { blocks: Record<string, unknown>[] }).blocks[0];
    expect(state.inputs).toMatchObject({
      PATH: {
        block: {
          type: 'value_concat',
          inputs: {
            LEFT: { block: { type: 'value_literal', fields: { VALUE: 'incoming/' } } },
            RIGHT: {
              block: {
                type: 'value_environment',
                inputs: { NAME: { block: { type: 'value_literal', fields: { VALUE: 'FILE_NAME' } } } },
              },
            },
          },
        },
      },
    });

    workspace.clear();
    setTriggerBlockOptions(workspace, [], [], 'target', ['test']);
    const trigger = workspace.newBlock('trigger_file');
    trigger.setFieldValue('added', 'CHANGE');
    trigger.setFieldValue('test', 'ENVIRONMENT');
    const joined = workspace.newBlock('value_concat');
    const prefix = workspace.newBlock('value_literal');
    prefix.setFieldValue('incoming/', 'VALUE');
    const fileName = workspace.newBlock('value_environment');
    const fileNameValue = workspace.newBlock('value_literal');
    fileNameValue.setFieldValue('FILE_NAME', 'VALUE');
    fileName.getInput('NAME')!.connection!.connect(fileNameValue.outputConnection!);
    joined.getInput('LEFT')!.connection!.connect(prefix.outputConnection!);
    joined.getInput('RIGHT')!.connection!.connect(fileName.outputConnection!);
    trigger.getInput('PATH')!.connection!.connect(joined.outputConnection!);
    expect(compileTriggers(workspace)[0]).toMatchObject({ type: 'file', path: '',
      pathExpression: { kind: 'concat', left: { kind: 'literal', value: 'incoming/' },
        right: { kind: 'environment', name: { kind: 'literal', value: 'FILE_NAME' } } } });
  });

  it('compiles, infers and restores aggregate and lookup blocks in sequence', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    const inputProvider = fileProvider(workspace, 'provider_csv', 'sales-source', 'sales.csv', { schema: [
      { name: 'country', type: 'string', nullable: false },
      { name: 'sales', type: 'decimal', nullable: true, precision: 12, scale: 2 },
    ] });
    connectProvider(input, inputProvider);
    const aggregate = workspace.newBlock('pipeline_groupAggregate');
    aggregate.data = JSON.stringify({ groupBy: ['country'], maxGroups: 50, aggregations: [
      { operation: 'Sum', source: 'sales', target: { name: 'total', type: 'decimal', nullable: true, precision: 12, scale: 2 } },
      { operation: 'Count', target: { name: 'rows', type: 'int64', nullable: false } },
    ] });
    input.nextConnection!.connect(aggregate.previousConnection!);
    const lookup = workspace.newBlock('pipeline_lookup');
    const reference = fileProvider(workspace, 'provider_csv', 'region-source', 'regions.csv', { schema: [
      { name: 'country_code', type: 'string', nullable: false },
      { name: 'region', type: 'string', nullable: false },
    ] });
    lookup.data = JSON.stringify({ key: 'country', lookupKey: 'country_code', columns: [
      { source: 'region', target: { name: 'region', type: 'string', nullable: true } },
    ], onMissing: 'Keep' });
    connectProvider(lookup, reference);
    aggregate.nextConnection!.connect(lookup.previousConnection!);
    const output = writeAction(workspace, 'provider_csv', 'summary-write', 'summary.csv');
    lookup.nextConnection!.connect(output.previousConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps.map(step => step.type)).toEqual(['read', 'groupAggregate', 'lookup', 'write']);
    expect(inferSchemas(definition)[2].input.map(column => column.name)).toEqual(['country', 'total', 'rows']);
    expect(inferSchemas(definition)[2].output.map(column => column.name)).toEqual(['country', 'total', 'rows', 'region']);
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('round-trips a running aggregate that feeds Write directly', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    connectProvider(input, fileProvider(workspace, 'provider_csv', 'running-source', 'sales.csv', { schema: [
      { name: 'country', type: 'string', nullable: false },
      { name: 'sales', type: 'int64', nullable: false },
    ] }));
    input.data = JSON.stringify({ batchSize: 100 });
    const aggregate = workspace.newBlock('pipeline_groupAggregate');
    aggregate.data = JSON.stringify({ groupBy: ['country'], maxGroups: 50, aggregateMode: 'running', aggregations: [
      { operation: 'Sum', source: 'sales', target: { name: 'total', type: 'int64', nullable: false } },
    ] });
    input.nextConnection!.connect(aggregate.previousConnection!);
    aggregate.nextConnection!.connect(writeAction(workspace, 'provider_csv', 'running-write', 'running.csv').previousConnection!);

    const definition = compileWorkspace(workspace);

    expect(definition.steps[1]).toMatchObject({ type: 'groupAggregate', mode: 'running' });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('rejects manual stop for a non-messaging Read provider', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    connectProvider(input, fileProvider(workspace, 'provider_csv', 'file-source', 'in.csv', { schema: [
      { name: 'id', type: 'int64', nullable: false },
    ] }));
    const stop = workspace.newBlock('criteria_manual_stop');
    input.getInput('CRITERIA')!.connection!.connect(stop.outputConnection!);
    input.nextConnection!.connect(writeAction(workspace, 'provider_csv', 'file-write', 'out.csv').previousConnection!);

    expect(() => compileWorkspace(workspace)).toThrow('Manual stop is valid only for messaging providers such as RabbitMQ.');
  });

  it('rejects running aggregation without inherited Read batching', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    connectProvider(input, fileProvider(workspace, 'provider_csv', 'unbatched-source', 'sales.csv', { schema: [
      { name: 'country', type: 'string', nullable: false },
      { name: 'sales', type: 'int64', nullable: false },
    ] }));
    const aggregate = workspace.newBlock('pipeline_groupAggregate');
    aggregate.data = JSON.stringify({ groupBy: ['country'], aggregateMode: 'running', aggregations: [
      { operation: 'Sum', source: 'sales', target: { name: 'total', type: 'int64', nullable: false } },
    ] });
    input.nextConnection!.connect(aggregate.previousConnection!);
    aggregate.nextConnection!.connect(writeAction(workspace, 'provider_csv', 'unbatched-write', 'out.csv').previousConnection!);

    expect(() => compileWorkspace(workspace)).toThrow('Running aggregation requires Read batching.');
  });

  it.each([
    ['provider_csv', 'csv', 'accounts.csv'],
    ['provider_excel', 'excel', 'accounts.xlsx'],
  ] as const)('compiles and restores a typed composite-key join using %s', (blockType, providerType, path) => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    const source = fileProvider(workspace, 'provider_csv', 'trade-source', 'trades.csv', { schema: [
      { name: 'account', type: 'int64', nullable: false }, { name: 'symbol', type: 'string', nullable: false },
    ] });
    connectProvider(input, source);

    const join = workspace.newBlock('pipeline_join');
    join.data = JSON.stringify({
      keys: [{ leftColumn: 'account', rightColumn: 'account_id' }, { leftColumn: 'symbol', rightColumn: 'ticker' }],
      joinColumns: [{ source: 'region', target: { name: 'region', type: 'string', nullable: true } }],
      joinType: 'Left',
    });
    const right = fileProvider(workspace, blockType, 'account-reference', path, { schema: [
        { name: 'account_id', type: 'int64', nullable: false }, { name: 'ticker', type: 'string', nullable: false },
        { name: 'region', type: 'string', nullable: false },
      ] });
    connectProvider(join, right);
    input.nextConnection!.connect(join.previousConnection!);

    const output = writeAction(workspace, 'provider_csv', 'enriched-write', 'enriched.csv');
    join.nextConnection!.connect(output.previousConnection!);

    const compiled = compileWorkspace(workspace);
    expect(compiled.steps[1]).toMatchObject({
      type: 'join', provider: { providerType }, joinType: 'Left',
      keys: [{ leftColumn: 'account', rightColumn: 'account_id' }, { leftColumn: 'symbol', rightColumn: 'ticker' }],
    });
    expect(inferSchemas(compiled)[1].output.map(column => column.name)).toEqual(['account', 'symbol', 'region']);
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(compiled), restored);
      expect(compileWorkspace(restored)).toEqual(compiled);
    } finally { restored.dispose(); }
  });

  it.each(pipelineTemplates)('round-trips the $name starter template as Blockly blocks', template => {
    workspace.clear();
    Blockly.serialization.workspaces.load(restoreEnvironmentBlocks(
      definitionToWorkspace(template.definition), template.environments ?? {},
    ), workspace);
    const compiled = compileWorkspace(workspace);
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(compiled), restored);

      expect(compileWorkspace(restored)).toEqual(compiled);
    } finally { restored.dispose(); }
    expect(compiled.steps.map(step => step.type)).toEqual(template.definition.steps.map(step => step.type));
    expect(workspace.getTopBlocks(false).map(block => block.type)).toContain(
      template.definition.steps[0].type === 'read' ? 'pipeline_read' : `pipeline_${template.definition.steps[0].type}`,
    );
    expect(workspace.getBlocksByType('define_secret', false).map(block => {
      const name = compileText(block.getInputTargetBlock('NAME'));
      return name.kind === 'literal' ? name.value : '';
    })).toEqual(template.definition.secretNames ?? []);
    const declarations = workspace.getTopBlocks(false).filter(block =>
      ['define_environment', 'define_environment_variable', 'define_secret'].includes(block.type));
    const pipeline = workspace.getTopBlocks(false).find(block => block.type.startsWith('pipeline_'));
    if (pipeline && declarations.length) {
      const pipelineY = pipeline.getRelativeToSurfaceXY().y;
      expect(declarations.every(block => block.getRelativeToSurfaceXY().y < pipelineY)).toBe(true);
    }
  });

  it('migrates saved environment values into editable Blockly declaration blocks', () => {
    const source = new Blockly.Workspace();
    const state = Blockly.serialization.workspaces.save(source) as Record<string, unknown>;
    source.dispose();
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(restoreEnvironmentBlocks(state, { test: { INPUT_FILE: 'orders.csv' } }), restored);
      expect(compileEnvironments(restored)).toEqual({ test: { INPUT_FILE: 'orders.csv' } });
      expect(restored.getBlocksByType('define_environment', false)).toHaveLength(1);
      expect(restored.getBlocksByType('define_environment_variable', false)).toHaveLength(1);
    } finally { restored.dispose(); }
  });

  it('compiles and restores a CSV output block', () => {
    const previous = workspace.getBlockById('parquet')!.previousConnection!.targetConnection!;
    workspace.getBlockById('parquet')!.dispose();
    const output = writeAction(workspace, 'provider_csv', 'result-write', 'result.csv');
    previous.connect(output.previousConnection!);
    const definition = compileWorkspace(workspace);
    expect(definition.steps.at(-1)).toMatchObject({ type: 'write', provider: { providerType: 'csv', delimiter: ',', hasHeader: true, pathExpression: { kind: 'literal', value: 'result.csv' } } });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it.each(['parquetInput', 'excelInput'] as const)('compiles and restores %s input with Excel output', inputType => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    const provider = fileProvider(workspace, inputType === 'excelInput' ? 'provider_excel' : 'provider_parquet', 'source-provider',
      inputType === 'excelInput' ? 'source.xlsx' : 'source.parquet', { schema: [{ name: 'name', type: 'string', nullable: false }], sheet: 'Source' });
    if (inputType === 'excelInput') provider.getInputTargetBlock('SHEET')!.setFieldValue('Source', 'VALUE');
    connectProvider(input, provider);
    const output = writeAction(workspace, 'provider_excel', 'excel-write', 'output.xls', { schema: [], sheet: 'Results' });
    const outputProvider = output.getInputTargetBlock('PROVIDER')!;
    outputProvider.getInputTargetBlock('SHEET')!.setFieldValue('Results', 'VALUE');
    input.nextConnection!.connect(output.previousConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps[0]).toMatchObject({ type: 'read', provider: { providerType: inputType === 'excelInput' ? 'excel' : 'parquet', schema: [{ name: 'name', type: 'string' }] } });
    expect(definition.steps[1]).toMatchObject({ type: 'write', provider: { providerType: 'excel', sheet: 'Results', hasHeader: true } });
    if (inputType === 'excelInput') expect(definition.steps[0]).toMatchObject({ provider: { sheet: 'Source' } });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('compiles and restores API input with nested data path and OAuth settings', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock('provider_api');
    provider.data = JSON.stringify({
      schema: [{ name: 'id', type: 'string', nullable: true, typeVariable: '${env.COLUMN_TYPE}', nullableVariable: '${env.COLUMN_NULLABLE}' }],
      api: { url: 'https://example.com/items', dataPath: 'result.items', method: 'GET', methodVariable: '${var.API_METHOD}', format: 'json', authentication: 'oauth2',
        oauthTokenUrl: 'https://example.com/token', clientId: 'client', clientSecret: '${secret.CLIENT_SECRET}', nextPath: 'links.next', useLinkHeader: true, useLinkHeaderVariable: '${env.LINK_HEADER}' },
    });
    connectProvider(input, provider);
    const output = writeAction(workspace, 'provider_csv', 'items-write', 'items.csv', { hasHeaderVariable: '${env.HAS_HEADER}' });
    input.nextConnection!.connect(output.previousConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps[0]).toMatchObject({ type: 'read', provider: {
      providerType: 'api', url: 'https://example.com/items', dataPath: 'result.items', method: '${var.API_METHOD}', authentication: 'oauth2',
      nextPath: 'links.next', useLinkHeader: true, useLinkHeaderVariable: '${env.LINK_HEADER}',
      schema: [{ name: 'id', type: 'string', nullable: true, typeVariable: '${env.COLUMN_TYPE}', nullableVariable: '${env.COLUMN_NULLABLE}' }],
    } });
    expect(definition.steps[1]).toMatchObject({ type: 'write', provider: { providerType: 'csv', hasHeaderVariable: '${env.HAS_HEADER}' } });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('compiles and restores an API Write provider with a batch payload setting', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    connectProvider(input, fileProvider(workspace, 'provider_csv', 'api-source', 'orders.csv', { schema: [
      { name: 'id', type: 'int64', nullable: false }, { name: 'name', type: 'string', nullable: false },
    ] }));
    const write = workspace.newBlock('pipeline_write');
    const provider = workspace.newBlock('provider_api', 'api-destination');
    provider.data = JSON.stringify({ api: {
      url: 'https://example.test/items', authentication: 'bearer', token: '${secret.API_TOKEN}',
      writeMethod: 'PATCH', batchSize: 2, headers: { 'X-Source': 'pipeline' },
    } });
    connectProvider(write, provider);
    input.nextConnection!.connect(write.previousConnection!);

    const definition = compileWorkspace(workspace);

    expect(definition.steps[1]).toMatchObject({ type: 'write', provider: {
      providerType: 'api', method: 'PATCH', batchSize: 2, schema: [], body: '', headers: { 'X-Source': 'pipeline' },
    } });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('compiles and restores PostgreSQL input and resolves discovery variables', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock('provider_postgres');
    provider.data = JSON.stringify({ schema: [{ name: 'id', type: 'int64', nullable: false }], postgres: {
      host: '', hostVariable: '${env.PG_HOST}', port: '5432', database: 'customers', username: 'reader',
      password: '${secret.PG_PASSWORD}', sslMode: 'Require', query: 'SELECT id FROM customers',
    } });
    connectProvider(input, provider);
    const output = writeAction(workspace, 'provider_csv', 'customers-write', 'customers.csv');
    input.nextConnection!.connect(output.previousConnection!);

    const variable = workspace.getVariableMap().createVariable('database');
    const assignment = workspace.newBlock('variables_set');
    assignment.setFieldValue(variable.getId(), 'VAR');
    const databaseValue = workspace.newBlock('value_literal');
    databaseValue.setFieldValue('customers', 'VALUE');
    assignment.getInput('VALUE')!.connection!.connect(databaseValue.outputConnection!);
    provider.data = JSON.stringify({ ...JSON.parse(provider.data!), postgres: { ...JSON.parse(provider.data!).postgres, databaseVariable: '${var.database}' } });

    const definition = compileWorkspace(workspace);
    expect(definition.steps[0]).toMatchObject({ type: 'read', provider: { providerType: 'postgres', host: '${env.PG_HOST}', database: '${var.database}', password: '${secret.PG_PASSWORD}' } });
    expect(resolveWorkspaceText('${var.database}@${env.PG_HOST}:${secret.PG_PASSWORD}', workspace, { dev: { PG_HOST: 'db.example' } }, 'dev'))
      .toBe('customers@db.example:${secret.PG_PASSWORD}');
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('compiles PostgreSQL write mode, target, conflict keys and variables', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    connectProvider(input, fileProvider(workspace, 'provider_csv', 'orders-source', 'orders.csv', { schema: [
      { name: 'id', type: 'int64', nullable: false }, { name: 'name', type: 'string', nullable: false },
    ] }));
    const write = workspace.newBlock('pipeline_write');
    const destination = workspace.newBlock('provider_postgres', 'orders-destination');
    destination.data = JSON.stringify({ postgres: {
      host: 'db.example', port: '5432', database: 'sales', username: 'writer', password: '${secret.PG_PASSWORD}', sslMode: 'Require',
      targetSchemaVariable: '${env.PG_SCHEMA}', targetTable: 'orders', writeMode: 'Upsert', destination: 'Staging', conflictColumns: ['id'],
    } });
    connectProvider(write, destination);
    input.nextConnection!.connect(write.previousConnection!);

    const definition = compileWorkspace(workspace);

    expect(definition.steps[1]).toMatchObject({ type: 'write', provider: {
      providerType: 'postgres', query: '', schema: [], writeMode: 'Upsert', destination: 'Staging',
      targetSchema: '${env.PG_SCHEMA}', targetTable: 'orders', conflictColumns: ['id'],
    } });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }

    destination.data = JSON.stringify({ postgres: { ...JSON.parse(destination.data!).postgres, conflictColumns: [] } });
    expect(() => compileWorkspace(workspace)).toThrow('Select one or more output columns for the PostgreSQL upsert conflict key.');
  });

  it.each([
    ['SQL Server', 'provider_sqlserver', 'sqlserver', {
      host: '${env.SQLSERVER_HOST}', port: '1433', database: 'sales', username: 'reader',
      password: '${secret.SQLSERVER_PASSWORD}', query: 'SELECT id FROM customers',
    }, { providerType: 'sqlserver', host: '${env.SQLSERVER_HOST}', password: '${secret.SQLSERVER_PASSWORD}' }],
    ['SQLite', 'provider_sqlite', 'sqlite', {
      path: 'sales.db', query: 'SELECT id FROM customers',
    }, { providerType: 'sqlite', path: 'sales.db', query: 'SELECT id FROM customers' }],
    ['Oracle', 'provider_oracle', 'oracle', {
      host: 'oracle.example', port: '1521', serviceName: 'FREEPDB1', username: 'reader',
      password: '${secret.ORACLE_PASSWORD}', query: 'SELECT id FROM customers',
    }, { providerType: 'oracle', serviceName: 'FREEPDB1', password: '${secret.ORACLE_PASSWORD}' }],
    ['MongoDB', 'provider_mongodb', 'mongodb', {
      connectionUri: '${secret.MONGODB_URI}', database: 'sales', collection: 'customers',
      query: '[{"$match":{"active":true}}]',
    }, { providerType: 'mongodb', connectionUri: '${secret.MONGODB_URI}', collection: 'customers' }],
  ] as const)('compiles, serializes and restores %s sources', (_label, blockType, settingsKey, settings, expected) => {
    workspace.clear();
    const read = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock(blockType);
    provider.data = JSON.stringify({ schema: [{ name: 'id', type: 'int64', nullable: false }], [settingsKey]: settings });
    connectProvider(read, provider);
    const output = writeAction(workspace, 'provider_csv', 'database-source-output', 'database-source.csv');
    read.nextConnection!.connect(output.previousConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps[0]).toMatchObject({ type: 'read', provider: expected });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it.each([
    ['SQL Server', 'provider_sqlserver', 'sqlserver', {
      host: 'db.example', port: '1433', database: 'sales', username: 'writer', password: '${secret.SQLSERVER_PASSWORD}',
      targetSchema: 'dbo', targetTable: 'orders', writeMode: 'Upsert', destination: 'Staging', conflictColumns: ['id'],
    }, { providerType: 'sqlserver', query: '', schema: [], writeMode: 'Upsert', destination: 'Staging', targetSchema: 'dbo' }],
    ['SQLite', 'provider_sqlite', 'sqlite', {
      path: 'sales.db', targetTable: 'orders', writeMode: 'Upsert', destination: 'Staging', conflictColumns: ['id'],
    }, { providerType: 'sqlite', query: '', schema: [], writeMode: 'Upsert', destination: 'Staging', targetTable: 'orders' }],
    ['Oracle', 'provider_oracle', 'oracle', {
      host: 'oracle.example', port: '1521', serviceName: 'FREEPDB1', username: 'writer',
      password: '${secret.ORACLE_PASSWORD}', targetSchema: 'APP', targetTable: 'orders', writeMode: 'Upsert', conflictColumns: ['id'],
    }, { providerType: 'oracle', query: '', schema: [], writeMode: 'Upsert', targetSchema: 'APP' }],
    ['MongoDB', 'provider_mongodb', 'mongodb', {
      connectionUri: '${secret.MONGODB_URI}', database: 'sales', collection: 'orders', writeMode: 'Upsert', keyColumns: ['id'],
    }, { providerType: 'mongodb', query: '[]', schema: [], writeMode: 'Upsert', keyColumns: ['id'] }],
  ] as const)('compiles and restores %s upsert destinations', (_label, blockType, settingsKey, settings, expected) => {
    workspace.clear();
    const read = workspace.newBlock('pipeline_read');
    const source = fileProvider(workspace, 'provider_csv', 'database-write-source', 'input.csv', { schema: [
      { name: 'id', type: 'int64', nullable: false }, { name: 'name', type: 'string', nullable: false },
    ] });
    connectProvider(read, source);
    const write = workspace.newBlock('pipeline_write');
    const provider = workspace.newBlock(blockType, 'database-write-destination');
    provider.data = JSON.stringify({ [settingsKey]: settings });
    connectProvider(write, provider);
    read.nextConnection!.connect(write.previousConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps[1]).toMatchObject({ type: 'write', provider: expected });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('round-trips RabbitMQ providers, secret references, ack settings and a manual-stop criterion', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    input.data = JSON.stringify({ batchSize: 10, maxBatchIntervalMilliseconds: 250 });
    const stop = workspace.newBlock('criteria_manual_stop');
    input.getInput('CRITERIA')!.connection!.connect(stop.outputConnection!);
    const provider = workspace.newBlock('provider_rabbitmq');
    provider.data = JSON.stringify({ schema: [{ name: 'id', type: 'int64', nullable: false }], rabbitmq: {
      host: '', hostVariable: '${env.RABBIT_HOST}', port: '5671', username: 'pipeline',
      password: '${secret.RABBIT_PASSWORD}', virtualHost: '/', queue: 'orders', idleTimeoutMilliseconds: 5000,
      acknowledgmentMode: 'AfterDownstreamCommit', invalidMessageBehavior: 'WarnAndSkip', sslEnabled: true,
    } });
    connectProvider(input, provider);
    const output = writeAction(workspace, 'provider_csv', 'rabbit-output', 'orders.csv');
    input.nextConnection!.connect(output.previousConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps[0]).toMatchObject({
      type: 'read', criteria: { kind: 'manualStop' }, batchSize: 10,
      provider: { providerType: 'rabbitmq', host: '${env.RABBIT_HOST}', password: '${secret.RABBIT_PASSWORD}',
        queue: 'orders', acknowledgmentMode: 'AfterDownstreamCommit', sslEnabled: true },
    });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('round-trips Kafka read and write settings including secrets and message keys', () => {
    workspace.clear();
    const input = workspace.newBlock('pipeline_read');
    const source = workspace.newBlock('provider_kafka');
    source.data = JSON.stringify({ schema: [{ name: 'id', type: 'int64', nullable: false }], kafka: {
      bootstrapServersVariable: '${env.KAFKA_SERVERS}', topic: 'orders', groupId: 'workers', securityProtocol: 'SaslSsl',
      saslMechanism: 'ScramSha512', username: 'client', password: '${secret.KAFKA_PASSWORD}', initialOffset: 'Earliest',
      idleTimeoutMilliseconds: 2500, acknowledgmentMode: 'OnReceipt', invalidMessageBehavior: 'WarnAndSkip',
    } });
    connectProvider(input, source);
    const output = workspace.newBlock('pipeline_write');
    const destination = workspace.newBlock('provider_kafka');
    destination.data = JSON.stringify({ kafka: { bootstrapServers: 'broker:9092', topic: 'output', keyColumn: 'id', publishUpdateEvents: true } });
    connectProvider(output, destination);
    input.nextConnection!.connect(output.previousConnection!);
    const definition = compileWorkspace(workspace);
    expect(definition.steps[0]).toMatchObject({ provider: { providerType: 'kafka', bootstrapServers: '${env.KAFKA_SERVERS}',
      password: '${secret.KAFKA_PASSWORD}', initialOffset: 'Earliest', acknowledgmentMode: 'OnReceipt' } });
    expect(definition.steps[1]).toMatchObject({ provider: { providerType: 'kafka', keyColumn: 'id', publishUpdateEvents: true } });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
    } finally { restored.dispose(); }
  });

  it('rejects Kafka SASL credentials that are not secret references', () => {
    const input = workspace.getBlocksByType('pipeline_read', false)[0];
    input.getInputTargetBlock('PROVIDER')!.dispose();
    const provider = workspace.newBlock('provider_kafka');
    provider.data = JSON.stringify({ schema: [{ name: 'id', type: 'int64', nullable: false }], kafka: {
      bootstrapServers: 'broker:9092', topic: 'orders', groupId: 'workers', securityProtocol: 'SaslSsl',
      username: 'client', password: 'plaintext',
    } });
    connectProvider(input, provider);
    expect(() => compileWorkspace(workspace)).toThrow('password secret');
  });

  it('compiles native variable assignments and references, including renaming and restored definitions', () => {
    const variable = workspace.getVariableMap().createVariable('filename');
    const assignment = workspace.newBlock('variables_set');
    assignment.setFieldValue(variable.getId(), 'VAR');
    const value = workspace.newBlock('value_literal');
    value.setFieldValue('renamed.csv', 'VALUE');
    assignment.getInput('VALUE')!.connection!.connect(value.outputConnection!);
    const csv = workspace.getBlockById('csv-provider')!;
    csv.getInputTargetBlock('PATH')!.dispose();
    const reference = workspace.newBlock('variables_get');
    reference.setFieldValue(variable.getId(), 'VAR');
    csv.getInput('PATH')!.connection!.connect(reference.outputConnection!);
    workspace.getVariableMap().renameVariable(variable, 'input_file');

    const definition = compileWorkspace(workspace);
    expect(definition.variables).toEqual([{ name: 'input_file', value: { kind: 'literal', id: value.id, value: 'renamed.csv' } }]);
    expect(definition.steps[0]).toMatchObject({ provider: { pathExpression: { kind: 'variable', name: 'input_file' } } });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
      expect(restored.getBlocksByType('variables_set', false)).toHaveLength(1);
      expect(restored.getBlocksByType('variables_get', false)).toHaveLength(1);
    } finally { restored.dispose(); }
  });

  it('compiles split environment declarations and static value expressions', () => {
    workspace.clear();
    const environment = workspace.newBlock('define_environment');
    const environmentName = workspace.newBlock('value_literal');
    environmentName.setFieldValue('test', 'VALUE');
    environment.getInput('NAME')!.connection!.connect(environmentName.outputConnection!);
    const variable = workspace.newBlock('define_environment_variable');
    const inputs = [
      ['ENVIRONMENT', 'test'],
      ['NAME', 'INPUT_FILE'],
      ['VALUE', 'orders.csv'],
    ] as const;
    for (const [input, value] of inputs) {
      const literal = workspace.newBlock('value_literal');
      literal.setFieldValue(value, 'VALUE');
      variable.getInput(input)!.connection!.connect(literal.outputConnection!);
    }
    expect(compileEnvironments(workspace)).toEqual({ test: { INPUT_FILE: 'orders.csv' } });
  });

  it('rejects textual variable, environment, and secret references in Text blocks', () => {
    for (const text of ['${secret.API_KEY}', '${env.OUTPUT_PATH}', '${var.destination}']) {
      const value = workspace.newBlock('value_literal');
      value.setFieldValue(text, 'VALUE');
      expect(() => compileText(value)).toThrow('Use Environment Variable, Secret, or variable value blocks');
      value.dispose();
    }
  });

  it('rejects multiple assignments to the same variable', () => {
    const variable = workspace.getVariableMap().createVariable('name');
    for (const text of ['a', 'b']) {
      const assignment = workspace.newBlock('variables_set');
      assignment.setFieldValue(variable.getId(), 'VAR');
      const value = workspace.newBlock('value_literal');
      value.setFieldValue(text, 'VALUE');
      assignment.getInput('VALUE')!.connection!.connect(value.outputConnection!);
    }
    expect(() => compileWorkspace(workspace)).toThrow('Variable names must be nonempty and unique');
  });

  it('compiles native variable assignments connected within the pipeline chain', () => {
    const variable = workspace.getVariableMap().createVariable('filename');
    const assignment = workspace.newBlock('variables_set');
    assignment.setFieldValue(variable.getId(), 'VAR');
    const value = workspace.newBlock('value_literal');
    value.setFieldValue('input.csv', 'VALUE');
    assignment.getInput('VALUE')!.connection!.connect(value.outputConnection!);
    const csv = workspace.getBlockById('csv')!;
    const next = csv.nextConnection!.targetConnection!;
    csv.nextConnection!.disconnect();
    csv.nextConnection!.connect(assignment.previousConnection!);
    assignment.nextConnection!.connect(next);

    const definition = compileWorkspace(workspace);
    expect(definition.variables).toEqual([{ name: 'filename', value: { kind: 'literal', id: value.id, value: 'input.csv' } }]);
    expect(definition.steps.map(step => step.type)).toEqual(['read', 'filter', 'write']);
  });

  it('connects text expressions to comparison inputs and UTC format', () => {
    const predicate = workspace.getBlockById('adults')!.getInputTargetBlock('CRITERIA')!;
    predicate.getInputTargetBlock('COLUMN')!.dispose();
    predicate.getInputTargetBlock('VALUE')!.dispose();
    const environment = workspace.newBlock('value_current_environment');
    predicate.getInput('COLUMN')!.connection!.connect(environment.outputConnection!);
    const utc = workspace.newBlock('value_utc');
    const format = workspace.newBlock('value_literal');
    format.setFieldValue('yyyy', 'VALUE');
    utc.getInput('FORMAT')!.connection!.connect(format.outputConnection!);
    predicate.getInput('VALUE')!.connection!.connect(utc.outputConnection!);

    const definition = compileWorkspace(workspace);
    expect(definition.steps[1]).toMatchObject({ criteria: {
      columnExpression: { kind: 'environment', name: { kind: 'literal', value: 'CURRENT_ENVIRONMENT' } },
      valueExpression: { kind: 'utc', format: { kind: 'literal', value: 'yyyy' } },
    } });
    const restored = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), restored);
      expect(compileWorkspace(restored)).toEqual(definition);
      expect(restored.getBlocksByType('value_current_environment', false)).toHaveLength(1);
    } finally { restored.dispose(); }
  });

  it('provides a shadow format example for UTC now', () => {
    const utc = workspace.newBlock('value_utc');
    const format = utc.getInputTargetBlock('FORMAT');
    expect(format?.isShadow()).toBe(true);
    expect(format?.type).toBe('value_literal');
    expect(format?.getFieldValue('VALUE')).toBe('yyyyMMdd_HHmmss');
  });

  it('rebuilds Blockly state from the executable definition with stable step IDs', () => {
    const definition = compileWorkspace(workspace);
    const rebuilt = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), rebuilt);
      expect(compileWorkspace(rebuilt)).toEqual(definition);
      expect(rebuilt.getBlockById('csv')).not.toBeNull();
      expect(rebuilt.getBlockById('adults')).not.toBeNull();
      expect(rebuilt.getBlockById('parquet')).not.toBeNull();
    } finally { rebuilt.dispose(); }
  });

  it('rebuilds map steps and nested filter expressions', () => {
    const definition: Definition = { formatVersion: 1, variables: [], steps: [
      { type: 'read', id: 'predicate-1', criteria: { kind: 'endOfInput' }, provider: { providerType: 'csv', id: 'predicate-1-provider', path: 'expression', pathExpression: { kind: 'literal', id: 'predicate-1-path', value: 'input.csv' }, delimiter: ',', hasHeader: true,
        schema: [{ name: 'age', type: 'int64', nullable: false, precision: 18, scale: 2 }] } },
      { type: 'map', id: 'map', mappings: [{ source: 'age', target: { name: 'years', type: 'int64', nullable: false, precision: 18, scale: 2 }, format: null }] },
      { type: 'filter', id: 'filter', criteria: { kind: 'logical', operator: 'and', children: [
        { kind: 'null', column: 'years', isNull: false },
        { kind: 'logical', operator: 'not', children: [{ kind: 'compare', column: 'years', operator: 'less', value: '18' }] },
      ] } },
      { type: 'write', id: 'parquet', provider: { providerType: 'parquet', id: 'parquet-provider', path: 'expression', pathExpression: { kind: 'literal', id: 'parquet-path', value: 'output.parquet' } } },
    ] };
    const rebuilt = new Blockly.Workspace();
    try {
      Blockly.serialization.workspaces.load(definitionToWorkspace(definition), rebuilt);
      expect(compileWorkspace(rebuilt)).toEqual(definition);
    } finally { rebuilt.dispose(); }
  });

  it('rejects disconnected blocks rather than silently ignoring them', () => {
    workspace.newBlock('pipeline_map');
    expect(() => compileWorkspace(workspace)).toThrow('Connect all blocks');
  });

  it('rejects a filter without its expression', () => {
    workspace.getBlockById('adults')!.getInputTargetBlock('CRITERIA')!.dispose();
    expect(() => compileWorkspace(workspace)).toThrow('Connect a boolean criterion');
  });

  it('rejects malformed schemas before calling the backend', () => {
    workspace.getBlockById('csv-provider')!.data = JSON.stringify({ schema: [{ name: 'age', type: 'executable-code', nullable: false }] });
    expect(() => compileWorkspace(workspace)).toThrow('Define or discover');
  });

  it('round-trips an unavailable plugin provider without changing its opaque configuration', () => {
    const config = { endpoint: '${env.ENDPOINT}', password: '${secret.PASSWORD}', options: { mode: 'safe' } };
    const definition: Definition = { formatVersion: 1, steps: [
      { type: 'read', id: 'read-plugin', provider: { providerType: 'plugin', id: 'plugin-source', moduleId: 'example.module', kindId: 'source',
        configVersion: 3, config, schema: [{ name: 'id', type: 'string', nullable: false }] } },
      { type: 'write', id: 'write-csv', provider: { providerType: 'csv', id: 'csv-output', path: 'output.csv', schema: [], delimiter: ',', hasHeader: true } },
    ] };
    Blockly.serialization.workspaces.load(definitionToWorkspace(definition) as never, workspace);

    expect(compileWorkspace(workspace).steps[0]).toMatchObject({ provider: {
      providerType: 'plugin', moduleId: 'example.module', kindId: 'source', configVersion: 3, config, schema: [{ name: 'id' }],
    } });
  });

  it('round-trips the Oracle demo template without losing environment references', () => {
    const template = pipelineTemplates.find(item => item.id === 'oracle-demo-orders')!;
    workspace.clear();

    Blockly.serialization.workspaces.load(definitionToWorkspace(template.definition), workspace);

    const compiled = compileWorkspace(workspace);
    expect(compiled.steps[0]).toEqual(template.definition.steps[0]);
    expect(compiled.steps.at(-1)).toMatchObject({
      type: 'write', provider: { providerType: 'csv', pathExpression: { kind: 'environment', name: { kind: 'literal', value: 'OUTPUT_FILE' } } },
    });
  });

  it('keeps upstream columns available while a new map is still unconfigured', () => {
    const output = workspace.getBlockById('parquet')!;
    const previous = output.previousConnection!.targetConnection!;
    output.previousConnection!.disconnect();
    const map = workspace.newBlock('pipeline_map');
    previous.connect(map.previousConnection!);
    map.nextConnection!.connect(output.previousConnection!);
    expect(() => compileWorkspace(workspace)).toThrow('Configure at least one valid mapping');
    expect(schemaBefore(map).map(c => c.name)).toEqual(['id', 'name', 'age', 'country']);
  });
});
