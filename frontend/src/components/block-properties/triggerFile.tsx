import type * as Blockly from 'blockly/core';
import { Input } from '../ui/input';
import type { SectionProps } from './types';

export const triggerFileSection = {
  matches: (block: Blockly.Block) => block.type === 'trigger_file',
  Component: TriggerFileSection,
};

function TriggerFileSection({ block, field }: SectionProps) {
  const watchedPath = String(block.getFieldValue('PATH') ?? '').trim();
  return <>
    <label>File to monitor<Input aria-label="File to monitor" value={watchedPath}
      onChange={event => field('PATH', event.target.value)} placeholder="incoming/test.txt" /></label>
    <p className="muted">Monitors <code>{watchedPath || 'path under input root'}</code> on the server, relative to its configured input folder. With Docker Compose, that folder is the project’s <code>data/input</code>. Uploaded files are available under <code>managed/shared/</code> or <code>managed/&lt;pipeline-id&gt;/</code>; use that relative path here to watch an uploaded file.</p>
    <p className="muted">The file trigger polls every 2 seconds. “Added” fires when the watched path appears; “updated” fires when its contents or timestamp changes.</p>
  </>;
}
