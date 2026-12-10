import { api } from '../pipeline/api';
import { providerKind, type ProviderPluginKindFrontend } from '../pipeline/providers';
import { registerProviderPlugins } from './register';

vi.mock('../pipeline/api', () => ({ api: { providerPluginFrontends: vi.fn() } }));

afterEach(() => vi.restoreAllMocks());

it('loads frontend kinds from their backend-served plugin URLs', async () => {
  const kind: ProviderPluginKindFrontend = {
    moduleId: 'runtime.test', kindId: 'source', label: 'Runtime source', blockType: 'provider_runtime_test_source',
    configVersion: 1, capabilities: ['rowSource'], blockDefinition: { type: 'provider_runtime_test_source' },
    schema: [{ name: 'id', type: 'string', nullable: false }],
    compile: () => ({ config: {} }), serialize: () => ({}),
  };
  vi.mocked(api.providerPluginFrontends).mockResolvedValue([{ moduleId: kind.moduleId, kindId: kind.kindId }]);
  const append = vi.spyOn(document.head, 'appendChild').mockImplementation(element => {
    const script = element as HTMLScriptElement;
    Object.assign(globalThis, { PipelineBuilderPlugin_runtime_test_source: kind });
    queueMicrotask(() => script.dispatchEvent(new Event('load')));
    return element;
  });

  await registerProviderPlugins();

  expect((append.mock.calls[0][0] as HTMLScriptElement).src)
    .toBe(`${location.origin}/api/v1/provider-plugins/runtime.test/frontend/source.kind.js`);
  expect(providerKind(kind.moduleId, kind.kindId)).toBe(kind);
  expect((globalThis as typeof globalThis & Record<string, unknown>).PipelineBuilderPlugin_runtime_test_source).toBe(kind);
});
