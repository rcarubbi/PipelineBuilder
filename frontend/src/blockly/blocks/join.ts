import { serializeProvider } from '../providerAuthoring';
import type { BlockDefinition, StepRestorer } from './types';

export const joinDefinitions: BlockDefinition[] = [
  { type: 'pipeline_join', message0: 'Join rows using %1', args0: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }], previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 165, tooltip: 'Join current rows to rows from a connected provider.' },
];

export const restoreJoin: StepRestorer<'join'> = (step, block, ctx) => {
  if (!step.provider) throw new Error('Join is missing its provider.');
  block.inputs = { PROVIDER: { block: serializeProvider(step.provider, ctx.textBlock) } };
  block.data = JSON.stringify({ keys: step.keys, joinColumns: step.columns, joinType: step.joinType });
};
