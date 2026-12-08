import { serializeProvider } from '../providerAuthoring';
import type { BlockDefinition, StepRestorer } from './types';

export const lookupDefinitions: BlockDefinition[] = [
  { type: 'pipeline_lookup', message0: 'Lookup using %1', args0: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }], previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 165, tooltip: 'Enrich rows from a provider with unique keys.' },
];

export const restoreLookup: StepRestorer<'lookup'> = (step, block, ctx) => {
  if (!step.provider) throw new Error('Lookup is missing its provider.');
  block.inputs = { PROVIDER: { block: serializeProvider(step.provider, ctx.textBlock) } };
  block.data = JSON.stringify({ key: step.key, lookupKey: step.lookupKey, columns: step.columns, onMissing: step.onMissing });
};
