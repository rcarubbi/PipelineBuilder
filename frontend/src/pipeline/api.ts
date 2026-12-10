import type { Analysis, Column, Definition, PipelineDocument, PipelineList, PipelineSecret, Run, RunHistory, SavedPipeline, Schedule } from './types';

let csrfToken: string | undefined;

async function request<T>(path: string, method = 'GET', body?: unknown): Promise<T> {
  const mutating = !['GET', 'HEAD', 'OPTIONS'].includes(method);
  if (mutating && !csrfToken) {
    const response = await fetch('/api/v1/auth/csrf');
    if (!response.ok) throw new Error('Could not initialize request security. Reload the page and try again.');
    csrfToken = (await response.json() as { requestToken: string }).requestToken;
  }
  let response: Response;
  try {
    response = await fetch(`/api/v1/${path}`, {
      method,
      headers: {
        ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
        ...(mutating && csrfToken ? { 'X-CSRF-TOKEN': csrfToken } : {}),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    throw new Error('Cannot reach the server. Check that it is running and try again.');
  }
  if (response.status === 204) {
    if (path === 'auth/login' || path === 'auth/logout') csrfToken = undefined;
    return undefined as T;
  }
  let result: unknown;
  try { result = await response.json(); }
  catch {
    const message = response.ok ? 'The server returned an unreadable response.' : `The server could not complete this request (${response.status}).`;
    throw new Error(`${message} Try again.`);
  }
  if (!response.ok) {
    const details = result && typeof result === 'object'
      ? result as { errors?: unknown; title?: string; detail?: string }
      : {};
    const messages = Array.isArray(details.errors)
      ? details.errors.map((e: { message?: string }) => e.message).filter(Boolean).join('\n')
      : details.errors && typeof details.errors === 'object'
        ? Object.values(details.errors).flatMap(value => Array.isArray(value) ? value : [value]).filter(item => typeof item === 'string').join('\n')
        : '';
    throw new Error(messages || details.detail || details.title || `Request failed (${response.status}).`);
  }
  if (path === 'auth/login' || path === 'auth/logout') csrfToken = undefined;
  return result as T;
}

export const api = {
  session: () => request<{ authenticated: boolean; email: string | null; roles: string[] }>('auth/session'),
  login: (email: string, password: string) => request<{ authenticated: true; email: string; roles: string[] }>('auth/login', 'POST', { email, password }),
  logout: () => request<{ loggedOut: boolean }>('auth/logout', 'POST'),
  changePassword: (currentPassword: string, newPassword: string) =>
    request<{ changed: boolean }>('auth/password', 'POST', { currentPassword, newPassword }),
  requestPasswordReset: (email: string) =>
    request<{ message: string }>('auth/password-reset', 'POST', { email }),
  resetPassword: (email: string, token: string, newPassword: string) =>
    request<{ reset: boolean }>('auth/password-reset/confirm', 'POST', { email, token, newPassword }),
  confirmEmail: (email: string, token: string) =>
    request<{ confirmed: boolean }>('auth/email/confirm', 'POST', { email, token }),
  users: () => request<{ users: { id: string; email: string; roles: string[]; lockoutEnd: string | null; emailConfirmed: boolean }[] }>('auth/users'),
  createUser: (email: string, password: string, role: string) =>
    request<{ id: string; email: string; roles: string[]; lockoutEnd: string | null; emailConfirmed: boolean; activationEmailQueued: boolean }>('auth/users', 'POST', { email, password, role }),
  deleteUser: (id: string) => request<{ deleted: boolean }>(`auth/users/${encodeURIComponent(id)}`, 'DELETE'),
  auditLog: (count = 100) => request<{ events: { id: string; occurredAt: string; actor: string; action: string; target: string; requestUrl: string; statusCode: number }[] }>(`audit?count=${count}`),
  pipelines: (page: number) => request<PipelineList>(`pipelines?page=${page}`),
  deletePipeline: (id: string, revision: number) => request<{ deleted: boolean }>(`pipelines/${encodeURIComponent(id)}?revision=${revision}`, 'DELETE'),
  save: (id: string, expectedRevision: number, document: PipelineDocument) => request<SavedPipeline>(`pipelines/${id}`, 'PUT', { expectedRevision, document }),
  load: (id: string) => request<SavedPipeline>(`pipelines/${encodeURIComponent(id)}`),
  pipelineSecrets: (pipelineId: string, environment: string) =>
    request<{ secrets: PipelineSecret[] }>(`pipelines/${encodeURIComponent(pipelineId)}/environments/${encodeURIComponent(environment)}/secrets`),
  setPipelineSecret: (pipelineId: string, environment: string, name: string, value: string) =>
    request<{ saved: boolean }>(`pipelines/${encodeURIComponent(pipelineId)}/environments/${encodeURIComponent(environment)}/secrets/${encodeURIComponent(name)}`, 'PUT', { value }),
  deletePipelineSecret: (pipelineId: string, environment: string, name: string) =>
    request<{ deleted: boolean }>(`pipelines/${encodeURIComponent(pipelineId)}/environments/${encodeURIComponent(environment)}/secrets/${encodeURIComponent(name)}`, 'DELETE'),
  importPipeline: (document: PipelineDocument) => request<SavedPipeline>('pipelines/import', 'POST', document),
  validate: (definition: Definition) => request<Analysis>('pipelines/validate', 'POST', definition),
  validateEnvironment: (document: PipelineDocument, environment: string) =>
    request<{ valid: boolean }>('pipelines/validate-environment', 'POST', { document, environment }),
  discover: (path: string, delimiter: string, hasHeader: boolean, format = 'csv', sheet?: string, api?: Record<string, unknown>,
    postgres?: Record<string, unknown>, pipelineId?: string, environment?: string,
    databases?: { sqlServer?: Record<string, unknown>; sqlite?: Record<string, unknown>; oracle?: Record<string, unknown>; mongo?: Record<string, unknown> }) =>
    request<{ schema: Column[]; sampleLimit: number; dataPaths?: string[] }>('schemas/discover', 'POST',
      { path, delimiter, hasHeader, format, sheet, api, postgres, pipelineId, environment, ...databases }),
  run: (pipelineId: string, revision: number, environment: string) => request<Run>('runs', 'POST', { pipelineId, revision, environment }),
  getRun: (id: string) => request<Run>(`runs/${id}`),
  workerSettings: () => request<{ regularCapacity: number; longRunningCapacity: number }>('runs/settings'),
  providerPluginFrontends: () => request<{ moduleId: string; kindId: string }[]>('provider-plugins/frontend'),
  updateWorkerSettings: (settings: { regularCapacity: number; longRunningCapacity: number }) =>
    request<{ regularCapacity: number; longRunningCapacity: number }>('runs/settings', 'PUT', settings),
  history: (page: number, pipelineId?: string, pageSize = 25) => request<RunHistory>(`runs?page=${page}&pageSize=${pageSize}${pipelineId ? `&pipelineId=${encodeURIComponent(pipelineId)}` : ''}`),
  inputFiles: () => request<{ id: string; name: string; pipelineId: string | null; size: number; createdAt: string; runId: string | null }[]>('files/inputs'),
  outputFiles: () => request<{ runId: string; pipelineId: string; pipelineName: string; createdAt: string; fileName: string; size: number }[]>('files/outputs'),
  async uploadInput(file: File, pipelineId: string | null) {
    if (!csrfToken) {
      const response = await fetch('/api/v1/auth/csrf');
      if (!response.ok) throw new Error('Could not initialize request security. Reload the page and try again.');
      csrfToken = (await response.json() as { requestToken: string }).requestToken;
    }
    const body = new FormData();
    body.set('file', file);
    body.set('folder', pipelineId ?? 'shared');
    const response = await fetch('/api/v1/files/inputs', { method: 'POST', body, headers: { 'X-CSRF-TOKEN': csrfToken } });
    const result = await response.json().catch(() => ({})) as { title?: string; detail?: string; errors?: unknown };
    const validation = result.errors && typeof result.errors === 'object'
      ? Object.values(result.errors).flatMap(value => Array.isArray(value) ? value : [value]).filter(item => typeof item === 'string').join('\n')
      : '';
    if (!response.ok) throw new Error(validation || result.detail || result.title || `Upload failed (${response.status}).`);
    return result;
  },
  deleteInput: (id: string) => request<void>(`files/inputs/${encodeURIComponent(id)}`, 'DELETE'),
  cancel: (id: string) => request<{ cancellationRequested: boolean }>(`runs/${id}/cancel`, 'POST'),
  stop: (id: string) => request<{ stopRequested: boolean }>(`runs/${id}/stop`, 'POST'),
  retryRun: (id: string) => request<Run>(`runs/${id}/retry`, 'POST'),
  schedules: () => request<{ schedules: Schedule[] }>('schedules'),
  saveSchedule: (id: string, expectedRevision: number, schedule: { alias: string; cronExpression: string; isEnabled: boolean }) =>
    request<Schedule>(`schedules/${encodeURIComponent(id)}`, 'PUT', { expectedRevision, ...schedule }),
  deleteSchedule: (id: string, revision: number) => request<{ deleted: boolean }>(`schedules/${encodeURIComponent(id)}?revision=${revision}`, 'DELETE'),
  previewSchedule: (cronExpression: string) => request<{ nextRuns: string[] }>('schedules/preview', 'POST', { cronExpression }),
};
