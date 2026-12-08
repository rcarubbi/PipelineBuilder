import type { Predicate, ReadCriterion } from '../../pipeline/types';
import type { BlockDefinition, RestoreContext, SerializedBlock } from './types';

export const predicateDefinitions: BlockDefinition[] = [
  { type: 'criteria_end_of_input', message0: 'end of input', output: 'Boolean', colour: 285,
    tooltip: 'Stop when the source has no more records; RabbitMQ ends after its idle timeout.' },
  { type: 'criteria_manual_stop', message0: 'manual stop', output: 'Boolean', colour: 285,
    tooltip: 'Keep reading through idle periods until an operator stops the run. Valid only for messaging providers.' },
  { type: 'predicate_compare', message0: 'column %1 override %2 %3 value %4 override %5', args0: [
    { type: 'field_input', name: 'COLUMN', text: 'age' },
    { type: 'input_value', name: 'COLUMN_EXPRESSION', check: 'String' },
    { type: 'field_dropdown', name: 'OP', options: [['=', 'equal'], ['≠', 'notEqual'], ['>', 'greater'], ['≥', 'greaterOrEqual'], ['<', 'less'], ['≤', 'lessOrEqual']] },
    { type: 'field_input', name: 'VALUE', text: '18' },
    { type: 'input_value', name: 'VALUE_EXPRESSION', check: 'String' },
  ], output: 'Boolean', colour: 285 },
  { type: 'predicate_logic', message0: '%1 %2 %3', args0: [
    { type: 'input_value', name: 'LEFT', check: 'Boolean' },
    { type: 'field_dropdown', name: 'OP', options: [['AND', 'and'], ['OR', 'or']] },
    { type: 'input_value', name: 'RIGHT', check: 'Boolean' },
  ], output: 'Boolean', colour: 285 },
  { type: 'predicate_not', message0: 'NOT %1', args0: [{ type: 'input_value', name: 'VALUE', check: 'Boolean' }], output: 'Boolean', colour: 285 },
  { type: 'predicate_null', message0: 'column %1 %2', args0: [
    { type: 'field_input', name: 'COLUMN', text: 'age' },
    { type: 'field_dropdown', name: 'IS_NULL', options: [['is null', 'TRUE'], ['is not null', 'FALSE']] },
  ], output: 'Boolean', colour: 285 },
];

type TextBlock = RestoreContext['textBlock'];
type IdFactory = (prefix: 'predicate' | 'criteria') => string;

export function predicateToBlock(predicate: Predicate, textBlock: TextBlock, id: IdFactory): SerializedBlock {
  const next = (child: Predicate) => predicateToBlock(child, textBlock, id);
  switch (predicate.kind) {
    case 'compare': return { type: 'predicate_compare', id: id('predicate'), data: JSON.stringify({ predicate: { operatorVariable: predicate.operatorVariable ?? '' } }), fields: { COLUMN: predicate.column, OP: predicate.operator, VALUE: predicate.value }, inputs: { ...(predicate.columnExpression ? { COLUMN_EXPRESSION: { block: textBlock(predicate.columnExpression) } } : {}), ...(predicate.valueExpression ? { VALUE_EXPRESSION: { block: textBlock(predicate.valueExpression) } } : {}) } };
    case 'null': return { type: 'predicate_null', id: id('predicate'), data: JSON.stringify({ predicate: { isNullVariable: predicate.isNullVariable ?? '' } }), fields: { COLUMN: predicate.column, IS_NULL: predicate.isNull ? 'TRUE' : 'FALSE' } };
    case 'logical':
      if (predicate.operator === 'not' && predicate.children.length === 1)
        return { type: 'predicate_not', id: id('predicate'), inputs: { VALUE: { block: next(predicate.children[0]) } } };
      if ((predicate.operator === 'and' || predicate.operator === 'or') && predicate.children.length === 2)
        return { type: 'predicate_logic', id: id('predicate'), fields: { OP: predicate.operator }, inputs: {
          LEFT: { block: next(predicate.children[0]) }, RIGHT: { block: next(predicate.children[1]) },
        } };
      throw new Error('Invalid logical expression in definition.');
    default: throw new Error('Unsupported predicate in definition.');
  }
}

export function criteriaToBlock(criterion: ReadCriterion, textBlock: TextBlock, id: IdFactory): SerializedBlock {
  const next = (child: ReadCriterion) => criteriaToBlock(child, textBlock, id);
  switch (criterion.kind) {
    case 'endOfInput': return { type: 'criteria_end_of_input', id: id('criteria') };
    case 'manualStop': return { type: 'criteria_manual_stop', id: id('criteria') };
    case 'row': return predicateToBlock(criterion.predicate, textBlock, id);
    case 'logical':
      if (criterion.operator === 'not' && criterion.children.length === 1)
        return { type: 'predicate_not', id: id('criteria'), inputs: { VALUE: { block: next(criterion.children[0]) } } };
      if ((criterion.operator === 'and' || criterion.operator === 'or') && criterion.children.length === 2)
        return { type: 'predicate_logic', id: id('criteria'), fields: { OP: criterion.operator }, inputs: {
          LEFT: { block: next(criterion.children[0]) }, RIGHT: { block: next(criterion.children[1]) },
        } };
      throw new Error('Invalid logical Read criterion.');
  }
}
