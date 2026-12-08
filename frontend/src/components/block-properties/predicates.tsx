import type * as Blockly from 'blockly/core';
import { getBlockData } from '../../blockly/blockData';
import { VariableModeField } from '../VariableModeField';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import type { SectionProps } from './types';

export const predicateColumnSection = {
  matches: (block: Blockly.Block) => block.type === 'predicate_compare' || block.type === 'predicate_null',
  Component: ({ block, field }: SectionProps) =>
    <label>Column<Input value={block.getFieldValue('COLUMN')} onChange={e => field('COLUMN', e.target.value)} /></label>,
};

export const predicateCompareSection = {
  matches: (block: Blockly.Block) => block.type === 'predicate_compare',
  Component: PredicateCompareSection,
};

export const predicateNullSection = {
  matches: (block: Blockly.Block) => block.type === 'predicate_null',
  Component: PredicateNullSection,
};

export const predicateLogicSection = {
  matches: (block: Blockly.Block) => block.type === 'predicate_logic',
  Component: ({ block, field }: SectionProps) =>
    <label>Operator<Select value={block.getFieldValue('OP')} onChange={e => field('OP', e.target.value)}><option value="and">AND</option><option value="or">OR</option></Select></label>,
};

function PredicateCompareSection({ block, configuration, data, field }: SectionProps) {
  return <>
    <VariableModeField label="Operator" variable={!!configuration.predicate?.operatorVariable}
      variableValue={String(configuration.predicate?.operatorVariable ?? '')} placeholder="${var.OPERATOR}"
      onModeChange={mode => data({ predicate: { ...(configuration.predicate ?? {}), operatorVariable: mode ? String(configuration.predicate?.operatorVariable || '${var.OPERATOR}') : '' } })}
      onVariableChange={operatorVariable => data({ predicate: { ...(getBlockData(block).predicate ?? {}), operatorVariable } })}>
      <label className="field-control"><span className="visually-hidden">Operator</span><Select value={block.getFieldValue('OP')} onChange={e => field('OP', e.target.value)}>
        {['equal', 'notEqual', 'greater', 'greaterOrEqual', 'less', 'lessOrEqual'].map(op => <option key={op}>{op}</option>)}
      </Select></label>
    </VariableModeField>
    <label>Constant<Input value={block.getFieldValue('VALUE')} onChange={e => field('VALUE', e.target.value)} /></label>
  </>;
}

function PredicateNullSection({ block, configuration, data, field }: SectionProps) {
  return <VariableModeField label="Null check" variable={!!configuration.predicate?.isNullVariable}
    variableValue={String(configuration.predicate?.isNullVariable ?? '')} placeholder="${env.IS_NULL}"
    onModeChange={mode => data({ predicate: { ...(configuration.predicate ?? {}), isNullVariable: mode ? String(configuration.predicate?.isNullVariable || '${env.IS_NULL}') : '' } })}
    onVariableChange={isNullVariable => data({ predicate: { ...(getBlockData(block).predicate ?? {}), isNullVariable } })}>
    <label className="field-control"><span className="visually-hidden">Null check</span><Select value={block.getFieldValue('IS_NULL')} onChange={e => field('IS_NULL', e.target.value)}><option value="TRUE">is null</option><option value="FALSE">is not null</option></Select></label>
  </VariableModeField>;
}
