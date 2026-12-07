import type * as Blockly from 'blockly/core';
import { ColumnEditor } from './ColumnEditor';
import { ColumnFields } from './ColumnFields';
import { IconButton } from './Icon';
import type { AggregateOperation, Aggregation, Column, Mapping } from '../pipeline/types';
import { VariableModeField } from './VariableModeField';
import { Input } from './ui/input';
import { Select } from './ui/select';
import { Textarea } from './ui/textarea';
import { SwitchField } from './ui/switch-field';
import { useEffect, useState } from 'react';
import { api } from '../pipeline/api';
import { getBlockData, updateBlockData, type BlockData } from '../blockly/blockData';
import {
  apiReadDefaults, clearManagedInput, fileProviderFormat, providerRole, readProviderSettings,
  selectManagedInput, updateProviderSetting,
} from '../blockly/providerAuthoring';

interface Props { block: Blockly.Block; inputSchema: Column[]; pipelineId?: string; onChange: () => void; onDiscover: () => void }

export function BlockProperties({ block, inputSchema, onChange, onDiscover }: Props) {
  const [inputFiles, setInputFiles] = useState<{ id: string; name: string; pipelineId: string | null; runId: string | null }[]>([]);
  useEffect(() => { void api.inputFiles().then(setInputFiles).catch(() => setInputFiles([])); }, [block.id]);
  function field(name: string, value: string) { block.setFieldValue(value, name); onChange(); }
  function data(changes: BlockData) { updateBlockData(block, changes); onChange(); }
  const configuration = getBlockData(block);
  const mappings = configuration.mappings ?? [];
  const title = ({ provider_csv: 'CSV provider', provider_excel: 'Excel provider', provider_parquet: 'Parquet provider',
    provider_api: 'API provider', provider_postgres: 'PostgreSQL provider', provider_rabbitmq: 'RabbitMQ provider',
    pipeline_read: 'Read action', pipeline_write: 'Write action' } as Record<string, string>)[block.type] ??
    block.type.replace('pipeline_', '').replace('predicate_', '');
  const role = providerRole(block);
  const providerInput = role === 'read' || role === 'reference';
  const providerOutput = role === 'write';
  const fileFormat = fileProviderFormat(block);
  const watchedPath = block.type === 'trigger_file' ? String(block.getFieldValue('PATH') ?? '').trim() : '';
  const delimiter = () => <label>Delimiter<Input maxLength={1} value={block.getFieldValue('DELIMITER')} onChange={e => field('DELIMITER', e.target.value)} /></label>;
  const headerOption = () => <VariableModeField label="Header row" variable={!!configuration.hasHeaderVariable}
    variableValue={configuration.hasHeaderVariable ?? ''} placeholder="${env.HAS_HEADER}"
    onModeChange={mode => data({ hasHeaderVariable: mode ? configuration.hasHeaderVariable || '${env.HAS_HEADER}' : '' })}
    onVariableChange={hasHeaderVariable => data({ hasHeaderVariable })}>
    <SwitchField label="Header row" checked={block.getFieldValue('HEADER') === 'TRUE'}
      onCheckedChange={checked => field('HEADER', checked ? 'TRUE' : 'FALSE')} />
  </VariableModeField>;
  function mapping(index: number, changes: Partial<Mapping>) { data({ mappings: mappings.map((m, i) => i === index ? { ...m, ...changes } : m) }); }
  function selectInput(id: string) {
    const selected = inputFiles.find(file => file.id === id);
    if (!selected) return;
    selectManagedInput(block, selected);
    onChange();
  }

  return <section aria-label="Block properties">
    <h2>{title} properties</h2>
    {block.type === 'trigger_file' && <>
      <label>File to monitor<Input aria-label="File to monitor" value={watchedPath}
        onChange={event => field('PATH', event.target.value)} placeholder="incoming/test.txt" /></label>
      <p className="muted">Monitors <code>{watchedPath || 'path under input root'}</code> on the server, relative to its configured input folder. With Docker Compose, that folder is the project’s <code>data/input</code>. Uploaded files are available under <code>managed/shared/</code> or <code>managed/&lt;pipeline-id&gt;/</code>; use that relative path here to watch an uploaded file.</p>
      <p className="muted">The file trigger polls every 2 seconds. “Added” fires when the watched path appears; “updated” fires when its contents or timestamp changes.</p>
    </>}
    {(block.type === 'trigger_rabbitmqStart' || block.type === 'trigger_rabbitmqStop') &&
      <p className="muted">Connect a RabbitMQ provider to configure the broker. Each environment has its own control queue.
        Start requires a publisher message ID; redelivery is deduplicated per pipeline, trigger and environment.</p>}
    {['provider_csv', 'provider_parquet', 'provider_excel', 'pipeline_csv', 'pipeline_parquet', 'pipeline_csvOutput', 'pipeline_parquetInput', 'pipeline_excelInput', 'pipeline_excelOutput'].includes(block.type) &&
      <p>Connect a text expression to set the server file path.</p>}
    {fileFormat && (providerInput || !block.type.startsWith('provider_')) && <>
      <label>Uploaded input<Select aria-label="Uploaded input file" value={String(configuration.managedInputId ?? '')} onChange={event => selectInput(event.target.value)}>
        <option value="">Choose an uploaded file</option>
        {inputFiles.filter(file => fileFormat === 'csv' ? /\.csv$/i.test(file.name)
            : fileFormat === 'parquet' ? /\.parquet$/i.test(file.name) : /\.(xlsx|xls)$/i.test(file.name))
          .map(file => <option key={file.id} value={file.id}>{file.name}{file.pipelineId ? ` · ${file.runId ? 'Pipeline output' : 'Pipeline file'}` : ' · Shared'}</option>)}
      </Select></label>
    </>}
    {providerOutput && configuration.managedInputPath && <div className="field-hint">
      <p>This uploaded file is an input source. Clear it to choose an output path.</p>
      <button type="button" className="text-action" onClick={() => { clearManagedInput(block); onChange(); }}>Clear uploaded file</button>
    </div>}
    {['provider_excel', 'pipeline_excelInput', 'pipeline_excelOutput'].includes(block.type) && <>
      <label>Sheet name<Input value={block.getFieldValue('SHEET')} onChange={e => field('SHEET', e.target.value)} /></label>
      {headerOption()}
    </>}
    {(['provider_parquet', 'provider_excel'].includes(block.type) && providerInput ||
      ['pipeline_parquetInput', 'pipeline_excelInput'].includes(block.type)) && <>
      <IconButton icon="search" label="Discover schema" onClick={onDiscover} />
      <ColumnEditor columns={configuration.schema ?? []} onChange={schema => data({ schema })} />
    </>}
    {(block.type === 'provider_api' || block.type === 'pipeline_apiInput' ||
      block.type === 'pipeline_write' && block.getInputTargetBlock('PROVIDER')?.type === 'provider_api') && (() => {
      const apiBlock = block.type === 'pipeline_write' ? block.getInputTargetBlock('PROVIDER')! : block;
      const apiConfiguration = getBlockData(apiBlock);
      const api = readProviderSettings(apiBlock, 'api');
      const dataPaths = Array.isArray(api.dataPaths) ? api.dataPaths as string[] : [];
      const setApi = (name: string, value: unknown) => {
        updateProviderSetting(apiBlock, 'api', name, value);
        onChange();
      };
      const text = (name: string, label: string, placeholder = '') => <label>{label}<Input value={String(api[name] ?? '')} placeholder={placeholder} onChange={e => setApi(name, e.target.value)} /></label>;
      return <>
        {text('url', 'URL', 'https://example.com/api/items')}
        {providerOutput ? <>
          <label>Write method<Select aria-label="API write method" value={String(api.writeMethod ?? 'POST')} onChange={e => setApi('writeMethod', e.target.value)}>
            <option>POST</option><option>PUT</option><option>PATCH</option>
          </Select></label>
          <label>Batch size<Input aria-label="API batch size" type="number" min={0} max={1024} step={1} value={Number(api.batchSize ?? 0)}
            onChange={e => setApi('batchSize', Number(e.target.value))} /></label>
          <p className="muted">0 sends one JSON object per request. Positive values send JSON arrays, up to 1024 rows and 1 MiB per request. A failed request stops the run; accepted rows cannot be rolled back and a run retry may resend them.</p>
        </> : <>
          <VariableModeField label="Method" variable={!!api.methodVariable} variableValue={String(api.methodVariable ?? '')} placeholder="${var.METHOD}"
            onModeChange={mode => { if (mode && !api.methodVariable) setApi('methodVariable', '${var.METHOD}'); else if (!mode) setApi('methodVariable', ''); }}
            onVariableChange={value => setApi('methodVariable', value)}>
            <label className="field-control"><span className="visually-hidden">Method</span><Select value={String(api.method ?? apiReadDefaults.method)} onChange={e => setApi('method', e.target.value)}><option>GET</option><option>POST</option></Select></label>
          </VariableModeField>
          <VariableModeField label="Response format" variable={!!api.formatVariable} variableValue={String(api.formatVariable ?? '')} placeholder="${var.FORMAT}"
            onModeChange={mode => { if (mode && !api.formatVariable) setApi('formatVariable', '${var.FORMAT}'); else if (!mode) setApi('formatVariable', ''); }}
            onVariableChange={value => setApi('formatVariable', value)}>
            <label className="field-control"><span className="visually-hidden">Response format</span><Select value={String(api.format ?? apiReadDefaults.format)} onChange={e => setApi('format', e.target.value)}><option value="auto">Auto (Content-Type)</option><option value="json">JSON</option><option value="xml">XML</option></Select></label>
          </VariableModeField>
          <label>Rows path<Select aria-label="Discovered response paths" value={String(api.dataPath ?? '')} onChange={e => {
            setApi('dataPath', e.target.value);
            onDiscover();
          }}>
            <option value="">Response root</option>
            {dataPaths.map(path => <option key={path} value={path}>{path.replace(/[./]/g, ' › ')}</option>)}
            {Boolean(api.dataPath) && !dataPaths.includes(String(api.dataPath)) &&
              <option value={String(api.dataPath)}>{String(api.dataPath).replace(/[./]/g, ' › ')}</option>}
          </Select></label>
          {text('dataPath', 'Custom JSON/XML path')}
          {text('body', 'POST body (JSON)')}
        </>}
        <label>Custom headers (JSON object)<Textarea value={JSON.stringify(api.headers ?? {})} onChange={e => {
          try { setApi('headers', JSON.parse(e.target.value)); } catch { /* Keep the last valid serialized header map. */ }
        }} /></label>
        <VariableModeField label="Authentication" variable={!!api.authenticationVariable} variableValue={String(api.authenticationVariable ?? '')} placeholder="${var.AUTH_MODE}"
          onModeChange={mode => { if (mode && !api.authenticationVariable) setApi('authenticationVariable', '${var.AUTH_MODE}'); else if (!mode) setApi('authenticationVariable', ''); }}
          onVariableChange={value => setApi('authenticationVariable', value)}>
          <label className="field-control"><span className="visually-hidden">Authentication</span><Select value={String(api.authentication ?? apiReadDefaults.authentication)} onChange={e => setApi('authentication', e.target.value)}><option value="none">None</option><option value="basic">Basic</option><option value="bearer">Bearer</option><option value="apiKey">API key header</option><option value="oauth2">OAuth 2.0 Client Credentials</option></Select></label>
        </VariableModeField>
        {(api.authentication === 'basic' || api.authenticationVariable) && <>{text('username', 'Username')}{text('password', 'Password', '${secret.NAME}')}</>}
        {(api.authentication === 'bearer' || api.authenticationVariable) && text('token', 'Bearer token', '${secret.NAME}')}
        {(api.authentication === 'apiKey' || api.authenticationVariable) && <>{text('apiKeyName', 'API key header')}{text('apiKey', 'API key', '${secret.NAME}')}</>}
        {(api.authentication === 'oauth2' || api.authenticationVariable) && <>{text('oauthTokenUrl', 'Token URL')}{text('clientId', 'Client ID')}{text('clientSecret', 'Client secret', '${secret.NAME}')}{text('scope', 'Scope (optional)')}</>}
        {!providerOutput && <>
          {text('nextPath', 'HATEOAS next path (optional)')}
          <VariableModeField label="Link rel=next header" variable={!!api.useLinkHeaderVariable} variableValue={String(api.useLinkHeaderVariable ?? '')} placeholder="${env.USE_LINK_HEADER}"
            onModeChange={mode => { if (mode && !api.useLinkHeaderVariable) setApi('useLinkHeaderVariable', '${env.USE_LINK_HEADER}'); else if (!mode) setApi('useLinkHeaderVariable', ''); }}
            onVariableChange={value => setApi('useLinkHeaderVariable', value)}>
            <SwitchField label='Use Link rel="next" header' checked={Boolean(api.useLinkHeader)} onCheckedChange={checked => setApi('useLinkHeader', checked)} />
          </VariableModeField>
          <IconButton icon="search" label="Fetch sample and discover schema" onClick={onDiscover} />
          <ColumnEditor columns={apiConfiguration.schema ?? []} onChange={schema => {
            updateBlockData(apiBlock, { schema });
            onChange();
          }} />
        </>}
      </>;
    })()}
    {(block.type === 'provider_postgres' || block.type === 'pipeline_postgresInput' ||
      block.type === 'pipeline_write' && block.getInputTargetBlock('PROVIDER')?.type === 'provider_postgres') && (() => {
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
    })()}
    {(block.type === 'provider_rabbitmq' ||
      block.type === 'pipeline_write' && block.getInputTargetBlock('PROVIDER')?.type === 'provider_rabbitmq') && (() => {
      const rabbitBlock = block.type === 'pipeline_write' ? block.getInputTargetBlock('PROVIDER')! : block;
      const triggerParent = rabbitBlock.getParent()?.type.startsWith('trigger_rabbitmq') ?? false;
      const rabbit = readProviderSettings(rabbitBlock, 'rabbitmq');
      const setRabbit = (name: string, value: unknown) => {
        updateProviderSetting(rabbitBlock, 'rabbitmq', name, value);
        onChange();
      };
      const text = (name: string, label: string, placeholder: string, fallback = '') => {
        const variableName = `${name}Variable`;
        return <VariableModeField key={name} label={label} variable={Boolean(rabbit[variableName])}
          variableValue={String(rabbit[variableName] ?? '')} placeholder={placeholder}
          onModeChange={mode => setRabbit(variableName, mode ? rabbit[variableName] || placeholder : '')}
          onVariableChange={value => setRabbit(variableName, value)}>
          <label className="field-control"><span className="visually-hidden">{label}</span>
            <Input value={String(rabbit[name] ?? fallback)} placeholder={placeholder}
              onChange={event => setRabbit(name, event.target.value)} /></label>
        </VariableModeField>;
      };
      return <>
        {text('host', 'Host', '${env.RABBITMQ_HOST}')}
        {text('port', 'Port', '${env.RABBITMQ_PORT}', '5672')}
        {text('username', 'Username', '${env.RABBITMQ_USERNAME}')}
        {text('password', 'Password secret reference', '${secret.RABBITMQ_PASSWORD}')}
        {text('virtualHost', 'Virtual host', '${env.RABBITMQ_VHOST}', '/')}
        <SwitchField label="Use TLS" checked={Boolean(rabbit.sslEnabled)}
          onCheckedChange={checked => setRabbit('sslEnabled', checked)} />
        {providerOutput ? <>
          {text('exchange', 'Existing exchange', '${env.RABBITMQ_EXCHANGE}')}
          {text('routingKey', 'Routing key', '${env.RABBITMQ_ROUTING_KEY}')}
          {!triggerParent && <SwitchField label="Publish update events" checked={Boolean(rabbit.publishUpdateEvents)}
            onCheckedChange={checked => setRabbit('publishUpdateEvents', checked)} />}
          <p className="muted">Publishes persistent JSON messages with publisher confirms.{!triggerParent &&
            ' Publish update events wraps running-aggregate rows in a versioned update envelope.'}</p>
        </> : <>
          {text('queue', triggerParent ? 'Control queue' : 'Existing queue', '${env.RABBITMQ_QUEUE}')}
          {!triggerParent && <>
            <label>Idle timeout (milliseconds)<Input aria-label="RabbitMQ idle timeout" type="number" min={1} max={3600000}
              value={Number(rabbit.idleTimeoutMilliseconds ?? 5000)}
              onChange={event => setRabbit('idleTimeoutMilliseconds', Number(event.target.value))} /></label>
            <label>Acknowledgment<Select aria-label="RabbitMQ acknowledgment mode"
              value={String(rabbit.acknowledgmentMode ?? 'AfterDownstreamCommit')}
              onChange={event => setRabbit('acknowledgmentMode', event.target.value)}>
              <option value="AfterDownstreamCommit">After downstream commit</option>
              <option value="OnReceipt">On receipt</option>
            </Select></label>
            <label>Invalid message<Select aria-label="RabbitMQ invalid message behavior"
              value={String(rabbit.invalidMessageBehavior ?? 'Fail')}
              onChange={event => setRabbit('invalidMessageBehavior', event.target.value)}>
              <option value="Fail">Fail execution</option>
              <option value="WarnAndSkip">Warn and skip</option>
            </Select></label>
            <p className="muted">Consumes messages from an existing queue. Invalid messages are rejected without requeue.</p>
            <ColumnEditor columns={getBlockData(rabbitBlock).schema ?? []} onChange={schema => {
              updateBlockData(rabbitBlock, { schema }); onChange();
            }} />
          </>}
        </>}
      </>;
    })()}
    {block.type === 'pipeline_csvOutput' && <>
      {delimiter()}
      {headerOption()}
    </>}
    {(block.type === 'provider_csv' || block.type === 'pipeline_csv') && <>
      {delimiter()}
      {headerOption()}
      {(block.type === 'pipeline_csv' || providerInput) && <>
        <IconButton icon="search" label="Discover schema (100 records)" onClick={onDiscover} />
        <p className="muted">Review inferred types before saving. Later rows must match this schema.</p>
        <ColumnEditor columns={configuration.schema ?? []} onChange={schema => data({ schema })} />
      </>}
    </>}
    {block.type === 'pipeline_map' && <>
      {mappings.map((m, index) => <fieldset key={index}>
        <legend>Mapping {index + 1}</legend>
        <label>Source column<Select value={m.source} onChange={e => mapping(index, { source: e.target.value })}>
          <option value="">Select column</option>
          {inputSchema.map(c => <option key={c.name}>{c.name}</option>)}
          {m.source && !inputSchema.some(c => c.name === m.source) && <option value={m.source}>{m.source} (missing)</option>}
        </Select></label>
        <ColumnFields column={m.target} nameLabel="Output name" typeLabel="Output type" scaleMax={28}
          onChange={changes => mapping(index, { target: { ...m.target, ...changes } })} />
        {(m.target.type === 'date' || m.target.type === 'timestamp') && <label>Parse format (optional)<Input placeholder={m.target.type === 'date' ? 'yyyy-MM-dd' : 'O'} value={m.format ?? ''} onChange={e => mapping(index, { format: e.target.value || null })} /></label>}
        <div className="actions">
          <IconButton icon="up" label="Move up" disabled={index === 0} onClick={() => { const next = [...mappings]; [next[index - 1], next[index]] = [next[index], next[index - 1]]; data({ mappings: next }); }} />
          <IconButton icon="trash" label={`Remove mapping ${index + 1}`} onClick={() => data({ mappings: mappings.filter((_, i) => i !== index) })} />
        </div>
      </fieldset>)}
      <IconButton icon="add" label="Add mapping" onClick={() => data({ mappings: [...mappings, { source: inputSchema[0]?.name ?? '', target: { name: `column${mappings.length + 1}`, type: 'string', nullable: false } }] })} />
      <IconButton icon="columns" label="Map all input columns" onClick={() => data({ mappings: inputSchema.map(c => ({ source: c.name, target: { ...c } })) })} />
    </>}
    {block.type === 'pipeline_groupAggregate' && (() => {
      const groupBy: string[] = configuration.groupBy ?? [];
      const aggregations: Aggregation[] = configuration.aggregations ?? [];
      const setAggregation = (index: number, changes: Partial<Aggregation>) => data({
        aggregations: aggregations.map((item, i) => {
          if (i !== index) return item;
          const next = { ...item, ...changes };
          const source = inputSchema.find(column => column.name === next.source);
          const operation = next.operation;
          return { ...next, target: { ...next.target, type: operation === 'Count' ? 'int64' : source?.type ?? next.target.type,
            nullable: operation === 'Count' ? false : source?.nullable ?? true } };
        }),
      });
      const addAggregation = () => data({ aggregations: [...aggregations, { operation: 'Count', target: { name: `count${aggregations.length ? aggregations.length + 1 : ''}`, type: 'int64', nullable: false } }] });
      return <>
        <fieldset><legend>Group by</legend>
          {inputSchema.map(column => <label className="group-by-option" key={column.name}><input type="checkbox" checked={groupBy.includes(column.name)}
            onChange={event => data({ groupBy: event.target.checked ? [...groupBy, column.name] : groupBy.filter(name => name !== column.name) })} /><span>{column.name}</span></label>)}
          {!inputSchema.length && <p className="muted">Connect an input to choose group columns.</p>}
        </fieldset>
        <label>Aggregation mode<Select aria-label="Aggregation mode" value={String(configuration.aggregateMode ?? 'wholeRun')}
          onChange={event => data({ aggregateMode: event.target.value as 'wholeRun' | 'running' })}>
          <option value="wholeRun">Whole run</option><option value="running">Running (per Read batch)</option>
        </Select></label>
        {configuration.aggregateMode === 'running' &&
          <p className="muted">Requires Read batching and a hard record limit for RabbitMQ. This step must feed Write directly.</p>}
        <label>Maximum groups<Input type="number" min={1} max={50000} value={Number(configuration.maxGroups ?? 10000)}
          onChange={event => data({ maxGroups: Number(event.target.value) })} /></label>
        {aggregations.map((item, index) => <fieldset key={index}>
          <legend>Aggregation {index + 1}</legend>
          <label>Operation<Select value={item.operation} onChange={event => setAggregation(index, { operation: event.target.value as AggregateOperation })}>
            {(['Count', 'Sum', 'Min', 'Max'] as const).map(operation => <option key={operation}>{operation}</option>)}
          </Select></label>
          {item.operation !== 'Count' && <label>Source column<Select value={item.source ?? ''} onChange={event => setAggregation(index, { source: event.target.value })}>
            <option value="">Select column</option>
            {inputSchema.filter(column => item.operation === 'Sum'
              ? ['int64', 'decimal', 'double'].includes(column.type)
              : column.type !== 'boolean').map(column => <option key={column.name}>{column.name}</option>)}
          </Select></label>}
          <label>Output column<Input value={item.target.name} onChange={event => setAggregation(index, { target: { ...item.target, name: event.target.value } })} /></label>
          <IconButton icon="trash" label={`Remove aggregation ${index + 1}`} onClick={() => data({ aggregations: aggregations.filter((_, i) => i !== index) })} />
        </fieldset>)}
        <IconButton icon="add" label="Add aggregation" onClick={addAggregation} />
        <p className="muted">Count counts rows. Sum ignores nulls; Min and Max use the selected source type. Groups retain first-seen order.</p>
      </>;
    })()}
    {block.type === 'pipeline_lookup' && (() => {
      const columns: Mapping[] = configuration.columns ?? [];
      const provider = block.getInputTargetBlock('PROVIDER');
      const schema: Column[] = provider ? getBlockData(provider).schema ?? [] : [];
      const setMapping = (index: number, changes: Partial<Mapping>) => data({ columns: columns.map((item, i) => {
        if (i !== index) return item;
        const next = { ...item, ...changes };
        const source = schema.find(column => column.name === next.source);
        return { ...next, target: { ...next.target, ...(source ?? {}), ...changes.target, nullable: true } };
      }) });
      return <>
        <p className="muted">Connect a CSV, Excel, Parquet, API or PostgreSQL reference provider. Reference keys must be unique.</p>
        <label>Input key<Select value={String(configuration.key ?? '')} onChange={event => data({ key: event.target.value })}>
          <option value="">Select input key</option>{inputSchema.map(column => <option key={column.name}>{column.name}</option>)}
        </Select></label>
        <label>Reference key<Select value={String(configuration.lookupKey ?? '')} onChange={event => data({ lookupKey: event.target.value })}>
          <option value="">Select reference key</option>{schema.map(column => <option key={column.name}>{column.name}</option>)}
        </Select></label>
        {columns.map((mapping, index) => <fieldset key={index}>
          <legend>Lookup output {index + 1}</legend>
          <label>Reference column<Select value={mapping.source} onChange={event => setMapping(index, { source: event.target.value })}>
            <option value="">Select reference column</option>{schema.map(column => <option key={column.name}>{column.name}</option>)}
          </Select></label>
          <label>Output column<Input value={mapping.target.name} onChange={event => setMapping(index, { target: { ...mapping.target, name: event.target.value } })} /></label>
          <IconButton icon="trash" label={`Remove lookup output ${index + 1}`} onClick={() => data({ columns: columns.filter((_, i) => i !== index) })} />
        </fieldset>)}
        <IconButton icon="add" label="Add lookup output" onClick={() => {
          const source = schema[0];
          data({ columns: [...columns, { source: source?.name ?? '', target: { name: source?.name ? `lookup_${source.name}` : `lookup${columns.length + 1}`, type: source?.type ?? 'string', nullable: true } }] });
        }} />
        <label>When no match<Select value={String(configuration.onMissing ?? 'Fail')} onChange={event => data({ onMissing: event.target.value as BlockData['onMissing'] })}>
          <option value="Fail">Fail run</option><option value="Keep">Keep row with empty values</option><option value="Skip">Skip unmatched row</option>
        </Select></label>
      </>;
    })()}
    {block.type === 'pipeline_join' && (() => {
      const provider = block.getInputTargetBlock('PROVIDER');
      const rightSchema: Column[] = provider ? getBlockData(provider).schema ?? [] : [];
      const keys = configuration.keys ?? [];
      const joinColumns = configuration.joinColumns ?? [];
      const setKey = (index: number, changes: Partial<(typeof keys)[number]>) => data({
        keys: keys.map((key, keyIndex) => keyIndex === index ? { ...key, ...changes } : key),
      });
      const setOutput = (index: number, source: string) => {
        const sourceColumn = rightSchema.find(column => column.name === source);
        if (!sourceColumn) return;
        const current = joinColumns[index];
        const target = { ...sourceColumn, name: current?.target.name || `right_${sourceColumn.name}`,
          nullable: configuration.joinType !== 'Inner' || sourceColumn.nullable };
        data({ joinColumns: joinColumns.map((column, columnIndex) => columnIndex === index ? { source, target } : column) });
      };
      return <>
        <p className="muted">Connect a CSV, Excel, Parquet, API or PostgreSQL reference provider. Key types must match, null keys do not match, and duplicate reference keys fail. The reference is limited to 100,000 rows and the index to 50 MiB.</p>
        <label>Join type<Select value={String(configuration.joinType ?? 'Left')} onChange={event => {
          const joinType = event.target.value as 'Inner' | 'Left';
          data({ joinType, joinColumns: joinColumns.map(column => ({ ...column,
            target: { ...column.target, nullable: joinType === 'Left' || rightSchema.find(item => item.name === column.source)?.nullable === true } })) });
        }}>
          <option value="Left">Left (keep unmatched left rows)</option><option value="Inner">Inner (matched rows only)</option>
        </Select></label>
        <fieldset><legend>Match keys</legend>
          {keys.map((key, index) => <fieldset key={index}>
            <legend>Key pair {index + 1}</legend>
            <label>Left column<Select value={key.leftColumn} onChange={event => setKey(index, { leftColumn: event.target.value })}>
              <option value="">Select left column</option>{inputSchema.map(column => <option key={column.name}>{column.name}</option>)}
            </Select></label>
            <label>Right column<Select value={key.rightColumn} onChange={event => setKey(index, { rightColumn: event.target.value })}>
              <option value="">Select right column</option>{rightSchema.map(column => <option key={column.name}>{column.name}</option>)}
            </Select></label>
            <IconButton icon="trash" label={`Remove key pair ${index + 1}`} onClick={() => data({ keys: keys.filter((_, keyIndex) => keyIndex !== index) })} />
          </fieldset>)}
          <IconButton icon="add" label="Add join key pair" onClick={() => data({ keys: [...keys, {
            leftColumn: inputSchema[0]?.name ?? '', rightColumn: rightSchema[0]?.name ?? '',
          }] })} />
        </fieldset>
        <fieldset><legend>Right-side output columns</legend>
          {joinColumns.map((column, index) => <fieldset key={index}>
            <legend>Output {index + 1}</legend>
            <label>Right column<Select value={column.source} onChange={event => setOutput(index, event.target.value)}>
              <option value="">Select right column</option>{rightSchema.map(item => <option key={item.name}>{item.name}</option>)}
            </Select></label>
            <label>Output name<Input value={column.target.name} onChange={event => data({ joinColumns: joinColumns.map((item, itemIndex) =>
              itemIndex === index ? { ...item, target: { ...item.target, name: event.target.value } } : item) })} /></label>
            <IconButton icon="trash" label={`Remove join output ${index + 1}`} onClick={() => data({ joinColumns: joinColumns.filter((_, itemIndex) => itemIndex !== index) })} />
          </fieldset>)}
          <IconButton icon="add" label="Add right-side output column" onClick={() => {
            const source = rightSchema[0];
            if (!source) return;
            data({ joinColumns: [...joinColumns, { source: source.name, target: { ...source,
              name: `right_${source.name}`, nullable: configuration.joinType !== 'Inner' || source.nullable } }] });
          }} />
        </fieldset>
      </>;
    })()}
    {(block.type === 'predicate_compare' || block.type === 'predicate_null') && <label>Column<Input value={block.getFieldValue('COLUMN')} onChange={e => field('COLUMN', e.target.value)} /></label>}
    {block.type === 'predicate_compare' && <>
      <VariableModeField label="Operator" variable={!!configuration.predicate?.operatorVariable}
        variableValue={String(configuration.predicate?.operatorVariable ?? '')} placeholder="${var.OPERATOR}"
        onModeChange={mode => data({ predicate: { ...(configuration.predicate ?? {}), operatorVariable: mode ? String(configuration.predicate?.operatorVariable || '${var.OPERATOR}') : '' } })}
        onVariableChange={operatorVariable => data({ predicate: { ...(getBlockData(block).predicate ?? {}), operatorVariable } })}>
        <label className="field-control"><span className="visually-hidden">Operator</span><Select value={block.getFieldValue('OP')} onChange={e => field('OP', e.target.value)}>
          {['equal', 'notEqual', 'greater', 'greaterOrEqual', 'less', 'lessOrEqual'].map(op => <option key={op}>{op}</option>)}
        </Select></label>
      </VariableModeField>
      <label>Constant<Input value={block.getFieldValue('VALUE')} onChange={e => field('VALUE', e.target.value)} /></label>
    </>}
    {block.type === 'predicate_null' && <>
      <VariableModeField label="Null check" variable={!!configuration.predicate?.isNullVariable}
        variableValue={String(configuration.predicate?.isNullVariable ?? '')} placeholder="${env.IS_NULL}"
        onModeChange={mode => data({ predicate: { ...(configuration.predicate ?? {}), isNullVariable: mode ? String(configuration.predicate?.isNullVariable || '${env.IS_NULL}') : '' } })}
        onVariableChange={isNullVariable => data({ predicate: { ...(getBlockData(block).predicate ?? {}), isNullVariable } })}>
        <label className="field-control"><span className="visually-hidden">Null check</span><Select value={block.getFieldValue('IS_NULL')} onChange={e => field('IS_NULL', e.target.value)}><option value="TRUE">is null</option><option value="FALSE">is not null</option></Select></label>
      </VariableModeField>
    </>}
    {block.type === 'predicate_logic' && <label>Operator<Select value={block.getFieldValue('OP')} onChange={e => field('OP', e.target.value)}><option value="and">AND</option><option value="or">OR</option></Select></label>}
    {block.type === 'pipeline_filter' && <p>Attach criteria blocks on the canvas. Select the expression to edit its column and constant.</p>}
    {block.type === 'pipeline_validateRows' && <>
      <label>Rule name<Input value={String(configuration.ruleName ?? 'Valid row')} onChange={e => data({ ruleName: e.target.value })} /></label>
      <label>Invalid row action<Select value={String(configuration.onInvalid ?? 'Fail')} onChange={e => data({ onInvalid: e.target.value })}>
        <option value="Fail">Fail run (default)</option><option value="Skip">Skip invalid row</option>
      </Select></label>
      <p className="muted">Attach criteria blocks. A false result fails or rejects the row; schema remains unchanged.</p>
    </>}
    {block.type === 'pipeline_read' && <>
      <p className="muted">Connect a criterion to “until”. End of input reads to the natural end (RabbitMQ: queue empty after its idle timeout);
        manual stop keeps a messaging read waiting and is valid only for RabbitMQ. A row condition stops before the first matching record.</p>
      <label>Maximum input records<Input aria-label="Maximum input records" type="number" min={0} step={1}
        value={Number(configuration.maxRecords ?? 0)} onChange={event => data({ maxRecords: Number(event.target.value) })} /></label>
      <p className="muted">Finite sources read to end of input. RabbitMQ reads until its idle timeout unless set to Until stopped.</p>
      <label>Batch size<Input aria-label="Read batch size" type="number" min={0} max={100000} step={1}
        value={Number(configuration.batchSize ?? 0)} onChange={event => data({ batchSize: Number(event.target.value) })} /></label>
      <label>Maximum flush interval (milliseconds)<Input aria-label="Maximum batch flush interval" type="number" min={1} max={3600000} step={1}
        value={Number(configuration.maxBatchIntervalMilliseconds ?? 1000)}
        disabled={Number(configuration.batchSize ?? 0) === 0}
        onChange={event => data({ maxBatchIntervalMilliseconds: Number(event.target.value) })} /></label>
      <p className="muted">0 batch size keeps the whole run as one batch. Downstream transforms inherit Read batch boundaries.</p>
    </>}
  </section>;
}
