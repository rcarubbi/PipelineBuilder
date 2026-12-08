import type { BlockDefinition, StepRestorer } from './types';

export const filterDefinitions: BlockDefinition[] = [
  { type: 'pipeline_filter', message0: 'Keep rows where %1', args0: [{ type: 'input_value', name: 'CRITERIA', check: 'Boolean' }], previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 230 },
];

export const restoreFilter: StepRestorer<'filter'> = (step, block, ctx) => {
  block.inputs = { CRITERIA: { block: ctx.predicateBlock(step.criteria) } };
};
