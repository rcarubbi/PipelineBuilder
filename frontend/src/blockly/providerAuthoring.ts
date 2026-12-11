import type { Block } from 'blockly/core';
import { api } from '../pipeline/api';
import type { Column, DataProvider, TextExpression } from '../pipeline/types';
import { getBlockData, updateBlockData, validColumn, type BlockData } from './blockData';
import { providerTypes, providers, providerKind, providerKindForBlock, type ProviderType } from '../pipeline/providers';

export function providerRole(block: Block) {
  if (block.type === 'pipeline_write') return 'write';
  switch (block.getParent()?.type) {
    case 'pipeline_read':
    case 'trigger_reactiveStart': return 'read';
    case 'pipeline_join':
    case 'pipeline_lookup': return 'reference';
    case 'pipeline_write':
    case 'trigger_reactiveStop': return 'write';
    default: return undefined;
  }
}

export function fileProviderFormat(block: Block) {
  switch (block.type) {
    case 'provider_csv': return 'csv';
    case 'provider_parquet': return 'parquet';
    case 'provider_excel': return 'excel';
    default: return undefined;
  }
}

export function selectManagedInput(block: Block, file: { id: string; name: string; pipelineId: string | null }) {
  const input = block.getInput('PATH');
  if (!input) return;
  const current = block.getInputTargetBlock('PATH');
  if (current?.type === 'value_literal') current.setFieldValue(file.name, 'VALUE');
  else {
    current?.dispose();
    const literal = block.workspace.newBlock('value_literal');
    literal.setFieldValue(file.name, 'VALUE');
    if (input.connection && literal.outputConnection) input.connection.connect(literal.outputConnection);
  }
  const extension = file.name.slice(file.name.lastIndexOf('.'));
  updateBlockData(block, {
    managedInputPath: `managed:${file.pipelineId ?? 'shared'}:${file.id}${extension}`,
    managedInputName: file.name,
    managedInputId: file.id,
    ...(block.type.startsWith('provider_') && fileProviderFormat(block) ? { schema: [] } : {}),
  });
}

export function clearManagedInput(block: Block) {
  updateBlockData(block, { managedInputPath: '', managedInputName: '', managedInputId: '' });
}

function fileProviderSettings(block: Block) {
  const format = fileProviderFormat(block);
  return {
    format,
    delimiter: format === 'csv' ? (block.getInputTargetBlock('DELIMITER')?.type === 'value_literal'
      ? block.getInputTargetBlock('DELIMITER')!.getFieldValue('VALUE') : ',') : ',',
    hasHeader: format !== 'parquet' && block.getFieldValue('HEADER') === 'TRUE',
    sheet: format === 'excel' ? (block.getInputTargetBlock('SHEET')?.type === 'value_literal'
      ? block.getInputTargetBlock('SHEET')!.getFieldValue('VALUE') : 'Sheet1') : undefined,
  };
}

export type ProviderSettingsKind = 'api' | 'postgres' | 'sqlserver' | 'sqlite' | 'oracle' | 'mongodb' | 'rabbitmq' | 'kafka';

export function readProviderSettings(block: Block, kind: ProviderSettingsKind) {
  return getBlockData(block)[kind] ?? {};
}

export function updateProviderSetting(block: Block, kind: ProviderSettingsKind, name: string, value: unknown) {
  updateBlockData(block, { [kind]: { ...readProviderSettings(block, kind), [name]: value } });
}

export const apiReadDefaults = { method: 'GET', format: 'auto', authentication: 'none' } as const;

function postgresConnection(settings: Record<string, unknown>, defaultHost: string) {
  const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
  return {
    host: value('host', defaultHost), port: value('port', '5432'), database: value('database'),
    username: value('username'), password: value('password'), sslMode: value('sslMode', 'Prefer'),
    query: value('query'),
  };
}

type ProviderRole = 'read' | 'write' | 'reference';
type ProviderOf<T extends ProviderType> = Extract<DataProvider, { providerType: T }>;

interface CompileContext {
  block: Block; action: ProviderRole; data: BlockData; schema: Column[]; headerOverride: { hasHeaderVariable?: string };
  delimiterExpression?: TextExpression; sheetExpression?: TextExpression;
  hasSchema(): boolean; path(): { path: 'expression'; pathExpression: TextExpression }; schemaBefore(block: Block): Column[];
}
interface SerializeContext { pathInput: Record<string, unknown>; action: 'read' | 'write' }
interface ProviderCodec<T extends ProviderType> {
  compile(c: CompileContext): ProviderOf<T>;
  serialize(provider: ProviderOf<T>, c: SerializeContext & { textBlock: (expression: TextExpression) => Record<string, unknown> }): Record<string, unknown>;
}

const variableProperty = (value: string) => isVariableReference(value) ? { value: '', variable: value } : { value, variable: '' };

