import type * as Blockly from 'blockly/core';

export const filterSection = {
  matches: (block: Blockly.Block) => block.type === 'pipeline_filter',
  Component: () => <p>Attach criteria blocks on the canvas. Select the expression to edit its column and constant.</p>,
};
