import type * as Blockly from 'blockly/core';
import { ColumnEditor } from '../ColumnEditor';
import { IconButton } from '../Icon';
import type { SectionProps } from './types';

export const csvOutputSection = {
  matches: (block: Blockly.Block) => block.type === 'pipeline_csvOutput',
  Component: CsvOutputSection,
};

export const csvSection = {
  matches: (block: Blockly.Block) => block.type === 'provider_csv' || block.type === 'pipeline_csv',
  Component: CsvSection,
};

function CsvOutputSection({ delimiter, headerOption }: SectionProps) {
  return <>
    {delimiter()}
    {headerOption()}
  </>;
}

function CsvSection({ block, configuration, data, onDiscover, providerInput, delimiter, headerOption }: SectionProps) {
  return <>
    {delimiter()}
    {headerOption()}
    {(block.type === 'pipeline_csv' || providerInput) && <>
      <IconButton icon="search" label="Discover schema (100 records)" onClick={onDiscover} />
      <p className="muted">Review inferred types before saving. Later rows must match this schema.</p>
      <ColumnEditor columns={configuration.schema ?? []} onChange={schema => data({ schema })} />
    </>}
  </>;
}
