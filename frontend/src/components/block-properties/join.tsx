import type * as Blockly from 'blockly/core';
import { IconButton } from '../Icon';
import type { Column } from '../../pipeline/types';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { getBlockData } from '../../blockly/blockData';
import type { SectionProps } from './types';

export const joinSection = {
  matches: (block: Blockly.Block) => block.type === 'pipeline_join',
  Component: JoinSection,
};

function JoinSection({ block, configuration, inputSchema, data }: SectionProps) {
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
        <p className="muted">Connect a bounded file, API, SQL Server, SQLite, PostgreSQL, Oracle or MongoDB reference provider. Key types must match, null keys do not match, and duplicate reference keys fail. The reference is limited to 100,000 rows and the index to 50 MiB.</p>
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
}
