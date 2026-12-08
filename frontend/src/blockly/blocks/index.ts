import type { DefinitionV2, V2Step } from '../../pipeline/types';
import { triggerDefinitions, triggerBlockTypes } from './triggers';
import { readDefinitions, restoreRead } from './read';
import { writeDefinitions, restoreWrite } from './write';
import { mapDefinitions, restoreMap } from './map';
import { filterDefinitions, restoreFilter } from './filter';
import { validateRowsDefinitions, restoreValidateRows } from './validateRows';
import { groupAggregateDefinitions, restoreGroupAggregate } from './groupAggregate';
import { lookupDefinitions, restoreLookup } from './lookup';
import { joinDefinitions, restoreJoin } from './join';
import { legacyStepDefinitions } from './legacySteps';
import { providerDefinitions } from './providers';
import { valueDefinitions, textToBlock } from './values';
import { predicateDefinitions, predicateToBlock, criteriaToBlock } from './predicates';
import type { RestoreContext, SerializedBlock, StepRestorer, StepType } from './types';

export { triggerBlockTypes };

export const blockDefinitions = [
  ...triggerDefinitions, ...readDefinitions, ...writeDefinitions, ...providerDefinitions, ...legacyStepDefinitions,
  ...mapDefinitions, ...filterDefinitions, ...validateRowsDefinitions, ...groupAggregateDefinitions,
  ...lookupDefinitions, ...joinDefinitions, ...valueDefinitions, ...predicateDefinitions,
];

const stepRestorers: { [T in StepType]?: StepRestorer<T> } = {
  read: restoreRead, write: restoreWrite, map: restoreMap, filter: restoreFilter,
  validateRows: restoreValidateRows, groupAggregate: restoreGroupAggregate, lookup: restoreLookup, join: restoreJoin,
};

export function restoreStepBlock(step: V2Step, block: SerializedBlock, ctx: RestoreContext): void {
  (stepRestorers[step.type] as StepRestorer<StepType> | undefined)?.(step as never, block, ctx);
}

export function createRestoreContext(definition: DefinitionV2) {
  const ids = new Set(definition.steps.flatMap(step => [step.id, ...(step.type === 'read' || step.type === 'write' || (step.type === 'join' || step.type === 'lookup') && step.provider ? [step.provider.id] : [])]));
  let nextId = 0;
  const variableIds = new Map<string, string>();
  const variableId = (name: string) => {
    if (!variableIds.has(name)) variableIds.set(name, `variable-${variableIds.size + 1}`);
    return variableIds.get(name)!;
  };
  const id = (prefix: 'predicate' | 'criteria') => {
    let candidate: string;
    do { candidate = `${prefix}-${++nextId}`; } while (ids.has(candidate));
    ids.add(candidate);
    return candidate;
  };
  const ctx: RestoreContext = {
    textBlock: expression => textToBlock(expression, variableId),
    predicateBlock: predicate => predicateToBlock(predicate, ctx.textBlock, id),
    criteriaBlock: criterion => criteriaToBlock(criterion, ctx.textBlock, id),
  };
  return { ctx, variableIds, variableId };
}
