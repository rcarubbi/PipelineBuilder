import type { BlockDefinition, StepRestorer } from './types';

export const groupAggregateDefinitions: BlockDefinition[] = [
  { type: 'pipeline_groupAggregate', message0: 'Group & aggregate rows', previousStatement: 'Pipeline', nextStatement: 'Pipeline', colour: 230, tooltip: 'Group rows and calculate Count, Sum, Min or Max.' },
];

export const restoreGroupAggregate: StepRestorer<'groupAggregate'> = (step, block) => {
  block.data = JSON.stringify({ groupBy: step.groupBy, aggregations: step.aggregations, maxGroups: step.maxGroups,
    ...(step.mode === 'running' ? { aggregateMode: 'running' } : {}) });
};
