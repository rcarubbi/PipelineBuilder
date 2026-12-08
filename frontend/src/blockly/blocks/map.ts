import type { BlockDefinition, StepRestorer } from './types';

export const mapDefinitions: BlockDefinition[] = [
  { type: 'pipeline_map', message0: 'Map / Convert columns', previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 230, tooltip: 'Select this block to configure its output columns.' },
];

export const restoreMap: StepRestorer<'map'> = (step, block) => {
  block.data = JSON.stringify({ mappings: step.mappings });
};
