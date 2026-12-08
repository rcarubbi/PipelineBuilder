import type { SavedPipeline } from './types';

export { parseImport } from './document';

export function downloadPipeline(pipeline: SavedPipeline): string {
  const envelope = {
    format: 'pipeline-builder/pipeline', formatVersion: 1, exportedAt: new Date().toISOString(),
    pipeline: pipeline.document,
  };
  // Control characters are intentionally stripped from file names.
  // oxlint-disable-next-line no-control-regex
  const safeName = pipeline.document.name.replace(/[<>:"/\\|?*\u0000-\u001f]/g, '_').trim() || 'pipeline';
  const fileName = `${safeName}.json`;
  const url = URL.createObjectURL(new Blob([JSON.stringify(envelope, null, 2)], { type: 'application/json' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  document.body.append(link);
  link.click();
  link.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 0);
  return fileName;
}
