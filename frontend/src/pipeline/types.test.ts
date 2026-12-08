import { inferSchemas, type Definition } from './types';

it('propagates the mapped output schema to filters and output', () => {
  const definition: Definition = { formatVersion: 1, steps: [
    { type: 'read', id: 'in', provider: { providerType: 'csv', id: 'in-provider', path: 'input.csv', delimiter: ',', hasHeader: true, schema: [{ name: 'Age', type: 'string', nullable: false }] } },
    { type: 'map', id: 'map', mappings: [{ source: 'Age', target: { name: 'age', type: 'int64', nullable: false } }] },
    { type: 'filter', id: 'filter', criteria: { kind: 'compare', column: 'age', operator: 'greater', value: '18' } },
    { type: 'write', id: 'out', provider: { providerType: 'parquet', id: 'out-provider', path: 'output.parquet' } },
  ] };
  const schemas = inferSchemas(definition);
  expect(schemas[2].input).toEqual([{ name: 'age', type: 'int64', nullable: false }]);
  expect(schemas[3].input).toEqual(schemas[2].input);
  expect(schemas[3].output).toEqual([]);
});
