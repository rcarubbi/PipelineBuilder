import { useEffect, useState } from 'react';
import { ArrowLeft, Download, FileUp, FolderOpen, Trash2 } from 'lucide-react';
import { PageHeader } from '../components/PageHeader';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { useSession } from '../auth/SessionContext';
import { Toast, Toaster } from '../components/Toast';
import { api } from '../pipeline/api';
import { formatDateTime } from '../lib/date';
import type { PipelineList } from '../pipeline/types';

type ManagedFile = { id: string; name: string; pipelineId: string | null; size: number; createdAt: string; runId: string | null };

export function FilesPage() {
  const { session } = useSession();
  const [files, setFiles] = useState<ManagedFile[]>([]);
  const [pipelines, setPipelines] = useState<PipelineList['pipelines']>([]);
  const [folder, setFolder] = useState(() => new URLSearchParams(window.location.search).get('pipeline') ?? 'root');
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);
  const [deleting, setDeleting] = useState<ManagedFile | null>(null);

  async function refresh() {
    try {
      const [managedFiles, result] = await Promise.all([api.inputFiles(), api.pipelines(1)]);
      setFiles(managedFiles);
      const all = [...result.pipelines];
      for (let page = 2; result.hasMore; page++) {
        const next = await api.pipelines(page);
        all.push(...next.pipelines);
        if (!next.hasMore) break;
      }
      setPipelines(all);
      setError('');
    } catch (ex) { setError(ex instanceof Error ? ex.message : 'Could not load files.'); }
  }
  useEffect(() => { void refresh(); }, []);

  const folders = [
    { id: 'shared', name: 'Shared', count: files.filter(file => !file.pipelineId).length },
    ...pipelines.map(pipeline => ({ id: pipeline.id, name: pipeline.name, count: files.filter(file => file.pipelineId === pipeline.id).length })),
  ];
  const selectedFolder = folders.find(item => item.id === folder);
  const folderFiles = files.filter(file => file.pipelineId === (folder === 'shared' ? null : folder));

  async function upload(file?: File) {
    if (!file || folder === 'root') return;
    setBusy(true);
    setError(''); setMessage('');
    try { await api.uploadInput(file, folder === 'shared' ? null : folder); setMessage(`Uploaded ${file.name}.`); await refresh(); }
    catch (ex) { setError(ex instanceof Error ? ex.message : 'Upload failed.'); }
    finally { setBusy(false); }
  }

  async function remove(file: ManagedFile) {
    setDeleting(null);
    setError(''); setMessage('');
    try { await api.deleteInput(file.id); setMessage(`Deleted ${file.name}.`); await refresh(); }
    catch (ex) { setError(ex instanceof Error ? ex.message : 'Could not delete file.'); }
  }

  return <>
    <PageHeader page="Files" />
    <main className="files-page">
      <div className="screen-heading"><div><p className="eyebrow">Workspace</p><h2>Files</h2></div>
        <p>Files can be reused as inputs across pipelines.</p></div>
      {(message || error) && <Toaster>
        {message && <Toast key={`message:${message}`}>{message}</Toast>}
        {error && <Toast key={`error:${error}`} variant="destructive">{error}</Toast>}
      </Toaster>}
      <section className="files-panel" aria-label="Files">
        <div className="files-panel-heading">
          <div><h3>{selectedFolder?.name ?? 'Folders'}</h3>
            <p>{folder === 'root' ? 'Choose Shared or a pipeline folder. Files belong inside folders.' : 'Upload files, reuse pipeline outputs, or remove files.'}</p>
          </div>
          {folder !== 'root' && <button className="file-back" onClick={() => setFolder('root')}><ArrowLeft aria-hidden="true" /> Folders</button>}
        </div>
        {folder === 'root' ? <div className="managed-file-list folder-list">
          {folders.map(item => <button className="managed-file folder-entry" key={item.id} onClick={() => setFolder(item.id)}>
            <FolderOpen aria-hidden="true" /><span className="managed-file-info"><strong>{item.name}</strong><span>{item.count} files</span></span>
          </button>)}
        </div> : <>
          {session.authenticated && <div className="file-upload">
            <label className="upload-control"><FileUp aria-hidden="true" /><span>{busy ? 'Uploading…' : 'Upload file'}</span>
              <input type="file" disabled={busy} onChange={event => { void upload(event.target.files?.[0]); event.target.value = ''; }} />
            </label>
            <small>Any file · max 25 MiB</small>
          </div>}
          {folderFiles.length ? <div className="managed-file-list">{folderFiles.map(file => <article className="managed-file" key={file.id}>
            <FolderOpen aria-hidden="true" /><div className="managed-file-info"><strong>{file.name}</strong>
              <span>{file.runId ? 'Pipeline output' : 'Uploaded'} · {formatBytes(file.size)} · {formatDateTime(file.createdAt)}</span></div>
            <a className="file-download" href={`/api/v1/files/inputs/${file.id}/download`} aria-label={`Download ${file.name}`}><Download aria-hidden="true" /></a>
            {session.authenticated && <button className="file-delete" aria-label={`Delete ${file.name}`} onClick={() => setDeleting(file)}><Trash2 aria-hidden="true" /></button>}
          </article>)}</div> : <p className="file-empty">Folder is empty. Upload a file or run its pipeline to create outputs.</p>}
        </>}
      </section>
    </main>
    <ConfirmDialog open={!!deleting} title={`Delete ${deleting?.name ?? 'file'}?`}
      description="Pipelines that use this file will no longer be able to read it."
      confirmLabel="Delete file" onCancel={() => setDeleting(null)}
      onConfirm={() => { if (deleting) void remove(deleting); }} />
  </>;
}

function formatBytes(bytes: number) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}
