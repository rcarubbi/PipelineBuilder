import type * as Blockly from 'blockly/core';
import type { ReactNode } from 'react';
import type { Column, Mapping } from '../../pipeline/types';
import type { BlockData } from '../../blockly/blockData';

export interface SectionProps {
  block: Blockly.Block; configuration: BlockData; inputSchema: Column[];
  data: (changes: BlockData) => void; field: (name: string, value: string) => void;
  onChange: () => void; onDiscover: () => void;
  inputFiles: { id: string; name: string; pipelineId: string | null; runId: string | null }[];
  selectInput: (id: string) => void; mappings: Mapping[]; mapping: (index: number, changes: Partial<Mapping>) => void;
  providerInput: boolean; providerOutput: boolean; fileFormat: string | undefined;
  delimiter: () => ReactNode; headerOption: () => ReactNode; role: string | undefined; pipelineId?: string;
}
