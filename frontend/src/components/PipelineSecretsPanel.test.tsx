import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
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

it('keeps a pending save scoped to its original environment', async () => {
  let finish!: (value: { saved: boolean }) => void;
  vi.mocked(api.setPipelineSecret).mockReturnValue(new Promise(resolve => { finish = resolve; }));
  const { rerender } = render(<PipelineSecretsPanel pipelineId="pipeline-1" environment="production" revision={2} />);
  await screen.findByText('DB_PASSWORD');
  fireEvent.change(screen.getByLabelText(/Secret name/), { target: { value: 'TOKEN' } });
  fireEvent.change(screen.getByLabelText('Secret value'), { target: { value: 'value' } });
  fireEvent.click(screen.getByRole('button', { name: 'Save secret' }));
  rerender(<PipelineSecretsPanel pipelineId="pipeline-1" environment="development" revision={2} />);
  await screen.findByText('DB_PASSWORD');
  fireEvent.change(screen.getByLabelText('Secret value'), { target: { value: 'new value' } });
  await act(async () => finish({ saved: true }));
  expect(api.setPipelineSecret).toHaveBeenCalledWith('pipeline-1', 'production', 'TOKEN', 'value');
  expect(screen.getByLabelText('Secret value')).toHaveValue('new value');
  expect(screen.queryByText(/Saved TOKEN/)).not.toBeInTheDocument();
});

it('closes a pending delete confirmation when the pipeline changes', async () => {
  vi.mocked(api.pipelineSecrets).mockResolvedValue({ secrets: [
    { name: 'TOKEN', configured: true, referencedBy: [] },
  ] });
  const { rerender } = render(<PipelineSecretsPanel pipelineId="pipeline-1" environment="production" revision={2} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Delete' }));
  expect(screen.getByRole('dialog')).toBeInTheDocument();
  rerender(<PipelineSecretsPanel pipelineId="pipeline-2" environment="production" revision={2} />);
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(api.deletePipelineSecret).not.toHaveBeenCalled();
});

it('ignores a pending delete failure after switching environments', async () => {
  let fail!: (reason: Error) => void;
  vi.mocked(api.pipelineSecrets).mockResolvedValue({ secrets: [
    { name: 'TOKEN', configured: true, referencedBy: [] },
  ] });
  vi.mocked(api.deletePipelineSecret).mockReturnValue(new Promise((_, reject) => { fail = reject; }));
  const { rerender } = render(<PipelineSecretsPanel pipelineId="pipeline-1" environment="production" revision={2} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Delete' }));
  fireEvent.click(screen.getByRole('button', { name: 'Delete secret' }));
  rerender(<PipelineSecretsPanel pipelineId="pipeline-1" environment="development" revision={2} />);
  await screen.findByText('TOKEN');
  await act(async () => fail(new Error('old delete failed')));
  expect(api.deletePipelineSecret).toHaveBeenCalledWith('pipeline-1', 'production', 'TOKEN');
  expect(screen.queryByText('old delete failed')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Delete' })).toBeEnabled();
});
