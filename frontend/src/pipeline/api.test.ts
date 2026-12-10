import { api } from './api';
import type { PipelineDocument } from './types';

afterEach(() => vi.unstubAllGlobals());

const csrfResponse = () => new Response(JSON.stringify({ requestToken: 'test-csrf-token' }));

it('turns backend ProblemDetails into readable errors', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify({ title: 'Validation failed', errors: [{ code: 'csv', message: 'Unknown column age.' }] }), { status: 400 })));
  await expect(api.load('pipeline')).rejects.toThrow('Unknown column age.');
});

it('lists frontend provider plugin kinds from the backend', async () => {
  const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify([{ moduleId: 'example.connector', kindId: 'source' }])));
  vi.stubGlobal('fetch', fetchMock);

  await expect(api.providerPluginFrontends()).resolves.toEqual([{ moduleId: 'example.connector', kindId: 'source' }]);

  expect(fetchMock).toHaveBeenCalledWith('/api/v1/provider-plugins/frontend', expect.objectContaining({ method: 'GET' }));
});

it('turns non-JSON server failures into a recoverable message', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('Bad gateway', { status: 502 })));
  await expect(api.schedules()).rejects.toThrow('The server could not complete this request (502). Try again.');
});

it('turns network failures into a recoverable message', async () => {
  vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));
  await expect(api.schedules()).rejects.toThrow('Cannot reach the server. Check that it is running and try again.');
});

it('shows standard validation problem details for malformed payloads', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify({
    type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1',
    title: 'The request payload is invalid.',
    status: 400,
    errors: { '$.document.definition.steps[0]': ['The JSON value could not be converted.'] },
  }), { status: 400 })));
  await expect(api.schedules()).rejects.toThrow('The JSON value could not be converted.');
});

it('uses the Problem Details detail when no validation errors are supplied', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify({
    title: 'Request failed',
    detail: 'The operation could not be completed.',
    status: 500,
  }), { status: 500 })));
  await expect(api.schedules()).rejects.toThrow('The operation could not be completed.');
});

it('treats an empty 204 delete response as success', async () => {
  const fetchMock = vi.fn().mockImplementation((url: string) => Promise.resolve(url === '/api/v1/auth/csrf'
    ? csrfResponse()
    : new Response(null, { status: 204 })));
  vi.stubGlobal('fetch', fetchMock);

  await expect(api.deleteInput('file-1')).resolves.toBeUndefined();
  await expect(api.logout()).resolves.toBeUndefined();
});

it('starts a run from an explicit saved revision and environment', async () => {
  const fetchMock = vi.fn().mockImplementation((url: string) => Promise.resolve(url === '/api/v1/auth/csrf'
    ? csrfResponse()
    : new Response(JSON.stringify({ id: 'run', status: 'Queued' }), { status: 202 })));
  vi.stubGlobal('fetch', fetchMock);
  await api.run('pipeline', 3, 'test');
  expect(fetchMock).toHaveBeenCalledWith('/api/v1/runs', expect.objectContaining({ method: 'POST', body: JSON.stringify({ pipelineId: 'pipeline', revision: 3, environment: 'test' }) }));
  expect(fetchMock.mock.calls.some(([url]) => url === '/api/v1/auth/csrf')).toBe(true);
});

it('posts current and new password with the CSRF header', async () => {
  const fetchMock = vi.fn().mockImplementation((url: string) => Promise.resolve(url === '/api/v1/auth/csrf'
    ? csrfResponse()
    : new Response(JSON.stringify({ changed: true }))));
  vi.stubGlobal('fetch', fetchMock);

  await expect(api.changePassword('Old-Password-123!', 'New-Password-456!')).resolves.toEqual({ changed: true });

  const request = fetchMock.mock.calls.find(([url]) => url === '/api/v1/auth/password');
  expect(request?.[1]).toMatchObject({
    method: 'POST',
    body: JSON.stringify({ currentPassword: 'Old-Password-123!', newPassword: 'New-Password-456!' }),
    headers: expect.objectContaining({ 'X-CSRF-TOKEN': 'test-csrf-token' }),
  });
});

it('imports a new pipeline by posting its document directly', async () => {
  const document: PipelineDocument = { name: 'Imported', definition: { formatVersion: 1, steps: [] }, workspace: {}, environments: { default: {} } };
  const fetchMock = vi.fn().mockImplementation((url: string) => Promise.resolve(url === '/api/v1/auth/csrf'
    ? csrfResponse()
    : new Response(JSON.stringify({ id: 'new-id', revision: 1, document }), { status: 201 })));
  vi.stubGlobal('fetch', fetchMock);

  await expect(api.importPipeline(document)).resolves.toMatchObject({ id: 'new-id' });

  expect(fetchMock).toHaveBeenCalledWith('/api/v1/pipelines/import', expect.objectContaining({ method: 'POST', body: JSON.stringify(document) }));
});

it('requests a bounded execution-history page', async () => {
  const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({ runs: [], page: 2, hasMore: false, totalCount: 0 })));
  vi.stubGlobal('fetch', fetchMock);

  await expect(api.history(2)).resolves.toEqual({ runs: [], page: 2, hasMore: false, totalCount: 0 });
  expect(fetchMock).toHaveBeenCalledWith('/api/v1/runs?page=2&pageSize=25', expect.objectContaining({ method: 'GET' }));
});

