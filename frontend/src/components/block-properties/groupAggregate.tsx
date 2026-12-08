import type * as Blockly from 'blockly/core';
import { IconButton } from '../Icon';
import type { AggregateOperation, Aggregation } from '../../pipeline/types';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import type { SectionProps } from './types';

export const groupAggregateSection = {
  matches: (block: Blockly.Block) => block.type === 'pipeline_groupAggregate',
  Component: GroupAggregateSection,
};

function GroupAggregateSection({ configuration, inputSchema, data }: SectionProps) {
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
}