const providerCodecs: { [T in ProviderType]: ProviderCodec<T> } = {
  csv: {
    compile: ({ block, action, schema, hasSchema, path, headerOverride, delimiterExpression }) => {
      const { delimiter, hasHeader } = fileProviderSettings(block);
      if (action !== 'write' && !hasSchema()) throw new Error('Define or discover the CSV schema first.');
      return { providerType: 'csv', id: block.id, ...path(), schema, delimiter: String(delimiter), delimiterExpression, hasHeader, ...headerOverride };
    },
    serialize: (provider, { pathInput, textBlock }) => ({
      type: 'provider_csv', id: provider.id, fields: { HEADER: provider.hasHeader ? 'TRUE' : 'FALSE' },
      inputs: { ...pathInput, ...(provider.delimiterExpression ? { DELIMITER: { block: textBlock(provider.delimiterExpression) } } :
        { DELIMITER: { block: textBlock({ kind: 'literal', id: `${provider.id}-delimiter`, value: provider.delimiter }) } }) },
      data: JSON.stringify({ schema: provider.schema, hasHeaderVariable: provider.hasHeaderVariable ?? '' }),
    }),
  },
  excel: {
    compile: ({ block, action, schema, path, headerOverride, sheetExpression }) => {
      const { sheet, hasHeader } = fileProviderSettings(block);
      return { providerType: 'excel', id: block.id, ...path(), ...(action !== 'write' && schema.length ? { schema } : {}),
        sheet: String(sheet), sheetExpression, hasHeader, ...headerOverride };
    },
    serialize: (provider, { pathInput, textBlock }) => ({
      type: 'provider_excel', id: provider.id, fields: { HEADER: provider.hasHeader ? 'TRUE' : 'FALSE' },
      inputs: { ...pathInput, ...(provider.sheetExpression ? { SHEET: { block: textBlock(provider.sheetExpression) } } :
        { SHEET: { block: textBlock({ kind: 'literal', id: `${provider.id}-sheet`, value: provider.sheet }) } }) },
      data: JSON.stringify({ schema: provider.schema ?? [], hasHeaderVariable: provider.hasHeaderVariable ?? '' }),
    }),
  },
  parquet: {
    compile: ({ block, action, schema, path }) => ({ providerType: 'parquet', id: block.id, ...path(), ...(action === 'write' ? {} : { schema }) }),
    serialize: (provider, { pathInput }) => ({
      type: 'provider_parquet', id: provider.id, inputs: pathInput, data: JSON.stringify({ schema: provider.schema ?? [] }),
    }),
  },
  api: {
    compile: ({ block, action, data, schema, hasSchema }) => {
      const settings = data.api ?? {};
      const writing = action === 'write';
      const writeMethod = String(settings.writeMethod ?? 'POST');
      const batchSize = Number(settings.batchSize ?? 0);
      if (!writing && !hasSchema()) throw new Error('Define or discover the API schema first.');
      if (writing && !['POST', 'PUT', 'PATCH'].includes(writeMethod)) throw new Error('Choose POST, PUT or PATCH for the API write method.');
      if (writing && (!Number.isInteger(batchSize) || batchSize < 0 || batchSize > 1024))
        throw new Error('API batch size must be a whole number from 0 to 1024.');
      return {
        providerType: 'api', id: block.id, schema: writing ? [] : schema,
        url: String(settings.url ?? ''), dataPath: writing ? '' : String(settings.dataPath ?? ''),
        method: writing ? writeMethod : String(settings.methodVariable || settings.method || apiReadDefaults.method),
        format: writing ? 'json' : String(settings.formatVariable || settings.format || apiReadDefaults.format),
        authentication: String(settings.authenticationVariable || settings.authentication || apiReadDefaults.authentication),
        username: String(settings.username ?? ''), password: String(settings.password ?? ''),
        token: String(settings.token ?? ''), apiKeyName: String(settings.apiKeyName ?? ''), apiKey: String(settings.apiKey ?? ''),
        oauthTokenUrl: String(settings.oauthTokenUrl ?? ''), clientId: String(settings.clientId ?? ''),
        clientSecret: String(settings.clientSecret ?? ''), scope: String(settings.scope ?? ''),
        nextPath: writing ? '' : String(settings.nextPath ?? ''), useLinkHeader: !writing && Boolean(settings.useLinkHeader),
        ...(!writing && settings.useLinkHeaderVariable ? { useLinkHeaderVariable: String(settings.useLinkHeaderVariable) } : {}),
        body: writing ? '' : String(settings.body ?? ''), headers: settings.headers as Record<string, string> ?? {},
        ...(writing ? { batchSize } : {}),
      };
    },
    serialize: (provider, { action }) => {
      const output = action === 'write';
      return { type: 'provider_api', id: provider.id, data: JSON.stringify({ schema: provider.schema, api: {
        url: provider.url, dataPath: output ? '' : provider.dataPath,
        method: output || isVariableReference(provider.method) ? apiReadDefaults.method : provider.method,
        methodVariable: !output && isVariableReference(provider.method) ? provider.method : '', writeMethod: output ? provider.method : 'POST',
        batchSize: output ? provider.batchSize ?? 0 : 0,
        format: output || isVariableReference(provider.format) ? apiReadDefaults.format : provider.format,
        formatVariable: !output && isVariableReference(provider.format) ? provider.format : '',
        authentication: isVariableReference(provider.authentication) ? apiReadDefaults.authentication : provider.authentication,
        authenticationVariable: isVariableReference(provider.authentication) ? provider.authentication : '',
        username: provider.username, password: provider.password,
        token: provider.token, apiKeyName: provider.apiKeyName, apiKey: provider.apiKey, oauthTokenUrl: provider.oauthTokenUrl,
        clientId: provider.clientId, clientSecret: provider.clientSecret, scope: provider.scope, nextPath: output ? '' : provider.nextPath,
        useLinkHeader: output ? false : provider.useLinkHeader, useLinkHeaderVariable: output ? '' : provider.useLinkHeaderVariable,
        body: output ? '' : provider.body, headers: provider.headers,
      } }) };
    },
  },
  postgres: {
    compile: ({ block, action, data, schema, hasSchema, schemaBefore }) => {
      const settings = data.postgres ?? {};
      const writing = action === 'write';
      if (!writing && !hasSchema()) throw new Error('Discover or define the PostgreSQL schema first.');
      const connection = postgresConnection(settings, '');
      const read = { providerType: 'postgres' as const, id: block.id, schema, ...connection };
      if (!writing) return read;
      const writeMode = String(settings.writeMode ?? 'Insert');
      const destination = String(settings.destination ?? 'Direct');
      const conflictColumns = Array.isArray(settings.conflictColumns) ? settings.conflictColumns.filter((name): name is string => typeof name === 'string') : [];
      const targetSchema = String(settings.targetSchemaVariable ? settings.targetSchemaVariable : settings.targetSchema ?? 'public');
      const targetTable = String(settings.targetTableVariable ? settings.targetTableVariable : settings.targetTable ?? '');
      const outputSchema = schemaBefore(block);
      if (!targetSchema.trim() || !targetTable.trim()) throw new Error('Set a PostgreSQL target schema and table.');
      if (writeMode === 'Upsert' && (!conflictColumns.length || new Set(conflictColumns).size !== conflictColumns.length ||
          !conflictColumns.every(name => outputSchema.some(column => column.name === name && !column.nullable))))
        throw new Error('Select one or more output columns for the PostgreSQL upsert conflict key.');
      if (writeMode !== 'Insert' && writeMode !== 'Upsert') throw new Error('Choose Insert or Upsert for the PostgreSQL write mode.');
      if (destination !== 'Direct' && destination !== 'Staging') throw new Error('Choose Direct or Staging for the PostgreSQL destination.');
      return { ...read, schema: [], query: '', writeMode, destination, targetSchema, targetTable,
        conflictColumns: writeMode === 'Upsert' ? conflictColumns : [] };
    },
    serialize: provider => {
      const property = variableProperty;
      const host = property(provider.host), port = property(provider.port), database = property(provider.database);
      const username = property(provider.username), password = property(provider.password), sslMode = property(provider.sslMode), query = property(provider.query);
      const targetSchema = property(provider.targetSchema ?? 'public'), targetTable = property(provider.targetTable ?? '');
      return { type: 'provider_postgres', id: provider.id, data: JSON.stringify({ schema: provider.schema, postgres: {
        host: host.value, hostVariable: host.variable, port: port.value, portVariable: port.variable,
        database: database.value, databaseVariable: database.variable, username: username.value, usernameVariable: username.variable,
        password: password.value, passwordVariable: password.variable, sslMode: sslMode.value, sslModeVariable: sslMode.variable,
        query: query.value, queryVariable: query.variable,
        targetSchema: targetSchema.value, targetSchemaVariable: targetSchema.variable,
        targetTable: targetTable.value, targetTableVariable: targetTable.variable,
        writeMode: provider.writeMode ?? 'Insert', destination: provider.destination ?? 'Direct', conflictColumns: provider.conflictColumns ?? [],
      } }) };
    },
  },
  sqlserver: {
    compile: ({ block, action, data, schema, hasSchema, schemaBefore }) => {
      const settings = data.sqlserver ?? {};
      const writing = action === 'write';
      if (!writing && !hasSchema()) throw new Error('Discover or define the SQL Server schema first.');
      const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
      const connection = { host: value('host'), port: value('port', '1433'), database: value('database'),
        username: value('username'), password: value('password'), query: writing ? '' : value('query'),
        trustServerCertificate: Boolean(settings.trustServerCertificate) };
      if (!writing) return { providerType: 'sqlserver', id: block.id, schema, ...connection };
      const writeMode = value('writeMode', 'Insert');
      const destination = value('destination', 'Direct');
      const targetSchema = value('targetSchema', 'dbo');
      const targetTable = value('targetTable');
      const conflictColumns = Array.isArray(settings.conflictColumns) ? settings.conflictColumns.filter((name): name is string => typeof name === 'string') : [];
      const outputSchema = schemaBefore(block);
      if (!targetSchema.trim() || !targetTable.trim()) throw new Error('Set a SQL Server target schema and table.');
      if (writeMode === 'Upsert' && (!conflictColumns.length || new Set(conflictColumns).size !== conflictColumns.length ||
          !conflictColumns.every(name => outputSchema.some(column => column.name === name && !column.nullable))))
        throw new Error('Select non-nullable output columns for the SQL Server upsert key.');
      if (writeMode !== 'Insert' && writeMode !== 'Upsert') throw new Error('Choose Insert or Upsert for the SQL Server write mode.');
      if (destination !== 'Direct' && destination !== 'Staging') throw new Error('Choose Direct or Staging for SQL Server writes.');
      return { providerType: 'sqlserver', id: block.id, schema: [], ...connection, writeMode, destination,
        targetSchema, targetTable, conflictColumns: writeMode === 'Upsert' ? conflictColumns : [] };
    },
    serialize: provider => {
      const host = variableProperty(provider.host), port = variableProperty(provider.port), database = variableProperty(provider.database);
      const username = variableProperty(provider.username), password = variableProperty(provider.password);
      const query = variableProperty(provider.query), targetSchema = variableProperty(provider.targetSchema ?? 'dbo');
      const targetTable = variableProperty(provider.targetTable ?? '');
      return { type: 'provider_sqlserver', id: provider.id, data: JSON.stringify({ schema: provider.schema, sqlserver: {
        host: host.value, hostVariable: host.variable, port: port.value, portVariable: port.variable,
        database: database.value, databaseVariable: database.variable, username: username.value, usernameVariable: username.variable,
        password: password.value, passwordVariable: password.variable, query: query.value, queryVariable: query.variable,
        targetSchema: targetSchema.value, targetSchemaVariable: targetSchema.variable,
        targetTable: targetTable.value, targetTableVariable: targetTable.variable,
        writeMode: provider.writeMode ?? 'Insert', destination: provider.destination ?? 'Direct',
        conflictColumns: provider.conflictColumns ?? [], trustServerCertificate: provider.trustServerCertificate ?? false,
      } }) };
    },
  },
  sqlite: {
    compile: ({ block, action, data, schema, hasSchema, schemaBefore }) => {
      const settings = data.sqlite ?? {};
      const writing = action === 'write';
      if (!writing && !hasSchema()) throw new Error('Discover or define the SQLite schema first.');
      const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
      const path = value('path');
      const query = value('query');
      if (writing) {
        const writeMode = value('writeMode', 'Insert');
        const destination = value('destination', 'Direct');
        const targetTable = value('targetTable');
        const conflictColumns = Array.isArray(settings.conflictColumns) ? settings.conflictColumns.filter((name): name is string => typeof name === 'string') : [];
        const outputSchema = schemaBefore(block);
        if (!path.trim() || !targetTable.trim()) throw new Error('Set a SQLite database path and target table.');
        if (writeMode === 'Upsert' && (!conflictColumns.length || new Set(conflictColumns).size !== conflictColumns.length ||
            !conflictColumns.every(name => outputSchema.some(column => column.name === name && !column.nullable))))
          throw new Error('Select non-nullable output columns for the SQLite upsert key.');
        if (writeMode !== 'Insert' && writeMode !== 'Upsert') throw new Error('Choose Insert or Upsert for the SQLite write mode.');
        if (destination !== 'Direct' && destination !== 'Staging') throw new Error('Choose Direct or Staging for SQLite writes.');
        return { providerType: 'sqlite', id: block.id, path, query: '', schema: [], writeMode, destination, targetTable,
          conflictColumns: writeMode === 'Upsert' ? conflictColumns : [] };
      }
      if (!path.trim() || !query.trim()) throw new Error('Set a SQLite database path and SQL query.');
      return { providerType: 'sqlite', id: block.id, path, query, schema };
    },
    serialize: provider => {
      const path = variableProperty(provider.path), query = variableProperty(provider.query);
      const targetTable = variableProperty(provider.targetTable ?? '');
      return { type: 'provider_sqlite', id: provider.id, data: JSON.stringify({ schema: provider.schema, sqlite: {
        path: path.value, pathVariable: path.variable, query: query.value, queryVariable: query.variable,
        targetTable: targetTable.value, targetTableVariable: targetTable.variable,
        writeMode: provider.writeMode ?? 'Insert', destination: provider.destination ?? 'Direct',
        conflictColumns: provider.conflictColumns ?? [],
      } }) };
    },
  },
  oracle: {
    compile: ({ block, action, data, schema, hasSchema, schemaBefore }) => {
      const settings = data.oracle ?? {};
      const writing = action === 'write';
      if (!writing && !hasSchema()) throw new Error('Discover or define the Oracle schema first.');
      const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
      const connection = { host: value('host'), port: value('port', '1521'), serviceName: value('serviceName'),
        username: value('username'), password: value('password'), query: writing ? '' : value('query'),
        disableTls: Boolean(settings.disableTls) };
      if (!writing) return { providerType: 'oracle', id: block.id, schema, ...connection };
      const writeMode = value('writeMode', 'Insert');
      const targetSchema = value('targetSchema');
      const targetTable = value('targetTable');
      const conflictColumns = Array.isArray(settings.conflictColumns) ? settings.conflictColumns.filter((name): name is string => typeof name === 'string') : [];
      const outputSchema = schemaBefore(block);
      if (!targetSchema.trim() || !targetTable.trim()) throw new Error('Set an Oracle target schema and table.');
      if (writeMode === 'Upsert' && (!conflictColumns.length || new Set(conflictColumns).size !== conflictColumns.length ||
          !conflictColumns.every(name => outputSchema.some(column => column.name === name && !column.nullable))))
        throw new Error('Select non-nullable output columns for the Oracle upsert key.');
      if (writeMode !== 'Insert' && writeMode !== 'Upsert') throw new Error('Choose Insert or Upsert for the Oracle write mode.');
      return { providerType: 'oracle', id: block.id, schema: [], ...connection, writeMode, targetSchema, targetTable,
        conflictColumns: writeMode === 'Upsert' ? conflictColumns : [] };
    },
    serialize: provider => {
      const host = variableProperty(provider.host), port = variableProperty(provider.port), serviceName = variableProperty(provider.serviceName);
      const username = variableProperty(provider.username), password = variableProperty(provider.password), query = variableProperty(provider.query);
      const targetSchema = variableProperty(provider.targetSchema ?? ''), targetTable = variableProperty(provider.targetTable ?? '');
      return { type: 'provider_oracle', id: provider.id, data: JSON.stringify({ schema: provider.schema, oracle: {
        host: host.value, hostVariable: host.variable, port: port.value, portVariable: port.variable,
        serviceName: serviceName.value, serviceNameVariable: serviceName.variable,
        username: username.value, usernameVariable: username.variable, password: password.value, passwordVariable: password.variable,
        query: query.value, queryVariable: query.variable, targetSchema: targetSchema.value, targetSchemaVariable: targetSchema.variable,
        targetTable: targetTable.value, targetTableVariable: targetTable.variable, writeMode: provider.writeMode ?? 'Insert',
        conflictColumns: provider.conflictColumns ?? [], disableTls: provider.disableTls ?? false,
      } }) };
    },
  },
  mongodb: {
    compile: ({ block, action, data, schema, hasSchema, schemaBefore }) => {
      const settings = data.mongodb ?? {};
      const writing = action === 'write';
      if (!writing && !hasSchema()) throw new Error('Discover or define the MongoDB schema first.');
      const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
      const connectionUri = value('connectionUri');
      const database = value('database');
      const collection = value('collection');
      const query = value('query', '[]');
      const disableTls = Boolean(settings.disableTls);
      if (connectionUri.includes('@') && !/^\$\{secret\.[A-Za-z0-9_]{1,128}\}$/.test(connectionUri))
        throw new Error('MongoDB URIs containing credentials must use a full URI secret reference.');
      if (!writing) {
        try {
          const stages: unknown = JSON.parse(query);
          if (!Array.isArray(stages) || stages.some(stage => !stage || typeof stage !== 'object' || Array.isArray(stage)))
            throw new Error();
        } catch { throw new Error('Enter a valid JSON array of MongoDB aggregation stages.'); }
        return { providerType: 'mongodb', id: block.id, connectionUri, database, collection, query, schema, disableTls };
      }
      const writeMode = value('writeMode', 'Insert');
      const keyColumns = Array.isArray(settings.keyColumns) ? settings.keyColumns.filter((name): name is string => typeof name === 'string') : [];
      const outputSchema = schemaBefore(block);
      if (!connectionUri.trim() || !database.trim() || !collection.trim()) throw new Error('Set a MongoDB URI, database and collection.');
      if (writeMode !== 'Insert' && writeMode !== 'Upsert') throw new Error('Choose Insert or Upsert for MongoDB writes.');
      if (writeMode === 'Upsert' && (!keyColumns.length || new Set(keyColumns).size !== keyColumns.length ||
          !keyColumns.every(name => outputSchema.some(column => column.name === name && !column.nullable))))
        throw new Error('Select non-nullable output columns for the MongoDB upsert key.');
      return { providerType: 'mongodb', id: block.id, connectionUri, database, collection, query: '[]', schema: [], disableTls,
        writeMode, keyColumns: writeMode === 'Upsert' ? keyColumns : [] };
    },
    serialize: provider => {
      const uri = variableProperty(provider.connectionUri), database = variableProperty(provider.database);
      const collection = variableProperty(provider.collection), query = variableProperty(provider.query);
      return { type: 'provider_mongodb', id: provider.id, data: JSON.stringify({ schema: provider.schema, mongodb: {
        connectionUri: uri.value, connectionUriVariable: uri.variable,
        database: database.value, databaseVariable: database.variable,
        collection: collection.value, collectionVariable: collection.variable,
        query: query.value, queryVariable: query.variable,
        writeMode: provider.writeMode ?? 'Insert', keyColumns: provider.keyColumns ?? [], disableTls: provider.disableTls ?? false,
      } }) };
    },
  },
  rabbitmq: {
    compile: ({ block, action, data, schema, hasSchema }) => {
      if (action === 'reference') throw new Error('Lookup and Join need a bounded reference dataset. Use a materialized snapshot instead of a live queue.');
      const settings = data.rabbitmq ?? {};
      const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
      const control = ['trigger_reactiveStart', 'trigger_reactiveStop'].includes(block.getParent()?.type ?? '');
      if (action !== 'write' && !control && !hasSchema()) throw new Error('Define the RabbitMQ message schema first.');
      return {
        providerType: 'rabbitmq', id: block.id, schema: action === 'write' ? [] : schema,
        host: value('host'), port: value('port', '5672'), username: value('username'),
        password: value('password'), virtualHost: value('virtualHost', '/'),
        queue: value('queue'), exchange: value('exchange'), routingKey: value('routingKey'),
        idleTimeoutMilliseconds: Number(settings.idleTimeoutMilliseconds ?? 5000),
        acknowledgmentMode: String(settings.acknowledgmentMode ?? 'AfterDownstreamCommit') as 'AfterDownstreamCommit' | 'OnReceipt',
        invalidMessageBehavior: String(settings.invalidMessageBehavior ?? 'Fail') as 'Fail' | 'WarnAndSkip',
        sslEnabled: Boolean(settings.sslEnabled),
        publishUpdateEvents: action === 'write' && Boolean(settings.publishUpdateEvents),
      };
    },
    serialize: provider => {
      const property = variableProperty;
      const host = property(provider.host), port = property(provider.port), username = property(provider.username);
      const password = property(provider.password), virtualHost = property(provider.virtualHost);
      const queue = property(provider.queue), exchange = property(provider.exchange), routingKey = property(provider.routingKey);
      return { type: 'provider_rabbitmq', id: provider.id, data: JSON.stringify({ schema: provider.schema, rabbitmq: {
        host: host.value, hostVariable: host.variable, port: port.value, portVariable: port.variable,
        username: username.value, usernameVariable: username.variable, password: password.value, passwordVariable: password.variable,
        virtualHost: virtualHost.value, virtualHostVariable: virtualHost.variable,
        queue: queue.value, queueVariable: queue.variable, exchange: exchange.value, exchangeVariable: exchange.variable,
        routingKey: routingKey.value, routingKeyVariable: routingKey.variable,
        idleTimeoutMilliseconds: provider.idleTimeoutMilliseconds ?? 5000,
        acknowledgmentMode: provider.acknowledgmentMode ?? 'AfterDownstreamCommit',
        invalidMessageBehavior: provider.invalidMessageBehavior ?? 'Fail',
        sslEnabled: provider.sslEnabled ?? false,
        publishUpdateEvents: provider.publishUpdateEvents ?? false,
      } }) };
    },
  },
  kafka: {
    compile: ({ block, action, data, schema, hasSchema, schemaBefore }) => {
      if (action === 'reference') throw new Error('Lookup and Join need a bounded reference dataset. Use a materialized snapshot instead of a live topic.');
      const settings = data.kafka ?? {};
      const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
      const writing = action === 'write';
      const control = ['trigger_reactiveStart', 'trigger_reactiveStop'].includes(block.getParent()?.type ?? '');
      const bootstrapServers = value('bootstrapServers'), topic = value('topic'), groupId = value('groupId');
      const securityProtocol = value('securityProtocol', 'Plaintext'), saslMechanism = value('saslMechanism', 'Plain');
      const username = value('username'), password = value('password'), initialOffset = value('initialOffset', 'Latest');
      const idleTimeoutMilliseconds = Number(settings.idleTimeoutMilliseconds ?? 5000);
      const acknowledgmentMode = value('acknowledgmentMode', 'AfterDownstreamCommit');
      const invalidMessageBehavior = value('invalidMessageBehavior', 'Fail');
      const keyColumn = value('keyColumn');
      if (!bootstrapServers.trim() || !topic.trim()) throw new Error('Kafka needs bootstrap servers and a topic.');
      if (!isVariableReference(securityProtocol) && !['Plaintext', 'Ssl', 'SaslPlaintext', 'SaslSsl'].includes(securityProtocol)) throw new Error('Choose a supported Kafka security protocol.');
      if (control && !isVariableReference(saslMechanism) && !['Plain', 'ScramSha256', 'ScramSha512'].includes(saslMechanism))
        throw new Error('Choose a supported Kafka SASL mechanism.');
      if (control && password && !/^\$\{secret\.[A-Za-z0-9_]{1,128}\}$/.test(password))
        throw new Error('Kafka password must be a secret reference.');
      if (securityProtocol.startsWith('Sasl') && (!['Plain', 'ScramSha256', 'ScramSha512'].includes(saslMechanism) || !username.trim() || !/^\$\{secret\.[A-Za-z0-9_]{1,128}\}$/.test(password)))
        throw new Error('Kafka SASL needs a supported mechanism, username and password secret.');
      if (control && !isVariableReference(initialOffset) && !['Latest', 'Earliest'].includes(initialOffset))
        throw new Error('Choose a supported Kafka initial offset.');
      if (!writing && !control) {
        if (!groupId.trim()) throw new Error('Kafka input needs a consumer group.');
        if (!hasSchema() || schema.length > 200 || new Set(schema.map(column => column.name)).size !== schema.length) throw new Error('Define 1 to 200 uniquely named Kafka message columns first.');
        if (!['Latest', 'Earliest'].includes(initialOffset)) throw new Error('Choose a supported Kafka initial offset.');
        if (!Number.isInteger(idleTimeoutMilliseconds) || idleTimeoutMilliseconds < 1 || idleTimeoutMilliseconds > 3600000)
          throw new Error('Kafka idle timeout must be between 1 and 3600000 milliseconds.');
        if (!['AfterDownstreamCommit', 'OnReceipt'].includes(acknowledgmentMode) || !['Fail', 'WarnAndSkip'].includes(invalidMessageBehavior))
          throw new Error('Choose valid Kafka acknowledgment and invalid message settings.');
      } else if (!control && keyColumn && !schemaBefore(block).some(column => column.name === keyColumn)) {
        throw new Error('Kafka key column must be present in the output schema.');
      }
      return { providerType: 'kafka', id: block.id, bootstrapServers, topic, groupId, schema: writing || control ? [] : schema,
        securityProtocol, saslMechanism, username, password, initialOffset, idleTimeoutMilliseconds,
        acknowledgmentMode: acknowledgmentMode as 'AfterDownstreamCommit' | 'OnReceipt',
        invalidMessageBehavior: invalidMessageBehavior as 'Fail' | 'WarnAndSkip',
        publishUpdateEvents: writing && !control && Boolean(settings.publishUpdateEvents), keyColumn: control ? null : keyColumn || null };
    },
    serialize: provider => {
      const settings: Record<string, unknown> = { ...provider };
      delete settings.providerType; delete settings.id; delete settings.schema;
      for (const name of ['bootstrapServers', 'topic', 'groupId', 'username', 'password', 'keyColumn']) {
        const property = variableProperty(String(settings[name] ?? ''));
        settings[name] = property.value;
        settings[`${name}Variable`] = property.variable;
      }
      return { type: 'provider_kafka', id: provider.id, data: JSON.stringify({ schema: provider.schema, kafka: settings }) };
    },
  },
};

