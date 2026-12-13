import type * as Blockly from 'blockly/core';

export const triggerFileSection = {
  matches: (block: Blockly.Block) => block.type === 'trigger_file',
  Component: TriggerFileSection,
};

function TriggerFileSection() {
  return <>
    <p className="muted">Connect a text value for the relative path under the server input folder. Uploaded files are available under <code>managed/shared/</code> or <code>managed/&lt;pipeline-id&gt;/</code>.</p>
    <p className="muted">The file trigger polls every 2 seconds. “Added” fires when the watched path appears; “updated” fires when its contents or timestamp changes.</p>
  </>;
}
