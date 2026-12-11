import type { TextExpression } from '../../pipeline/types';
import type { BlockDefinition, SerializedBlock } from './types';

export const valueDefinitions: BlockDefinition[] = [
  { type: 'value_literal', message0: 'text %1', args0: [{ type: 'field_input', name: 'VALUE', text: '' }], output: 'String', colour: 160 },
  { type: 'value_concat', message0: 'join %1 and %2', args0: [{ type: 'input_value', name: 'LEFT', check: 'String' }, { type: 'input_value', name: 'RIGHT', check: 'String' }], output: 'String', colour: 160 },
  { type: 'value_utc', message0: 'UTC now format %1', args0: [{ type: 'input_value', name: 'FORMAT', check: 'String' }], output: 'String', colour: 160 },
  { type: 'value_current_environment', message0: 'current environment', output: 'String', colour: 300 },
  { type: 'value_environment', message0: 'environment variable %1', args0: [{ type: 'field_input', name: 'NAME', text: 'name' }], output: 'String', colour: 300 },
  { type: 'value_secret', message0: 'secret %1', args0: [{ type: 'field_input', name: 'NAME', text: 'NAME' }], output: 'String', colour: 0 },
  { type: 'define_environment', message0: 'environment %1 variable %2 value %3', args0: [{ type: 'field_input', name: 'ENVIRONMENT', text: 'development' }, { type: 'field_input', name: 'NAME', text: 'name' }, { type: 'input_value', name: 'VALUE', check: 'String' }], colour: 300 },
];

export function textToBlock(expression: TextExpression, variableId: (name: string) => string): SerializedBlock {
  const text = (child: TextExpression) => textToBlock(child, variableId);
  switch (expression.kind) {
    case 'literal': return { type: 'value_literal', id: expression.id, fields: { VALUE: expression.value } };
    case 'utc': return { type: 'value_utc', id: expression.id, inputs: { FORMAT: { block: text(expression.formatExpression ?? { kind: 'literal', id: `${expression.id}-format`, value: expression.format }) } } };
    case 'variable': return { type: 'variables_get', id: expression.id, fields: { VAR: { id: variableId(expression.name) } } };
    case 'environment': return expression.name === 'CURRENT_ENVIRONMENT' ? { type: 'value_current_environment', id: expression.id } : { type: 'value_environment', id: expression.id, fields: { NAME: expression.name } };
    case 'concat': return { type: 'value_concat', id: expression.id, inputs: { LEFT: { block: text(expression.left) }, RIGHT: { block: text(expression.right) } } };
    case 'secret': return { type: 'value_secret', id: expression.id, fields: { NAME: expression.name } };
  }
}
