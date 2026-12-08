import { serializeProvider } from '../providerAuthoring';
import type { BlockDefinition, StepRestorer } from './types';

export const readDefinitions: BlockDefinition[] = [
  { type: 'pipeline_read', message0: 'Read %1', args0: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }],
    message1: 'until %1', args1: [{ type: 'input_value', name: 'CRITERIA', check: 'Boolean' }],
    nextStatement: 'Pipeline', colour: 165, tooltip: 'Read rows until the connected criterion is met; the stopping row is not emitted.' },
];

export const restoreRead: StepRestorer<'read'> = (step, block, ctx) => {
  block.inputs = { PROVIDER: { block: serializeProvider(step.provider, ctx.textBlock, step.type) },
    CRITERIA: { block: ctx.criteriaBlock(step.criteria ?? { kind: 'endOfInput' }) } };
  block.data = JSON.stringify({
    ...(step.maxRecords ? { maxRecords: step.maxRecords } : {}),
    ...(step.batchSize ? { batchSize: step.batchSize } : {}),
    ...(step.maxBatchIntervalMilliseconds && step.maxBatchIntervalMilliseconds !== 1000
      ? { maxBatchIntervalMilliseconds: step.maxBatchIntervalMilliseconds } : {}),
  });
};
