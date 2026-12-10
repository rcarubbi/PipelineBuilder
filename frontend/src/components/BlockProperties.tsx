import type * as Blockly from 'blockly/core';
import { ColumnEditor } from './ColumnEditor';
import { IconButton } from './Icon';
import type { Column, Mapping } from '../pipeline/types';
import { blockSections } from './block-properties';
import { providerLabel, providerTypes, providers, providerKindForBlock } from '../pipeline/providers';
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
  const providerKind = providerKindForBlock(block.type);
  const PluginProperties = providerKind?.Properties;
  const mappings = configuration.mappings ?? [];
  const title = providerKind ? `${providerKind.label} provider` : block.type === 'provider_plugin'
    ? `Unavailable provider ${configuration.moduleId ?? ''}/${configuration.kindId ?? ''}` : (Object.fromEntries([...providerTypes.map(type => [providers[type].blockType, `${providerLabel(type)} provider`]),
    ['pipeline_read', 'Read action'], ['pipeline_write', 'Write action']]) as Record<string, string>)[block.type] ??
    block.type.replace('pipeline_', '').replace('predicate_', '');
  const role = providerRole(block);
  const providerInput = role === 'read' || role === 'reference';
  const providerOutput = role === 'write';
  const fileFormat = fileProviderFormat(block);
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
    {['provider_csv', 'provider_parquet', 'provider_excel'].includes(block.type) &&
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
    {block.type === 'provider_excel' && <>
      <label>Sheet name<Input value={block.getFieldValue('SHEET')} onChange={e => field('SHEET', e.target.value)} /></label>
      {headerOption()}
    </>}
    {(['provider_parquet', 'provider_excel'].includes(block.type) && providerInput) && <>
      <IconButton icon="search" label="Discover schema" onClick={onDiscover} />
      <ColumnEditor columns={configuration.schema ?? []} onChange={schema => data({ schema })} />
    </>}
    {PluginProperties && <PluginProperties block={block} inputSchema={inputSchema} onChange={onChange}
      onDiscover={onDiscover} role={role} />}
    {block.type === 'provider_plugin' && <>
      <p>This pipeline references an extension that is not included in this frontend release. Its saved configuration is preserved.</p>
      {configuration.schema?.length ? <p>Saved static schema: {configuration.schema.map(column => column.name).join(', ')}</p> : null}
    </>}
    {blockSections.filter(section => section.matches(block)).map(({ Component }, index) => <Component key={index} {...sectionProps} />)}
  </section>;
}