export function compileDataProvider(block: Block, action: ProviderRole, workspace: {
  compileText: (block: Block | null) => TextExpression;
  schemaBefore: (block: Block) => Column[];
}): DataProvider {
  const data = getBlockData(block);
  if (action === 'write' && data.managedInputPath)
    throw new Error('Clear the uploaded input selection before using this provider as a destination.');
  if (block.type === 'provider_plugin') {
    const trigger = block.getParent()?.type;
    if (action === 'reference' || action === 'write' && !['trigger_reactiveStart', 'trigger_reactiveStop'].includes(trigger ?? ''))
      throw new Error('Plugin providers support row sources only.');
    if (!data.moduleId || !data.kindId || !data.configVersion || data.config === undefined)
      throw new Error('Unavailable plugin provider configuration is incomplete.');
    return { providerType: 'plugin', id: block.id, moduleId: data.moduleId, kindId: data.kindId, configVersion: data.configVersion,
      config: data.config, schema: data.schema ?? [] };
  }
  const kind = providerKindForBlock(block.type);
  if (kind) {
    const trigger = block.getParent()?.type;
    if (action === 'reference' || action === 'write' && !['trigger_reactiveStart', 'trigger_reactiveStop'].includes(trigger ?? ''))
      throw new Error('Provider kinds support row sources only.');
    const compiled = kind.compile(block, action);
    if (compiled.config === undefined) throw new Error(`Provider kind '${kind.moduleId}/${kind.kindId}' returned no configuration.`);
    return { providerType: 'plugin', id: block.id, moduleId: kind.moduleId, kindId: kind.kindId,
      configVersion: kind.configVersion, config: compiled.config, schema: kind.schema };
  }
  const type = providerTypes.find(candidate => providers[candidate].blockType === block.type);
  if (!type) throw new Error('Connect a supported data provider.');
  const schema = data.schema ?? [];
  const defaultText = (name: string, value: string) => block.getInputTargetBlock(name)
    ? workspace.compileText(block.getInputTargetBlock(name)) : { kind: 'literal' as const, id: `${block.id}-${name}`, value };
  return (providerCodecs[type] as ProviderCodec<ProviderType>).compile({
    block, action, data, schema, schemaBefore: workspace.schemaBefore,
    hasSchema: () => schema.length > 0 && schema.every(validColumn),
    headerOverride: data.hasHeaderVariable ? { hasHeaderVariable: data.hasHeaderVariable } : {},
    ...(type === 'csv' ? { delimiterExpression: defaultText('DELIMITER', block.getInputTargetBlock('DELIMITER')?.type === 'value_literal'
      ? String(block.getInputTargetBlock('DELIMITER')!.getFieldValue('VALUE')) : ',') } : {}),
    ...(type === 'excel' ? { sheetExpression: defaultText('SHEET', block.getInputTargetBlock('SHEET')?.type === 'value_literal'
      ? String(block.getInputTargetBlock('SHEET')!.getFieldValue('VALUE')) : 'Sheet1') } : {}),
    path: () => ({
      path: 'expression',
      pathExpression: data.managedInputPath
        ? { kind: 'literal' as const, id: `${block.id}-managed-path`, value: data.managedInputPath }
        : workspace.compileText(block.getInputTargetBlock('PATH')),
    }),
  });
}