it('sends an external PostgreSQL query for schema discovery', async () => {
  const fetchMock = vi.fn().mockImplementation((url: string) => Promise.resolve(url === '/api/v1/auth/csrf'
    ? csrfResponse()
    : new Response(JSON.stringify({ schema: [], sampleLimit: 0 }))));
  vi.stubGlobal('fetch', fetchMock);
  const postgres = { type: 'postgresInput', host: 'db.example', port: '5432', database: 'crm', username: 'reader',
    password: '${secret.PG_PASSWORD}', sslMode: 'Require', query: 'SELECT id FROM customers', schema: [] };

  await api.discover('', ',', true, 'postgres', undefined, undefined, postgres);

  expect(fetchMock).toHaveBeenCalledWith('/api/v1/schemas/discover', expect.objectContaining({
    method: 'POST', body: JSON.stringify({ path: '', delimiter: ',', hasHeader: true, format: 'postgres', postgres }),
  }));
  expect(fetchMock.mock.calls.find(([url]) => url === '/api/v1/schemas/discover')?.[1]).toMatchObject({
    headers: expect.objectContaining({ 'X-CSRF-TOKEN': 'test-csrf-token' }),
  });
});

it.each([
  ['SQL Server', 'sqlserver', 'sqlServer', {
    id: 'sqlserver', host: 'db.example', port: '1433', database: 'sales', username: 'reader',
    password: '${secret.PASSWORD}', query: 'SELECT id FROM customers', schema: [],
  }],
  ['SQLite', 'sqlite', 'sqlite', {
    id: 'sqlite', path: 'sales.db', query: 'SELECT id FROM customers', schema: [],
  }],
  ['Oracle', 'oracle', 'oracle', {
    id: 'oracle', host: 'oracle.example', port: '1521', serviceName: 'FREEPDB1', username: 'reader',
    password: '${secret.PASSWORD}', query: 'SELECT id FROM customers', schema: [],
  }],
  ['MongoDB', 'mongodb', 'mongo', {
    id: 'mongo', connectionUri: '${secret.MONGO_URI}', database: 'sales', collection: 'customers',
    query: '[]', schema: [],
  }],
] as const)('sends %s discovery credentials and query settings', async (_label, format, key, payload) => {
  const fetchMock = vi.fn().mockImplementation((url: string) => Promise.resolve(url === '/api/v1/auth/csrf'
    ? csrfResponse()
    : new Response(JSON.stringify({ schema: [], sampleLimit: 100 }))));
  vi.stubGlobal('fetch', fetchMock);
  const databases = { [key]: payload };

  await api.discover('', ',', true, format, undefined, undefined, undefined, 'pipeline-id', 'test', databases);

  const request = fetchMock.mock.calls.find(([url]) => url === '/api/v1/schemas/discover');
  expect(request?.[1]).toMatchObject({
    method: 'POST',
    body: JSON.stringify({ path: '', delimiter: ',', hasHeader: true, format, pipelineId: 'pipeline-id', environment: 'test', ...databases }),
  });
});

it('lists pipeline secret metadata without returning values', async () => {
  const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({ secrets: [{ name: 'DB_PASSWORD', configured: true, referencedBy: ['read-db'] }] })));
  vi.stubGlobal('fetch', fetchMock);

  await expect(api.pipelineSecrets('pipeline 1', 'test env')).resolves.toEqual({
    secrets: [{ name: 'DB_PASSWORD', configured: true, referencedBy: ['read-db'] }],
  });

  expect(fetchMock).toHaveBeenCalledWith('/api/v1/pipelines/pipeline%201/environments/test%20env/secrets', expect.objectContaining({ method: 'GET' }));
});

it('sends a secret value only in the request body', async () => {
  const value = 'sensitive-value-never-in-url';
  const fetchMock = vi.fn().mockImplementation((url: string) => Promise.resolve(url === '/api/v1/auth/csrf'
    ? csrfResponse()
    : new Response(JSON.stringify({ saved: true }))));
  vi.stubGlobal('fetch', fetchMock);

  await expect(api.setPipelineSecret('pipeline-1', 'production', 'DB_PASSWORD', value)).resolves.toEqual({ saved: true });

  const request = fetchMock.mock.calls.find(([url]) => url.endsWith('/secrets/DB_PASSWORD'));
  expect(request?.[0]).not.toContain(value);
  expect(request?.[1]).toMatchObject({ method: 'PUT', body: JSON.stringify({ value }) });
});

it('filters history by pipeline and deletes using the displayed revision', async () => {
  const fetchMock = vi.fn().mockImplementation(() => Promise.resolve(new Response('{}')));
  vi.stubGlobal('fetch', fetchMock);

  await api.history(1, 'pipeline-1');
  await api.deletePipeline('pipeline-1', 3);

  expect(fetchMock).toHaveBeenCalledWith('/api/v1/runs?page=1&pageSize=25&pipelineId=pipeline-1', expect.objectContaining({ method: 'GET' }));
  expect(fetchMock).toHaveBeenCalledWith('/api/v1/pipelines/pipeline-1?revision=3', expect.objectContaining({ method: 'DELETE' }));
});
