import type * as Blockly from 'blockly/core';
import { ColumnEditor } from '../ColumnEditor';
import { IconButton } from '../Icon';
import type { SectionProps } from './types';

export const csvSection = {
  matches: (block: Blockly.Block) => block.type === 'provider_csv',
  Component: CsvSection,
};

function CsvSection({ configuration, data, onDiscover, providerInput, headerOption }: SectionProps) {
  return <>
    <p>Connect a text value to set the delimiter.</p>
    {headerOption()}
    {providerInput && <>
      <IconButton icon="search" label="Discover schema (100 records)" onClick={onDiscover} />
      <p className="muted">Review inferred types before saving. Later rows must match this schema.</p>
      <ColumnEditor columns={configuration.schema ?? []} onChange={schema => data({ schema })} />
    </>}
  </>;
}
