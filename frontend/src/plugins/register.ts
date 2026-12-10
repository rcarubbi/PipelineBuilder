import { api } from '../pipeline/api';
import { registerProviderKind, type ProviderPluginKindFrontend } from '../pipeline/providers';

type PluginWindow = typeof globalThis & Record<string, unknown>;

const globalName = (moduleId: string, kindId: string) =>
  `PipelineBuilderPlugin_${`${moduleId}_${kindId}`.replace(/[^A-Za-z0-9_]/g, '_')}`;

function loadScript(url: URL) {
  return new Promise<void>((resolve, reject) => {
    const script = document.createElement('script');
    script.src = url.href;
    script.async = true;
    script.onload = () => { script.remove(); resolve(); };
    script.onerror = () => { script.remove(); reject(new Error('Could not load a provider plugin frontend module.')); };
    document.head.appendChild(script);
  });
}

export async function registerProviderPlugins() {
  const contributions = await api.providerPluginFrontends();
  const runtime = globalThis as PluginWindow;
  for (const contribution of contributions) {
    const name = globalName(contribution.moduleId, contribution.kindId);
    const url = new URL(`/api/v1/provider-plugins/${encodeURIComponent(contribution.moduleId)}/frontend/${encodeURIComponent(contribution.kindId)}.kind.js`, location.origin);
    await loadScript(url);
    const kind = runtime[name] as ProviderPluginKindFrontend | undefined;
    if (!kind || kind.moduleId !== contribution.moduleId || kind.kindId !== contribution.kindId)
      throw new Error(`Provider plugin frontend '${contribution.moduleId}/${contribution.kindId}' did not match its package manifest.`);
    registerProviderKind(kind);
  }
}
