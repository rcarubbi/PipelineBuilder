import type * as Blockly from 'blockly/core';
import { ColumnFields } from '../ColumnFields';
import { IconButton } from '../Icon';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import type { SectionProps } from './types';

export const mapSection = {
  matches: (block: Blockly.Block) => block.type === 'pipeline_map',
  Component: MapSection,
};

function MapSection({ inputSchema, mappings, mapping, data }: SectionProps) {
  return <>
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
  </>;
}
