import { forwardRef, useEffect, useImperativeHandle, useRef } from 'react';
import * as Blockly from 'blockly/core';
import { seedWorkspace, setTriggerBlockOptions, toolbox } from './workspace';
import { BlocklyDialogs } from './BlocklyDialogs';

const lightTheme = Blockly.Theme.defineTheme('pipeline-light', {
  name: 'pipeline-light',
  base: Blockly.Themes.Zelos,
  componentStyles: {
    workspaceBackgroundColour: '#F1F4EE',
    toolboxBackgroundColour: '#FAFBF7',
    toolboxForegroundColour: '#18363A',
    flyoutBackgroundColour: '#FAFBF7',
    flyoutForegroundColour: '#18363A',
    scrollbarColour: '#8CA7A0',
    insertionMarkerColour: '#087E83',
    markerColour: '#D2A83E',
    cursorColour: '#075F64',
  },
  fontStyle: { family: 'Atkinson Hyperlegible, sans-serif', size: 12, weight: '600' },
});
const darkTheme = Blockly.Theme.defineTheme('pipeline-dark', {
  name: 'pipeline-dark',
  base: Blockly.Themes.Zelos,
  componentStyles: {
    workspaceBackgroundColour: '#101817',
    toolboxBackgroundColour: '#14211E',
    toolboxForegroundColour: '#E5EEE9',
    flyoutBackgroundColour: '#192623',
    flyoutForegroundColour: '#E5EEE9',
    scrollbarColour: '#65877A',
    insertionMarkerColour: '#77D2C4',
    markerColour: '#F3CE74',
    cursorColour: '#77D2C4',
    selectedGlowColour: '#77D2C4',
  },
  fontStyle: { family: 'Atkinson Hyperlegible, sans-serif', size: 12, weight: '600' },
});

export interface EditorHandle { workspace: () => Blockly.WorkspaceSvg }
interface Props {
  onChange: () => void; onSelect: (id: string | null) => void; onReady?: () => void;
  onRestoreError?: (message: string) => void;
  initialWorkspace?: Record<string, unknown>;
  scheduleAliases?: string[];
  sourcePipelines?: { id: string; name: string; environments: string[] }[];
  currentPipelineId?: string;
  environments?: string[];
}

export const BlockEditor = forwardRef<EditorHandle, Props>(function BlockEditor({
  onChange, onSelect, onReady, onRestoreError, initialWorkspace, scheduleAliases = [], sourcePipelines = [], currentPipelineId = '', environments = [],
}, ref) {
  const element = useRef<HTMLDivElement>(null);
  const workspace = useRef<Blockly.WorkspaceSvg | null>(null);
  const callbacks = useRef({ onChange, onSelect, onReady, onRestoreError, scheduleAliases, sourcePipelines, currentPipelineId, environments });
  callbacks.current = { onChange, onSelect, onReady, onRestoreError, scheduleAliases, sourcePipelines, currentPipelineId, environments };
  const initial = useRef(initialWorkspace);
  useImperativeHandle(ref, () => ({ workspace: () => {
    if (!workspace.current) throw new Error('Editor is not ready.');
    return workspace.current;
  } }), []);

  useEffect(() => {
    const current = Blockly.inject(element.current!, {
      toolbox, renderer: 'zelos', theme: lightTheme, media: '/blockly/', sounds: false, trashcan: true,
      zoom: { controls: true, wheel: true, startScale: 0.85 },
      move: { scrollbars: true, drag: true, wheel: true },
    });
    workspace.current = current;
    const applyTheme = () => current.setTheme(document.documentElement.dataset.theme === 'dark' ? darkTheme : lightTheme);
    applyTheme();
    const themeObserver = new MutationObserver(applyTheme);
    themeObserver.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
    setTriggerBlockOptions(current, callbacks.current.scheduleAliases, callbacks.current.sourcePipelines,
      callbacks.current.currentPipelineId, callbacks.current.environments);
    Blockly.Events.disable();
    try {
      if (initial.current) {
        try { Blockly.serialization.workspaces.load(initial.current, current); }
        catch {
          callbacks.current.onRestoreError?.('This pipeline workspace contains a block the editor no longer supports. The saved pipeline was not changed.');
        }
      } else seedWorkspace(current);
    } finally { Blockly.Events.enable(); }
    const listener = (event: Blockly.Events.Abstract) => {
      if (event.type === Blockly.Events.SELECTED) {
        const id = (event as Blockly.Events.Selected).newElementId;
        // Moving focus to the properties panel deselects Blockly, but must not close the inspector.
        if (id) callbacks.current.onSelect(id);
      }
      if (event.type === Blockly.Events.BLOCK_CHANGE && (event as Blockly.Events.BlockChange).name === 'SOURCE_PIPELINE')
        setTriggerBlockOptions(current, callbacks.current.scheduleAliases, callbacks.current.sourcePipelines,
          callbacks.current.currentPipelineId, callbacks.current.environments);
      if (!event.isUiEvent) callbacks.current.onChange();
    };
    current.addChangeListener(listener);
    (callbacks.current.onReady ?? callbacks.current.onChange)();
    const observer = new ResizeObserver(() => Blockly.svgResize(current));
    observer.observe(element.current!);
    return () => { observer.disconnect(); themeObserver.disconnect(); current.removeChangeListener(listener); current.dispose(); workspace.current = null; };
  }, []);

  return <><div ref={element} className="canvas" role="region" aria-label="Pipeline block canvas" /><BlocklyDialogs /></>;
});
