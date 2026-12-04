import assert from 'node:assert/strict';
import { once } from 'node:events';
import test from 'node:test';
import { createSampleApiServer } from './server.mjs';

test('customers endpoint accepts one row and batches, upserting by id', async t => {
  const server = createSampleApiServer().listen(0, '127.0.0.1');
  await once(server, 'listening');
  t.after(() => new Promise(resolve => server.close(resolve)));
  const url = `http://127.0.0.1:${server.address().port}/customers`;
  const post = (body) => fetch(url, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) });

  const single = await post({ id: 1, name: 'Ana', age: 32, country: 'BR' });
  assert.equal(single.status, 202);
  assert.deepEqual(await single.json(), { accepted: 1 });

  const batch = await post([
    { id: 1, name: 'Ana Updated', age: 32, country: 'BR' },
    { id: 2, name: 'Sam', age: 17, country: 'US' },
  ]);
  assert.equal(batch.status, 202);
  assert.deepEqual(await batch.json(), { accepted: 2 });

  const invalid = await post({ id: '3', name: 'Lee', age: 25, country: 'BR' });
  assert.equal(invalid.status, 400);

  const result = await fetch(url);
  assert.deepEqual(await result.json(), { customers: [
    { id: 1, name: 'Ana Updated', age: 32, country: 'BR' },
    { id: 2, name: 'Sam', age: 17, country: 'US' },
  ] });
});
