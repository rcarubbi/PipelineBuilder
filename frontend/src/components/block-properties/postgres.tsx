import { readProviderSettings, updateProviderSetting } from '../../blockly/providerAuthoring';
import type * as Blockly from 'blockly/core';
import { ColumnEditor } from '../ColumnEditor';
import { IconButton } from '../Icon';
import { VariableModeField } from '../VariableModeField';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { Textarea } from '../ui/textarea';
import { getBlockData, updateBlockData } from '../../blockly/blockData';
import type { SectionProps } from './types';

export const postgresSection = {
  matches: (block: Blockly.Block) => block.type === 'provider_postgres' || block.type === 'pipeline_postgresInput' || block.type === 'pipeline_write' && block.getInputTargetBlock('PROVIDER')?.type === 'provider_postgres',
  Component: PostgresSection,
};

function PostgresSection({ block, inputSchema, onChange, onDiscover, providerOutput }: SectionProps) {
      const postgresBlock = block.type === 'pipeline_write' ? block.getInputTargetBlock('PROVIDER')! : block;
      const postgresConfiguration = getBlockData(postgresBlock);
      const postgres = readProviderSettings(postgresBlock, 'postgres');
      const setPostgres = (name: string, value: unknown) => {
        updateProviderSetting(postgresBlock, 'postgres', name, value);
        onChange();
      };
      const conflictColumns = Array.isArray(postgres.conflictColumns) ? postgres.conflictColumns.filter((name): name is string => typeof name === 'string') : [];
      const text = (name: string, label: string, placeholder: string, defaultValue = '', inputType = 'text') => {
        const variableName = `${name}Variable`;
        const variable = Boolean(postgres[variableName]);
        const variableValue = String(postgres[variableName] ?? '');
        return <VariableModeField key={name} label={label} variable={variable} variableValue={variableValue} placeholder={placeholder}
          onModeChange={mode => setPostgres(variableName, mode ? variableValue || placeholder : '')}
          onVariableChange={value => setPostgres(variableName, value)}>
          <label className="field-control"><span className="visually-hidden">{label}</span><Input type={inputType} value={String(postgres[name] ?? defaultValue)} placeholder={placeholder}
            onChange={event => setPostgres(name, event.target.value)} /></label>
        </VariableModeField>;
      };
      const variableSelect = (name: string, label: string, values: string[], defaultValue: string) => {
        const variableName = `${name}Variable`;
        const variable = Boolean(postgres[variableName]);
        const variableValue = String(postgres[variableName] ?? '');
        const placeholder = '${env.PG_' + name.replace(/[A-Z]/g, character => `_${character}`).toUpperCase() + '}';
        return <VariableModeField key={name} label={label} variable={variable} variableValue={variableValue} placeholder={placeholder}
          onModeChange={mode => setPostgres(variableName, mode ? variableValue || placeholder : '')}
          onVariableChange={value => setPostgres(variableName, value)}>
          <label className="field-control"><span className="visually-hidden">{label}</span><Select value={String(postgres[name] ?? defaultValue)} onChange={event => setPostgres(name, event.target.value)}>
            {values.map(value => <option key={value} value={value}>{value}</option>)}
          </Select></label>
        </VariableModeField>;
      };
      return <>
        {text('host', 'Host', '${env.PG_HOST}', 'localhost')}
        {text('port', 'Port', '${env.PG_PORT}', '5432')}
        {text('database', 'Database', '${env.PG_DATABASE}')}
        {text('username', 'Username', '${env.PG_USERNAME}')}
        {text('password', 'Password secret reference', '${secret.PG_PASSWORD}', '', 'password')}
        {variableSelect('sslMode', 'SSL mode', ['Disable', 'Prefer', 'Require', 'VerifyCA', 'VerifyFull'], 'Prefer')}
        {providerOutput ? <>
          {text('targetSchema', 'Target schema', '${env.PG_TARGET_SCHEMA}', 'public')}
          {text('targetTable', 'Target table', '${env.PG_TARGET_TABLE}')}
          <label>Write mode<Select aria-label="PostgreSQL write mode" value={String(postgres.writeMode ?? 'Insert')} onChange={event => setPostgres('writeMode', event.target.value)}>
            <option value="Insert">Insert</option><option value="Upsert">Upsert</option>
          </Select></label>
          <label>Destination<Select aria-label="PostgreSQL destination" value={String(postgres.destination ?? 'Direct')} onChange={event => setPostgres('destination', event.target.value)}>
            <option value="Direct">Final table directly</option><option value="Staging">Via temporary staging table</option>
          </Select></label>
          {postgres.writeMode === 'Upsert' && <fieldset>
            <legend>Upsert conflict columns</legend>
            {inputSchema.map(column => <label className="group-by-option" key={column.name}>
              <input type="checkbox" aria-label={`Upsert conflict column ${column.name}`} checked={conflictColumns.includes(column.name)} disabled={column.nullable}
                onChange={event => setPostgres('conflictColumns', event.target.checked
                  ? [...new Set([...conflictColumns, column.name])]
                  : conflictColumns.filter(name => name !== column.name))} /> <span>{column.name}</span>
            </label>)}
          </fieldset>}
          {postgres.writeMode === 'Upsert' && <p className="muted">Choose non-nullable output columns backed by a PostgreSQL unique constraint.</p>}
          <p className="muted">The final table must already exist. Output columns are matched by name. Use <code>{'${secret.NAME}'}</code> references for passwords.</p>
        </> : <>
          <VariableModeField label="SQL query" variable={Boolean(postgres.queryVariable)} variableValue={String(postgres.queryVariable ?? '')}
            placeholder="${var.SQL_QUERY}" onModeChange={mode => setPostgres('queryVariable', mode ? String(postgres.queryVariable || '${var.SQL_QUERY}') : '')}
            onVariableChange={value => setPostgres('queryVariable', value)}>
            <label className="field-control"><span className="visually-hidden">SQL query</span><Textarea rows={8} value={String(postgres.query ?? '')} placeholder="SELECT id, name FROM public.customers"
              onChange={event => setPostgres('query', event.target.value)} /></label>
          </VariableModeField>
          <p className="muted">The server connects to the configured database. Queries run in a read-only transaction. Use <code>{'${secret.NAME}'}</code> references for passwords.</p>
          <IconButton icon="search" label="Run query and discover PostgreSQL schema" onClick={onDiscover} />
          <ColumnEditor columns={postgresConfiguration.schema ?? []} onChange={schema => {
            updateBlockData(postgresBlock, { schema });
            onChange();
          }} />
        </>}
      </>;
}
