import type * as Blockly from 'blockly/core';
import type { Aggregation, DataProvider, Mapping, Predicate, ReadCriterion, Step } from '../pipeline/types';
import { providers, writeSupportMessage } from '../pipeline/providers';
import { getBlockData, validColumn } from './blockData';

interface StepCompileContext {
  compileProvider(block: Blockly.Block, action?: 'read' | 'write' | 'reference'): DataProvider;
  compileCriteria(block: Blockly.Block | null, depth: number): ReadCriterion;
  compilePredicate(block: Blockly.Block | null, depth: number): Predicate;
}

type StepCompiler = (block: Blockly.Block, steps: Step[], c: StepCompileContext) => void;

export const stepCompilers: Record<string, StepCompiler> = {
  pipeline_read: (block, steps, c) => {
    const providerBlock = block.getInputTargetBlock('PROVIDER');
    if (!providerBlock) throw new Error('Connect a data provider to Read.');
    const data = getBlockData(block);
    steps.push({
      type: 'read', id: block.id, provider: c.compileProvider(providerBlock, 'read'),
      criteria: c.compileCriteria(block.getInputTargetBlock('CRITERIA'), 0),
      ...(Number(data.maxRecords) > 0 ? { maxRecords: Number(data.maxRecords) } : {}),
      ...(Number(data.batchSize) > 0 ? { batchSize: Number(data.batchSize) } : {}),
      ...(Number(data.maxBatchIntervalMilliseconds) > 0 && Number(data.maxBatchIntervalMilliseconds) !== 1000
        ? { maxBatchIntervalMilliseconds: Number(data.maxBatchIntervalMilliseconds) } : {}),
    });
  },
  pipeline_write: (block, steps, c) => {
    const providerBlock = block.getInputTargetBlock('PROVIDER');
    if (!providerBlock) throw new Error('Connect a destination provider to Write.');
    const provider = c.compileProvider(providerBlock, 'write');
    if (provider.providerType === 'plugin' || !providers[provider.providerType]?.canWrite) throw new Error(writeSupportMessage);
    steps.push({ type: 'write', id: block.id, provider });
  },
  pipeline_map: (block, steps) => {
    const mappings = getBlockData(block).mappings;
    if (!mappings?.length || !mappings.every(m => m && typeof m.source === 'string' && validColumn(m.target))) throw new Error('Configure at least one valid mapping.');
    steps.push({ type: 'map', id: block.id, mappings });
  },
  pipeline_filter: (block, steps, c) => {
    steps.push({ type: 'filter', id: block.id, criteria: c.compilePredicate(block.getInputTargetBlock('CRITERIA'), 0) });
  },
  pipeline_validateRows: (block, steps, c) => {
    const data = getBlockData(block);
    steps.push({ type: 'validateRows', id: block.id, rules: [{ name: String(data.ruleName || 'Valid row'), criteria: c.compilePredicate(block.getInputTargetBlock('CRITERIA'), 0) }],
      onInvalid: data.onInvalid === 'Skip' ? 'Skip' : 'Fail' });
  },
  pipeline_groupAggregate: (block, steps) => {
    const data = getBlockData(block);
    const groupBy = data.groupBy ?? [];
    const aggregations = data.aggregations ?? [];
    if (!Array.isArray(groupBy) || !Array.isArray(aggregations) || !aggregations.length ||
        !aggregations.every((item: Aggregation) => item && ['Count', 'Sum', 'Min', 'Max'].includes(item.operation) && validColumn(item.target)))
      throw new Error('Configure at least one valid aggregation.');
    steps.push({ type: 'groupAggregate', id: block.id, groupBy, aggregations, maxGroups: Number(data.maxGroups ?? 10000),
      ...(data.aggregateMode === 'running' ? { mode: 'running' as const } : {}) });
  },
  pipeline_lookup: (block, steps, c) => {
    const data = getBlockData(block);
    const providerBlock = block.getInputTargetBlock('PROVIDER');
    if (!providerBlock) throw new Error('Connect a reference provider to Lookup.');
    const provider = c.compileProvider(providerBlock, 'reference');
    const schema = provider.schema;
    const columns = data.columns;
    if (!schema?.length || !schema.every(validColumn) || !columns?.length ||
        !columns.every((m: Mapping) => m && typeof m.source === 'string' && validColumn(m.target)))
      throw new Error('Configure a reference schema and at least one lookup output column.');
    steps.push({ type: 'lookup', id: block.id, provider, key: String(data.key ?? ''), lookupKey: String(data.lookupKey ?? ''), columns,
      onMissing: data.onMissing === 'Keep' || data.onMissing === 'Skip' ? data.onMissing : 'Fail' });
  },
  pipeline_join: (block, steps, c) => {
    const data = getBlockData(block);
    const providerBlock = block.getInputTargetBlock('PROVIDER');
    if (!providerBlock) throw new Error('Connect a reference provider to Join.');
    const provider = c.compileProvider(providerBlock, 'reference');
    const rightSchema = provider.schema ?? [];
    const keys = data.keys ?? [];
    const columns = data.joinColumns ?? [];
    if (!rightSchema.length || !rightSchema.every(validColumn) || !keys.length || !columns.length ||
        !columns.every(column => column && typeof column.source === 'string' && validColumn(column.target)))
      throw new Error('Discover a join schema and select join keys and output columns.');
    steps.push({ type: 'join', id: block.id, provider, keys, columns,
      joinType: data.joinType === 'Inner' ? 'Inner' : 'Left' });
  },
  variables_set: () => {},
};
