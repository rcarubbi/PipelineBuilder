import type * as Blockly from 'blockly/core';
import { ColumnEditor } from './ColumnEditor';
import { ColumnFields } from './ColumnFields';
import { IconButton } from './Icon';
import type { Column, Mapping } from '../pipeline/types';
import { blockSections } from './block-properties';
import { providerLabel, providerTypes, providers } from '../pipeline/providers';
import { VariableModeField } from './VariableModeField';
import { Input } from './ui/input';
import { Select } from './ui/select';
import { SwitchField } from './ui/switch-field';
import { useEffect, useState } from 'react';
import { api } from '../pipeline/api';
import { getBlockData, updateBlockData, type BlockData } from '../blockly/blockData';
import {
  clearManagedInput, fileProviderFormat, providerRole, selectManagedInput,
} from '../blockly/providerAuthoring';

interface Props { block: Blockly.Block; inputSchema: Column[]; pipelineId?: string; onChange: () => void; onDiscover: () => void }

export function BlockProperties({ block, inputSchema, onChange, onDiscover }: Props) {
  const [inputFiles, setInputFiles] = useState<{ id: string; name: string; pipelineId: string | null; runId: string | null }[]>([]);
  useEffect(() => { void api.inputFiles().then(setInputFiles).catch(() => setInputFiles([])); }, [block.id]);
  function field(name: string, value: string) { block.setFieldValue(value, name); onChange(); }
  function data(changes: BlockData) { updateBlockData(block, changes); onChange(); }
  const configuration = getBlockData(block);
  const mappings = configuration.mappings ?? [];
  const title = (Object.fromEntries([...providerTypes.map(type => [providers[type].blockType, `${providerLabel(type)} provider`]),
    ['pipeline_read', 'Read action'], ['pipeline_write', 'Write action']]) as Record<string, string>)[block.type] ??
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

  const sectionProps = { block, configuration, inputSchema, data, field, onChange, onDiscover, inputFiles, selectInput, mappings, mapping,
    providerInput, providerOutput, fileFormat, delimiter, headerOption, role };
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
    {blockSections.filter(section => section.matches(block)).map(({ Component }, index) => <Component key={index} {...sectionProps} />)}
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
