import { render, screen } from '@testing-library/react';
import { api } from '../pipeline/api';
import { AuditLogPage } from './AuditLogPage';

vi.mock('../pipeline/api', () => ({ api: { auditLog: vi.fn() } }));

it('explains each operation and keeps its request URL and status code visible', async () => {
  vi.mocked(api.auditLog).mockResolvedValue({ events: [{
    id: 'event-1', occurredAt: '2026-11-29T10:00:00Z', actor: 'admin@example.test',
    action: 'DELETE /api/v{version}/auth/users/{id}', target: 'id=user-1',
    requestUrl: '/api/v1/auth/users/user-1?source=admin', statusCode: 204,
  }] });

  render(<AuditLogPage />);

  expect(await screen.findByText('Deleted auth › users › id')).toBeInTheDocument();
  expect(screen.getByText('/api/v1/auth/users/user-1?source=admin')).toBeInTheDocument();
  expect(screen.getByText('204')).toBeInTheDocument();
});
