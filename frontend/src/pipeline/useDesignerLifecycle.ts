import { useCallback, useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react';
import type { PipelineDraftSnapshot } from './document';

type SavedBaseline = { draft: PipelineDraftSnapshot; needsUpgrade: boolean };
export type DesignerLeaveGuard = (leave: () => void) => void;

export function useDesignerLifecycle(canEdit: boolean, leaveGuard?: RefObject<DesignerLeaveGuard | null>) {
  const [revision, setRevision] = useState(0);
  const [dirty, setDirty] = useState(true);
  const baseline = useRef<SavedBaseline | null>(null);
  const currentDraft = useRef<PipelineDraftSnapshot | null>(null);
  const allowUnload = useRef(false);
  const [leave, setLeave] = useState<(() => void) | null>(null);

  const hasChanges = useCallback((draft: PipelineDraftSnapshot | null) => {
    const saved = baseline.current;
    return !saved || saved.needsUpgrade || !draft ||
      draft.name !== saved.draft.name ||
      JSON.stringify(draft.workspace) !== JSON.stringify(saved.draft.workspace) ||
      JSON.stringify(draft.environments) !== JSON.stringify(saved.draft.environments);
  }, []);

  const updateDraft = useCallback((draft: PipelineDraftSnapshot | null) => {
    currentDraft.current = draft;
    setDirty(hasChanges(draft));
  }, [hasChanges]);

  const restoreSaved = useCallback((revision: number, draft: PipelineDraftSnapshot, needsUpgrade: boolean) => {
    baseline.current = { draft, needsUpgrade };
    setRevision(revision);
    updateDraft(draft);
  }, [updateDraft]);

  function normalizeSavedWorkspace(workspace: PipelineDraftSnapshot['workspace']) {
    if (baseline.current) baseline.current.draft = { ...baseline.current.draft, workspace };
  }

  function acknowledgeSave(revision: number, submitted: PipelineDraftSnapshot) {
    baseline.current = { draft: submitted, needsUpgrade: false };
    setRevision(revision);
    setDirty(hasChanges(currentDraft.current));
  }

  const shouldConfirmLeave = canEdit && dirty;
  const requestLeave = useCallback<DesignerLeaveGuard>(proceed => setLeave(() => proceed), []);
  useLayoutEffect(() => {
    if (!leaveGuard || !shouldConfirmLeave) return;
    leaveGuard.current = requestLeave;
    return () => { leaveGuard.current = null; };
  }, [leaveGuard, requestLeave, shouldConfirmLeave]);

  useEffect(() => {
    if (!shouldConfirmLeave) return;
    const beforeUnload = (event: BeforeUnloadEvent) => {
      if (!allowUnload.current) event.preventDefault();
    };
    const onClick = (event: MouseEvent) => {
      if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.altKey || event.shiftKey) return;
      const anchor = event.target instanceof Element ? event.target.closest<HTMLAnchorElement>('a[href]') : null;
      if (!anchor || anchor.target && anchor.target !== '_self' || anchor.hasAttribute('download')) return;
      event.preventDefault();
      const destination = anchor.href;
      requestLeave(() => {
        allowUnload.current = true;
        window.location.assign(destination);
      });
    };
    window.addEventListener('beforeunload', beforeUnload);
    document.addEventListener('click', onClick);
    return () => {
      window.removeEventListener('beforeunload', beforeUnload);
      document.removeEventListener('click', onClick);
    };
  }, [requestLeave, shouldConfirmLeave]);

  return {
    revision, dirty, hasChanges, restoreSaved, normalizeSavedWorkspace, updateDraft, acknowledgeSave,
    leaveRequested: leave !== null,
    stay: () => setLeave(null),
    discard: () => { setLeave(null); leave?.(); },
  };
}
