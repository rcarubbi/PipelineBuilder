import type { Predicate, ReadCriterion, TextExpression, Step } from '../../pipeline/types';

export type SerializedBlock = Record<string, unknown>;

export interface RestoreContext {
  textBlock(expression: TextExpression): SerializedBlock;
  predicateBlock(predicate: Predicate): SerializedBlock;
  criteriaBlock(criterion: ReadCriterion): SerializedBlock;
}

export type StepType = Step['type'];
export type StepRestorer<T extends StepType> = (step: Extract<Step, { type: T }>, block: SerializedBlock, ctx: RestoreContext) => void;

export type BlockDefinition = Record<string, unknown>;
