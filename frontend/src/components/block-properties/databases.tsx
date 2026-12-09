import type * as Blockly from 'blockly/core';
import { ColumnEditor } from '../ColumnEditor';
import { IconButton } from '../Icon';
import { VariableModeField } from '../VariableModeField';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { Textarea } from '../ui/textarea';
import { getBlockData, updateBlockData } from '../../blockly/blockData';
import { readProviderSettings, updateProviderSetting } from '../../blockly/providerAuthoring';
import type { SectionProps } from './types';

type DatabaseKind = 'sqlserver' | 'sqlite' | 'oracle' | 'mongodb';

const definitions: Record<DatabaseKind, { label: string; blockType: string; defaultPort?: string; targetSchema?: string; staging: boolean }> = {
  sqlserver: { label: 'SQL Server', blockType: 'provider_sqlserver', defaultPort: '1433', targetSchema: 'dbo', staging: true },
  sqlite: { label: 'SQLite', blockType: 'provider_sqlite', staging: true },
  oracle: { label: 'Oracle', blockType: 'provider_oracle', defaultPort: '1521', staging: false },
  mongodb: { label: 'MongoDB', blockType: 'provider_mongodb', staging: false },
};

function providerKind(block: Blockly.Block): DatabaseKind | undefined {
  const providerType = block.type === 'pipeline_write' ? block.getInputTargetBlock('PROVIDER')?.type : block.type;
  return (Object.keys(definitions) as DatabaseKind[]).find(kind => definitions[kind].blockType === providerType);
}

export const sqlServerSection = section('sqlserver');
export const sqliteSection = section('sqlite');
export const oracleSection = section('oracle');
export const mongoSection = section('mongodb');

function section(kind: DatabaseKind) {
  return {
    matches: (block: Blockly.Block) => providerKind(block) === kind,
    Component: DatabaseSection,
  };
}

