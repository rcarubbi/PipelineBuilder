import { serializeProvider } from '../providerAuthoring';
import type { BlockDefinition, StepRestorer } from './types';

export const writeDefinitions: BlockDefinition[] = [
  { type: 'pipeline_write', message0: 'Write %1', args0: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }], previousStatement: 'Pipeline', colour: 20, tooltip: 'Write rows to a connected data provider.' },
];

export const restoreWrite: StepRestorer<'write'> = (step, block, ctx) => {
  block.inputs = { PROVIDER: { block: serializeProvider(step.provider, ctx.textBlock, step.type) } };
};
