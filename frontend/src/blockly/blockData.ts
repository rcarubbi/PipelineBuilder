import type { Block } from 'blockly/core';
import { columnTypes, type Aggregation, type Column, type Mapping } from '../pipeline/types';

export type BlockData = {
  schema?: Column[]; mappings?: Mapping[]; api?: Record<string, unknown>; postgres?: Record<string, unknown>;
  sqlserver?: Record<string, unknown>; sqlite?: Record<string, unknown>; oracle?: Record<string, unknown>; mongodb?: Record<string, unknown>;
  rabbitmq?: Record<string, unknown>; kafka?: Record<string, unknown>;
  maxRecords?: number; batchSize?: number; maxBatchIntervalMilliseconds?: number;
  hasHeaderVariable?: string; predicate?: Record<string, unknown>; ruleName?: string; onInvalid?: string;
  groupBy?: string[]; aggregations?: Aggregation[]; maxGroups?: number; aggregateMode?: 'wholeRun' | 'running'; columns?: Mapping[];
  key?: string; lookupKey?: string; onMissing?: 'Fail' | 'Keep' | 'Skip'; delimiter?: string;
  rightSchema?: Column[]; keys?: { leftColumn: string; rightColumn: string }[];
  joinColumns?: { source: string; target: Column }[]; joinType?: 'Inner' | 'Left'; format?: 'csv' | 'parquet'; hasHeader?: boolean;
  managedInputPath?: string; managedInputName?: string; managedInputId?: string;
   moduleId?: string; kindId?: string; configVersion?: number; config?: unknown;
};

export function getBlockData(block: Block): BlockData {
  const data = block.data ? JSON.parse(block.data) : {};
  if (!data || typeof data !== 'object') throw new Error('Invalid block configuration.');
  return data;
}

export function updateBlockData(block: Block, changes: BlockData) {
  block.data = JSON.stringify({ ...getBlockData(block), ...changes });
}

export function validColumn(column: Column): boolean {
  return column != null && typeof column.name === 'string' && columnTypes.includes(column.type) && typeof column.nullable === 'boolean';
}
