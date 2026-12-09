import { pipelineTemplates } from './templates';

const categories = ['Files', 'Databases', 'APIs', 'Messaging'] as const;

it('provides six distinct templates in every category', () => {
  for (const category of categories) {
    const templates = pipelineTemplates.filter(template => template.category === category);
    expect(templates.length).toBeGreaterThanOrEqual(6);
    expect(new Set(templates.map(template => template.id)).size).toBe(templates.length);
  }
});

it('preconfigures every environment reference without embedding secrets', () => {
  for (const template of pipelineTemplates) {
    const references = [...JSON.stringify(template.definition).matchAll(/\$\{env\.([A-Za-z_][A-Za-z0-9_]*)\}/g)]
      .map(([, name]) => name);
    const defaults = template.environments?.development;

    expect(defaults).toBeDefined();
    for (const name of references) expect(defaults).toHaveProperty(name);
    for (const name of Object.keys(defaults ?? {})) expect(JSON.stringify(template.definition)).toContain(`\${env.${name}}`);
    expect(JSON.stringify(template.environments)).not.toContain('${secret.');
  }
});

it('provides Compose demo credential defaults separately from pipeline definitions', () => {
  const reader = pipelineTemplates.find(template => template.id === 'postgres-region-sales')!;
  const writer = pipelineTemplates.find(template => template.id === 'customers-to-postgres')!;
  const rabbit = pipelineTemplates.find(template => template.id === 'rabbitmq-to-csv')!;

  expect(reader.demoSecrets).toEqual({ development: { DEMO_POSTGRES_PASSWORD: 'local-demo-reader-password' } });
  expect(writer.demoSecrets).toEqual({ development: { DEMO_POSTGRES_WRITER_PASSWORD: 'local-demo-writer-password' } });
  expect(rabbit.demoSecrets).toEqual({ development: { RABBITMQ_PASSWORD: 'local-development-only' } });
  for (const template of pipelineTemplates) {
    const referenced = [...JSON.stringify(template.definition).matchAll(/\$\{secret\.([A-Za-z_][A-Za-z0-9_]*)\}/g)]
      .map(([, name]) => name);
    const defaults = Object.values(template.demoSecrets ?? {}).flatMap(Object.keys);
    for (const name of referenced) expect(defaults).toContain(name);
    for (const name of defaults) expect(referenced).toContain(name);
    for (const environment of Object.keys(template.demoSecrets ?? {})) expect(template.environments).toHaveProperty(environment);
    expect(JSON.stringify(template.definition)).not.toMatch(/local-demo-|local-development-only/);
  }
});

it.each([
  ['sqlserver-demo-orders', 'sqlserver'],
  ['sqlite-demo-orders', 'sqlite'],
  ['oracle-demo-orders', 'oracle'],
  ['mongodb-demo-orders', 'mongodb'],
] as const)('provides a Compose demo template for %s', (id, providerType) => {
  const template = pipelineTemplates.find(item => item.id === id)!;

  expect(template.category).toBe('Databases');
  expect(template.definition.steps[0]).toMatchObject({
    type: 'read',
    provider: { providerType },
  });
  expect(template.definition.steps.at(-1)).toMatchObject({ type: 'write', provider: { providerType: 'csv' } });
});

it('projects out MongoDB’s implicit _id in the demo template', () => {
  const template = pipelineTemplates.find(item => item.id === 'mongodb-demo-orders')!;

  expect(template.definition.steps[0]).toMatchObject({
    type: 'read',
    provider: {
      providerType: 'mongodb',
      query: '[{"$project":{"_id":0,"order_id":1,"region":1,"order_total":1}},{"$sort":{"order_id":1}}]',
    },
  });
});