function isVariableReference(value: string): boolean {
  return /\$\{(?:(?:var|env)\.)?[A-Za-z_][A-Za-z0-9_]*\}/.test(value);
}

export function serializeProvider(
  provider: DataProvider,
  textBlock: (expression: TextExpression) => Record<string, unknown>,
  action: 'read' | 'write' = 'read',
): Record<string, unknown> {
  if (provider.providerType === 'plugin') {
    const kind = providerKind(provider.moduleId, provider.kindId);
    return kind ? kind.serialize(provider, action) : {
      type: 'provider_plugin', id: provider.id,
      data: JSON.stringify({ moduleId: provider.moduleId, kindId: provider.kindId, configVersion: provider.configVersion,
        config: provider.config, schema: provider.schema }),
    };
  }
  const pathInput = provider.providerType === 'csv' || provider.providerType === 'excel' || provider.providerType === 'parquet'
    ? { PATH: { block: textBlock(provider.pathExpression ?? { kind: 'literal', id: `${provider.id}-path`, value: provider.path }) } }
    : {};
  return (providerCodecs[provider.providerType] as ProviderCodec<ProviderType>).serialize(provider, { pathInput, action, textBlock });
}

export async function discoverProvider(block: Block, resolveText: (value: string) => string,
  secretContext?: { pipelineId: string; environment: string }) {
  if (block.type === 'provider_sqlserver') {
    const settings = readProviderSettings(block, 'sqlserver');
    const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
    const sqlServer = {
      id: block.id, host: resolveText(value('host')), port: resolveText(value('port', '1433')),
      database: resolveText(value('database')), username: resolveText(value('username')),
      password: resolveText(value('password')), query: resolveText(value('query')), schema: [],
      trustServerCertificate: Boolean(settings.trustServerCertificate),
    };
    const { schema } = await api.discover('', ',', true, 'sqlserver', undefined, undefined, undefined,
      secretContext?.pipelineId, secretContext?.environment, { sqlServer });
    updateBlockData(block, { schema });
    return 'SQL Server schema discovered. Review the columns and save the pipeline.';
  }
  if (block.type === 'provider_sqlite') {
    const settings = readProviderSettings(block, 'sqlite');
    const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
    const sqlite = {
      id: block.id, path: resolveText(value('path')), query: resolveText(value('query')), schema: [],
    };
    const { schema } = await api.discover('', ',', true, 'sqlite', undefined, undefined, undefined, undefined, undefined, { sqlite });
    updateBlockData(block, { schema });
    return 'SQLite schema discovered. Review the columns and save the pipeline.';
  }
  if (block.type === 'provider_oracle') {
    const settings = readProviderSettings(block, 'oracle');
    const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
    const oracle = {
      id: block.id, host: resolveText(value('host')), port: resolveText(value('port', '1521')),
      serviceName: resolveText(value('serviceName')), username: resolveText(value('username')),
      password: resolveText(value('password')), query: resolveText(value('query')), schema: [],
      disableTls: Boolean(settings.disableTls),
    };
    const { schema } = await api.discover('', ',', true, 'oracle', undefined, undefined, undefined,
      secretContext?.pipelineId, secretContext?.environment, { oracle });
    updateBlockData(block, { schema });
    return 'Oracle schema discovered. Review the columns and save the pipeline.';
  }
  if (block.type === 'provider_mongodb') {
    const settings = readProviderSettings(block, 'mongodb');
    const value = (name: string, fallback = '') => String(settings[`${name}Variable`] || settings[name] || fallback);
    const mongo = {
      id: block.id, connectionUri: resolveText(value('connectionUri')), database: resolveText(value('database')),
      collection: resolveText(value('collection')), query: resolveText(value('query', '[]')), schema: [],
      disableTls: Boolean(settings.disableTls),
    };
    const { schema } = await api.discover('', ',', true, 'mongodb', undefined, undefined, undefined,
      secretContext?.pipelineId, secretContext?.environment, { mongo });
    updateBlockData(block, { schema });
    return 'MongoDB schema discovered. Review the columns and save the pipeline.';
  }
  if (block.type === 'provider_postgres') {
    const { host, port, database, username, password, sslMode, query } = postgresConnection(readProviderSettings(block, 'postgres'), 'localhost');
    const { schema } = await api.discover('', ',', true, 'postgres', undefined, undefined, {
      type: 'postgresInput', id: block.id, host: resolveText(host), port: resolveText(port),
      database: resolveText(database), username: resolveText(username), password: resolveText(password),
      sslMode: resolveText(sslMode), query: resolveText(query), schema: [],
    }, secretContext?.pipelineId, secretContext?.environment);
    updateBlockData(block, { schema });
    return 'PostgreSQL schema discovered. Review the columns and save the pipeline.';
  }
  if (block.type === 'provider_api') {
    const settings = readProviderSettings(block, 'api');
    // Sampling uses literal HTTP choices; only the executable definition carries overrides.
    const result = await api.discover('', ',', true, 'api', undefined, {
      type: 'apiInput', id: block.id, url: String(settings.url ?? ''), schema: [], dataPath: String(settings.dataPath ?? ''),
      method: settings.method ?? apiReadDefaults.method, format: settings.format ?? apiReadDefaults.format,
      authentication: settings.authentication ?? apiReadDefaults.authentication,
      username: settings.username, password: settings.password, token: settings.token,
      apiKeyName: settings.apiKeyName, apiKey: settings.apiKey, oauthTokenUrl: settings.oauthTokenUrl,
      clientId: settings.clientId, clientSecret: settings.clientSecret, scope: settings.scope, nextPath: settings.nextPath,
      useLinkHeader: Boolean(settings.useLinkHeader), body: settings.body, headers: settings.headers,
    }, undefined, secretContext?.pipelineId, secretContext?.environment);
    const current = readProviderSettings(block, 'api');
    const dataPaths = result.dataPaths ?? [];
    updateBlockData(block, { schema: result.schema, api: { ...current, dataPaths, dataPath: current.dataPath || dataPaths[0] || '' } });
    return 'Sampled API response. Review and save the proposed schema.';
  }
  const { format, delimiter, hasHeader, sheet } = fileProviderSettings(block);
  if (!block.type.startsWith('provider_') || !format) return undefined;
  const path = block.getInputTargetBlock('PATH');
  const selectedPath = getBlockData(block).managedInputPath ?? (path?.type === 'value_literal' ? path.getFieldValue('VALUE') : '');
  if (!selectedPath) throw new Error('Choose an uploaded input file first.');
  const { schema, sampleLimit } = await api.discover(selectedPath, delimiter, hasHeader, format, sheet);
  updateBlockData(block, { schema });
  return format === 'parquet' ? 'Loaded Parquet metadata. Review the reference columns.' : `Sampled up to ${sampleLimit} records. Review the reference columns.`;
}
