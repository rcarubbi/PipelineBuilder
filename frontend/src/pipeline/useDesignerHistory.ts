import { useEffect, useEffectEvent, useRef } from 'react';
import type { DesignerLeaveGuard } from './useDesignerLifecycle';

export function useDesignerHistory(onTraverse: () => void) {
  const position = useRef(0);
  const leaveGuard = useRef<DesignerLeaveGuard | null>(null);
  const traverse = useEffectEvent(onTraverse);

  useEffect(() => {
    position.current = history.state?.pipelineHistoryPosition ?? 0;
    history.replaceState({ ...history.state, pipelineHistoryPosition: position.current }, '');
    let pending: { target: number; phase: 'restoring' | 'prompting' | 'confirmed' } | null = null;

    function onPopState(event: PopStateEvent) {
      const next: number | undefined = event.state?.pipelineHistoryPosition;
      if (next === position.current && pending?.phase === 'restoring') {
        const restored = pending;
        restored.phase = 'prompting';
        const proceed = () => {
          if (pending !== restored) return;
          restored.phase = 'confirmed';
          history.go(restored.target - position.current);
        };
        if (leaveGuard.current) leaveGuard.current(proceed);
        else proceed();
        return;
      }

      const replaying = pending?.phase === 'confirmed' && next === pending.target;
      if (next !== undefined && next !== position.current && !replaying && leaveGuard.current) {
        // popstate runs after traversal. Restore the original entry without replacing
        // either URL, then replay the same traversal only if the user discards.
        pending = { target: next, phase: 'restoring' };
        history.go(position.current - next);
        return;
      }

      pending = null;
      if (next !== undefined) position.current = next;
      traverse();
    }

    window.addEventListener('popstate', onPopState);
    return () => window.removeEventListener('popstate', onPopState);
  }, []);

  function pushDesigner(url: string) {
    const next = position.current + 1;
    history.pushState({ pipelineHistoryPosition: next }, '', url);
    position.current = next;
  }

  return { leaveGuard, pushDesigner };
}
