import type { BlockDefinition, StepRestorer } from './types';

export const validateRowsDefinitions: BlockDefinition[] = [
  { type: 'pipeline_validateRows', message0: 'Validate rows: %1', args0: [{ type: 'input_value', name: 'CRITERIA', check: 'Boolean' }], previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 20 },
];

export const restoreValidateRows: StepRestorer<'validateRows'> = (step, block, ctx) => {
  block.inputs = { CRITERIA: { block: ctx.predicateBlock(step.rules[0].criteria) } };
  block.data = JSON.stringify({ ruleName: step.rules[0].name, onInvalid: step.onInvalid });
};
