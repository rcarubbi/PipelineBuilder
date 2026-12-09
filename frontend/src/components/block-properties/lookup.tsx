import type * as Blockly from 'blockly/core';
import { IconButton } from '../Icon';
import type { Column, Mapping } from '../../pipeline/types';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { getBlockData, type BlockData } from '../../blockly/blockData';
import type { SectionProps } from './types';

export const lookupSection = {
  matches: (block: Blockly.Block) => block.type === 'pipeline_lookup',
  Component: LookupSection,
};

function LookupSection({ block, configuration, inputSchema, data }: SectionProps) {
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
        <p className="muted">Connect a bounded file, API, SQL Server, SQLite, PostgreSQL, Oracle or MongoDB reference provider. Reference keys must be unique.</p>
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
}