function DatabaseSection(props: SectionProps) {
  const kind = providerKind(props.block);
  if (!kind) return null;
  const definition = definitions[kind];
  const providerBlock = props.block.type === 'pipeline_write' ? props.block.getInputTargetBlock('PROVIDER')! : props.block;
  const providerData = getBlockData(providerBlock);
  const settings = readProviderSettings(providerBlock, kind);
  const set = (name: string, value: unknown) => {
    updateProviderSetting(providerBlock, kind, name, value);
    props.onChange();
  };
  const text = (name: string, label: string, placeholder: string, fallback = '', inputType = 'text', multiline = false) => {
    const variableName = `${name}Variable`;
    const variableValue = String(settings[variableName] ?? '');
    const variable = Boolean(variableValue);
    const input = multiline
      ? <Textarea rows={8} value={String(settings[name] ?? fallback)} placeholder={placeholder} onChange={event => set(name, event.target.value)} />
      : <Input type={inputType} value={String(settings[name] ?? fallback)} placeholder={placeholder} onChange={event => set(name, event.target.value)} />;
    return <VariableModeField key={name} label={label} variable={variable} variableValue={variableValue} placeholder={placeholder}
      onModeChange={mode => set(variableName, mode ? variableValue || placeholder : '')}
      onVariableChange={value => set(variableName, value)}>
      <label className="field-control"><span className="visually-hidden">{label}</span>{input}</label>
    </VariableModeField>;
  };
  const columns = kind === 'mongodb'
    ? (Array.isArray(settings.keyColumns) ? settings.keyColumns.filter((name): name is string => typeof name === 'string') : [])
    : (Array.isArray(settings.conflictColumns) ? settings.conflictColumns.filter((name): name is string => typeof name === 'string') : []);
  const keyName = kind === 'mongodb' ? 'keyColumns' : 'conflictColumns';
  const title = definition.label;

  return <>
    {kind === 'sqlserver' && <>
      {text('host', 'Host', '${env.SQLSERVER_HOST}', 'localhost')}
      {text('port', 'Port', '${env.SQLSERVER_PORT}', definition.defaultPort)}
      {text('database', 'Database', '${env.SQLSERVER_DATABASE}')}
      {text('username', 'Username', '${env.SQLSERVER_USERNAME}')}
      {text('password', 'Password secret reference', '${secret.SQLSERVER_PASSWORD}', '', 'password')}
      <label><input type="checkbox" checked={Boolean(settings.trustServerCertificate)}
        onChange={event => set('trustServerCertificate', event.target.checked)} /> Trust unverified server certificate (unsafe)</label>
    </>}
    {kind === 'sqlite' && <>
      {text('path', 'Database path', 'example.db')}
      <p className="muted">Use a path relative to the configured Files.DatabaseRoot. Database must already exist.</p>
    </>}
    {kind === 'oracle' && <>
      {text('host', 'Host', '${env.ORACLE_HOST}', 'localhost')}
      {text('port', 'Port', '${env.ORACLE_PORT}', definition.defaultPort)}
      {text('serviceName', 'Service name', '${env.ORACLE_SERVICE}')}
      {text('username', 'Username', '${env.ORACLE_USERNAME}')}
      {text('password', 'Password secret reference', '${secret.ORACLE_PASSWORD}', '', 'password')}
      <label><input type="checkbox" checked={Boolean(settings.disableTls)}
        onChange={event => set('disableTls', event.target.checked)} /> Disable TLS (unsafe)</label>
      <p className="muted">Oracle connections use verified TCPS.</p>
    </>}
    {kind === 'mongodb' && <>
      {text('connectionUri', 'Connection URI', '${secret.MONGODB_URI}', 'mongodb://localhost:27017')}
      <label><input type="checkbox" checked={Boolean(settings.disableTls)}
        onChange={event => set('disableTls', event.target.checked)} /> Disable TLS (unsafe)</label>
      {text('database', 'Database', '${env.MONGODB_DATABASE}')}
      {text('collection', 'Collection', '${env.MONGODB_COLLECTION}')}
    </>}
    {props.providerOutput ? <>
      {kind !== 'mongodb' && kind !== 'sqlite' && text('targetSchema', 'Target schema', `\${env.${kind.toUpperCase()}_SCHEMA}`, definition.targetSchema)}
      {kind === 'mongodb'
        ? text('collection', 'Target collection', '${env.MONGODB_COLLECTION}')
        : text('targetTable', 'Target table', `\${env.${kind.toUpperCase()}_TABLE}`)}
      <label>Write mode<Select aria-label={`${title} write mode`} value={String(settings.writeMode ?? 'Insert')} onChange={event => set('writeMode', event.target.value)}>
        <option value="Insert">Insert</option><option value="Upsert">Upsert</option>
      </Select></label>
      {definition.staging && <label>Destination mode<Select aria-label={`${title} destination mode`}
        value={String(settings.destination ?? 'Direct')} onChange={event => set('destination', event.target.value)}>
        <option value="Direct">Direct</option><option value="Staging">Via temporary staging table</option>
      </Select></label>}
      {settings.writeMode === 'Upsert' && <fieldset>
        <legend>{kind === 'mongodb' ? 'Upsert match fields' : 'Upsert key columns'}</legend>
        {props.inputSchema.map(column => <label className="group-by-option" key={column.name}>
          <input type="checkbox" aria-label={`${title} upsert key ${column.name}`} checked={columns.includes(column.name)} disabled={column.nullable}
            onChange={event => set(keyName, event.target.checked
              ? [...new Set([...columns, column.name])]
              : columns.filter(name => name !== column.name))} /> <span>{column.name}</span>
        </label>)}
      </fieldset>}
      {kind === 'mongodb'
        ? <p className="muted">Upsert keys need a unique MongoDB index. Updates use $set and preserve other fields.</p>
        : <p className="muted">Choose non-nullable output columns backed by a unique constraint. Target must already exist.</p>}
    </> : <>
      {text('query', kind === 'mongodb' ? 'Aggregation pipeline (JSON)' : 'SQL query',
        kind === 'mongodb' ? '[{"$match":{"active":true}}]' : 'SELECT id, name FROM table', kind === 'mongodb' ? '[]' : '', 'text', true)}
      {kind === 'sqlserver' && <p className="muted">Use a database account with read-only permissions. TLS certificate validation is required.</p>}
      {kind === 'sqlite' && <p className="muted">Queries run against the existing database in read-only mode.</p>}
      {kind === 'oracle' && <p className="muted">Queries run in a read-only transaction. Use verified TCPS and secret references for passwords.</p>}
      {kind === 'mongodb' && <p className="muted">Nested objects and arrays become JSON text columns. URI credentials must be stored as a pipeline secret.</p>}
      <IconButton icon="search" label={`Run query and discover ${title} schema`} onClick={props.onDiscover} />
      <ColumnEditor columns={providerData.schema ?? []} onChange={schema => {
        updateBlockData(providerBlock, { schema });
        props.onChange();
      }} />
    </>}
  </>;
}
