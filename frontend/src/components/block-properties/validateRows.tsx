import type * as Blockly from 'blockly/core';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import type { SectionProps } from './types';

export const validateRowsSection = {
  matches: (block: Blockly.Block) => block.type === 'pipeline_validateRows',
  Component: ValidateRowsSection,
};

function ValidateRowsSection({ configuration, data }: SectionProps) {
  return <>
    <label>Rule name<Input value={String(configuration.ruleName ?? 'Valid row')} onChange={e => data({ ruleName: e.target.value })} /></label>
    <label>Invalid row action<Select value={String(configuration.onInvalid ?? 'Fail')} onChange={e => data({ onInvalid: e.target.value })}>
      <option value="Fail">Fail run (default)</option><option value="Skip">Skip invalid row</option>
    </Select></label>
    <p className="muted">Attach criteria blocks. A false result fails or rejects the row; schema remains unchanged.</p>
  </>;
}
