import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { PipelineSecretsPanel } from './PipelineSecretsPanel';
import { api } from '../pipeline/api';

vi.mock('../pipeline/api', () => ({ api: {
  pipelineSecrets: vi.fn(), setPipelineSecret: vi.fn(), deletePipelineSecret: vi.fn(),
} }));

beforeEach(() => {
  vi.mocked(api.pipelineSecrets).mockReset().mockResolvedValue({ secrets: [
    { name: 'DB_PASSWORD', configured: true, referencedBy: ['read-db'] },
  ] });
  vi.mocked(api.setPipelineSecret).mockReset().mockResolvedValue({ saved: true });
  vi.mocked(api.deletePipelineSecret).mockReset().mockResolvedValue({ deleted: true });
});

it('shows secret names and usage without revealing saved values', async () => {
  render(<PipelineSecretsPanel pipelineId="pipeline-1" environment="production" revision={2} />);

  expect(await screen.findByText('DB_PASSWORD')).toBeInTheDocument();
  expect(screen.getByText(/Used by read-db/)).toBeInTheDocument();
  expect(screen.getByText('Configured')).toBeInTheDocument();
  expect(screen.queryByDisplayValue(/password/i)).not.toBeInTheDocument();
  expect(api.pipelineSecrets).toHaveBeenCalledWith('pipeline-1', 'production');
});

it('saves a replacement as a password field then clears the value', async () => {
  render(<PipelineSecretsPanel pipelineId="pipeline-1" environment="production" revision={2} />);
  await screen.findByText('DB_PASSWORD');

  fireEvent.change(screen.getByLabelText(/Secret name/), { target: { value: 'API_TOKEN' } });
  const value = screen.getByLabelText('Secret value');
  fireEvent.change(value, { target: { value: 'sensitive-value' } });
  expect(value).toHaveAttribute('type', 'password');
  fireEvent.click(screen.getByRole('button', { name: 'Save secret' }));

  expect(api.setPipelineSecret).toHaveBeenCalledWith('pipeline-1', 'production', 'API_TOKEN', 'sensitive-value');
  await waitFor(() => expect(value).toHaveValue(''));
  expect(screen.queryByText('sensitive-value')).not.toBeInTheDocument();
});

it('does not allow deleting a referenced secret', async () => {
  render(<PipelineSecretsPanel pipelineId="pipeline-1" environment="production" revision={2} />);

  const deleteButton = await screen.findByRole('button', { name: 'Delete' });
  expect(deleteButton).toBeDisabled();
  expect(deleteButton).toHaveAttribute('title', 'Remove references before deleting this secret.');
  expect(api.deletePipelineSecret).not.toHaveBeenCalled();
});

it('requires a saved pipeline before adding secrets', () => {
  render(<PipelineSecretsPanel pipelineId="pipeline-1" environment="development" revision={0} />);

  expect(screen.getByText('Save this pipeline before managing its secrets.')).toBeInTheDocument();
  expect(api.pipelineSecrets).not.toHaveBeenCalled();
  expect(screen.queryByRole('button', { name: 'Save secret' })).not.toBeInTheDocument();
});
