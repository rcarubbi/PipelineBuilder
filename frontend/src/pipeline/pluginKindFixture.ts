import { getBlockData } from '../blockly/blockData';
import { registerProviderKind, type ProviderPluginKindFrontend } from './providers';
import type { PipelineTemplate } from './templates';

const blockType = 'provider_fixture_module_source';
const template = {
  id: 'fixture-plugin-template', name: 'Fixture plugin pipeline', description: 'A pipeline using a contributed provider.',
  source: 'Fixture', category: 'Fixture', categoryIcon: '/fixture-logo.png',
  environments: { dev: { FIXTURE_ENDPOINT: 'https://example.invalid' } },
  definition: { formatVersion: 1, steps: [
    { type: 'read', id: 'fixture-read', criteria: { kind: 'endOfInput' }, provider: {
      providerType: 'plugin', id: 'fixture-source', moduleId: 'fixture.module', kindId: 'source', configVersion: 2,
      config: { endpoint: '${env.FIXTURE_ENDPOINT}' }, schema: [{ name: 'id', type: 'string', nullable: false }],
    } },
    { type: 'write', id: 'fixture-write', provider: {
      providerType: 'csv', id: 'fixture-output', path: '${env.OUTPUT_FILE}', schema: [], delimiter: ',', hasHeader: true,
    } },
  ] },
} satisfies PipelineTemplate;

registerProviderKind({
  moduleId: 'fixture.module', kindId: 'source', label: 'Fixture source', blockType, configVersion: 2,
  capabilities: ['rowSource'],
  textProperties: ['endpoint'], sensitiveProperties: [],
  templates: [template],
  blockDefinition: { type: blockType, message0: 'Fixture source', output: 'DataProvider', colour: 165 },
  schema: [{ name: 'id', type: 'string', nullable: false, precision: 18, scale: 2 }],
  compile: block => ({ config: getBlockData(block).config }),
  serialize: provider => ({ type: blockType, id: provider.id,
    data: JSON.stringify({ config: provider.config, configVersion: provider.configVersion, schema: provider.schema }) }),
} satisfies ProviderPluginKindFrontend);
