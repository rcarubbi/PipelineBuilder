import * as Blockly from 'blockly/core';
import '../blockly/workspace';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { api } from '../pipeline/api';
import { BlockProperties } from './BlockProperties';

vi.mock('../pipeline/api', () => ({ api: { inputFiles: vi.fn() } }));

beforeEach(() => {
  vi.mocked(api.inputFiles).mockResolvedValue([
    { id: 'input-1', name: 'customers.csv', pipelineId: null, size: 2048, createdAt: '2026-11-30T10:00:00Z', runId: null },
  ]);
});

afterEach(() => vi.clearAllMocks());

it('reloads uploaded inputs when the selected block changes', async () => {
  const workspace = new Blockly.Workspace();
  try {
    const csvProvider = () => {
      const read = workspace.newBlock('pipeline_read');
      const provider = workspace.newBlock('provider_csv');
      read.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
      return provider;
    };
    const firstBlock = csvProvider();
    const secondBlock = csvProvider();
    const props = { inputSchema: [], onChange: vi.fn(), onDiscover: vi.fn() };
    const { rerender } = render(<BlockProperties {...props} block={firstBlock} />);

    expect(await screen.findByRole('option', { name: /customers\.csv/ })).toBeInTheDocument();
    expect(api.inputFiles).toHaveBeenCalledOnce();

    rerender(<BlockProperties key={secondBlock.id} {...props} block={secondBlock} />);

    expect(await screen.findByRole('option', { name: /customers\.csv/ })).toBeInTheDocument();
    expect(api.inputFiles).toHaveBeenCalledTimes(2);
  } finally {
    workspace.dispose();
  }
});

it('shows the server input path watched by a file trigger', () => {
  const workspace = new Blockly.Workspace();
  try {
    const block = workspace.newBlock('trigger_file');
    block.setFieldValue('incoming/test.txt', 'PATH');

    render(<BlockProperties block={block} inputSchema={[]} onChange={vi.fn()} onDiscover={vi.fn()} />);

    expect(screen.getByLabelText('File to monitor')).toHaveValue('incoming/test.txt');
    expect(screen.getByText(/Uploaded files are available under/)).toBeInTheDocument();
    expect(screen.getByText(/polls every 2 seconds/)).toBeInTheDocument();
  } finally {
    workspace.dispose();
  }
});

it('selects a discovered nested API data path and refreshes its schema sample', async () => {
  const workspace = new Blockly.Workspace();
  try {
    const block = workspace.newBlock('provider_api');
    block.data = JSON.stringify({
      schema: [{ name: 'id', type: 'int64', nullable: false }],
      api: { dataPath: '', dataPaths: ['payload.items', 'result.rows'] },
    });
    const discover = vi.fn();
    const onChange = vi.fn();
    const { rerender } = render(<BlockProperties block={block} inputSchema={[]} onChange={onChange} onDiscover={discover} />);
    const user = userEvent.setup();

    await user.selectOptions(screen.getByLabelText('Discovered response paths'), 'payload.items');
    const methodMode = screen.getByRole('group', { name: 'Method mode' });
    expect(methodMode.closest('.variable-field')).toHaveAttribute('data-mode', 'value');
    await user.click(within(methodMode).getByRole('button', { name: 'Variable' }));
    rerender(<BlockProperties block={block} inputSchema={[]} onChange={onChange} onDiscover={discover} />);
    expect(methodMode.closest('.variable-field')).toHaveAttribute('data-mode', 'variable');
    fireEvent.change(screen.getByLabelText('Method variable'), { target: { value: '${var.API_METHOD}' } });
    await user.click(within(screen.getByRole('group', { name: 'Link rel=next header mode' })).getByRole('button', { name: 'Variable' }));
    rerender(<BlockProperties block={block} inputSchema={[]} onChange={onChange} onDiscover={discover} />);
    fireEvent.change(screen.getByLabelText('Link rel=next header variable'), { target: { value: '${env.LINK_HEADER}' } });

    expect(JSON.parse(block.data!).api).toMatchObject({
      dataPath: 'payload.items',
      methodVariable: '${var.API_METHOD}',
      useLinkHeaderVariable: '${env.LINK_HEADER}',
    });
    expect(discover).toHaveBeenCalledOnce();
  } finally {
    workspace.dispose();
  }
});

it('configures PostgreSQL connection fields and SQL through variable modes', async () => {
  const workspace = new Blockly.Workspace();
  try {
    const block = workspace.newBlock('provider_postgres');
    block.data = JSON.stringify({ schema: [], postgres: { host: 'localhost', port: '5432', sslMode: 'Prefer' } });
    const discover = vi.fn();
    const onChange = vi.fn();
    const { rerender } = render(<BlockProperties block={block} inputSchema={[]} onChange={onChange} onDiscover={discover} />);
    const user = userEvent.setup();

    await user.click(within(screen.getByRole('group', { name: 'Host mode' })).getByRole('button', { name: 'Variable' }));
    rerender(<BlockProperties block={block} inputSchema={[]} onChange={onChange} onDiscover={discover} />);
    fireEvent.change(screen.getByLabelText('Host variable'), { target: { value: '${env.PG_HOST}' } });
    fireEvent.change(screen.getByLabelText('Database'), { target: { value: 'customers' } });
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'reader' } });
    fireEvent.change(screen.getByLabelText('SQL query'), { target: { value: 'SELECT id FROM customers' } });
    await user.click(screen.getByRole('button', { name: 'Run query and discover PostgreSQL schema' }));

    expect(JSON.parse(block.data!)).toMatchObject({ postgres: {
      hostVariable: '${env.PG_HOST}', database: 'customers', username: 'reader', query: 'SELECT id FROM customers',
    } });
    expect(discover).toHaveBeenCalledOnce();
  } finally { workspace.dispose(); }
});

it('shows PostgreSQL write properties instead of read query discovery settings', () => {
  const workspace = new Blockly.Workspace();
  try {
    const write = workspace.newBlock('pipeline_write');
    const provider = workspace.newBlock('provider_postgres');
    provider.data = JSON.stringify({ postgres: { targetSchema: 'public', targetTable: 'customers' } });
    write.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);

    render(<BlockProperties block={provider} inputSchema={[
      { name: 'id', type: 'int64', nullable: false }, { name: 'name', type: 'string', nullable: false },
    ]} onChange={vi.fn()} onDiscover={vi.fn()} />);

    expect(screen.getByLabelText('Target schema')).toHaveValue('public');
    expect(screen.getByLabelText('Target table')).toHaveValue('customers');
    expect(screen.getByLabelText('PostgreSQL write mode')).toHaveValue('Insert');
    expect(screen.getByLabelText('PostgreSQL destination')).toHaveValue('Direct');
    expect(screen.queryByLabelText('SQL query')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Run query and discover PostgreSQL schema' })).not.toBeInTheDocument();
  } finally { workspace.dispose(); }
});

it('uses the Group by checkbox layout for PostgreSQL conflict columns', () => {
  const workspace = new Blockly.Workspace();
  try {
    const write = workspace.newBlock('pipeline_write');
    const provider = workspace.newBlock('provider_postgres');
    provider.data = JSON.stringify({ postgres: { targetSchema: 'public', targetTable: 'customers', writeMode: 'Upsert', conflictColumns: ['id'] } });
    write.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);

    render(<BlockProperties block={provider} inputSchema={[
      { name: 'id', type: 'int64', nullable: false }, { name: 'name', type: 'string', nullable: true },
    ]} onChange={vi.fn()} onDiscover={vi.fn()} />);

    expect(screen.getByLabelText('Upsert conflict column id').closest('label')).toHaveClass('group-by-option');
    expect(screen.getByLabelText('Upsert conflict column name').closest('label')).toHaveClass('group-by-option');
    expect(screen.getByLabelText('Upsert conflict column name')).toBeDisabled();
  } finally { workspace.dispose(); }
});

it('shows API write method and batch settings when the Write action is selected', () => {
  const workspace = new Blockly.Workspace();
  try {
    const write = workspace.newBlock('pipeline_write');
    const provider = workspace.newBlock('provider_api');
    provider.data = JSON.stringify({ api: { url: 'https://example.test/items', writeMethod: 'PUT', batchSize: 3 } });
    write.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);

    render(<BlockProperties block={write} inputSchema={[{ name: 'id', type: 'int64', nullable: false }]}
      onChange={vi.fn()} onDiscover={vi.fn()} />);

    expect(screen.getByLabelText('API write method')).toHaveValue('PUT');
    expect(screen.getByLabelText('API batch size')).toHaveValue(3);
    expect(screen.queryByLabelText('Response format')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Rows path')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Fetch sample and discover schema' })).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('API batch size'), { target: { value: '0' } });
    expect(JSON.parse(provider.data!).api.batchSize).toBe(0);
  } finally { workspace.dispose(); }
});

it('shows PostgreSQL destination properties when the Write action itself is selected', () => {
  const workspace = new Blockly.Workspace();
  try {
    const write = workspace.newBlock('pipeline_write');
    const provider = workspace.newBlock('provider_postgres');
    provider.data = JSON.stringify({ postgres: { targetSchema: 'public', targetTable: 'customers' } });
    write.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);

    render(<BlockProperties block={write} inputSchema={[
      { name: 'id', type: 'int64', nullable: false }, { name: 'name', type: 'string', nullable: false },
    ]} onChange={vi.fn()} onDiscover={vi.fn()} />);

    expect(screen.getByLabelText('Target schema')).toHaveValue('public');
    expect(screen.getByLabelText('Target table')).toHaveValue('customers');
    expect(screen.queryByLabelText('SQL query')).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Target table'), { target: { value: 'customers_out' } });
    expect(JSON.parse(provider.data!).postgres.targetTable).toBe('customers_out');
  } finally { workspace.dispose(); }
});

it('authors SQL Server query settings and uses the schema discovery action', async () => {
  const workspace = new Blockly.Workspace();
  try {
    const read = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock('provider_sqlserver');
    provider.data = JSON.stringify({ schema: [], sqlserver: { host: 'db.example', port: '1433' } });
    read.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
    const discover = vi.fn();
    render(<BlockProperties block={provider} inputSchema={[]} onChange={vi.fn()} onDiscover={discover} />);
    fireEvent.change(screen.getByLabelText('Database'), { target: { value: 'sales' } });
    fireEvent.change(screen.getByLabelText('Password secret reference'), { target: { value: '${secret.DB_PASSWORD}' } });
    fireEvent.change(screen.getByLabelText('SQL query'), { target: { value: 'SELECT id FROM customers' } });
    await userEvent.setup().click(screen.getByRole('button', { name: 'Run query and discover SQL Server schema' }));

    expect(JSON.parse(provider.data!)).toMatchObject({ sqlserver: {
      database: 'sales', password: '${secret.DB_PASSWORD}', query: 'SELECT id FROM customers',
    } });
    expect(discover).toHaveBeenCalledOnce();
    expect(screen.getByText('Use a database account with read-only permissions. TLS certificate validation is required.')).toBeInTheDocument();
  } finally { workspace.dispose(); }
});

it('authors SQLite paths relative to the configured database root', async () => {
  const workspace = new Blockly.Workspace();
  try {
    const read = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock('provider_sqlite');
    provider.data = JSON.stringify({ schema: [], sqlite: { path: 'sales.db', query: 'SELECT id FROM customers' } });
    read.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
    const discover = vi.fn();
    render(<BlockProperties block={provider} inputSchema={[]} onChange={vi.fn()} onDiscover={discover} />);

    expect(screen.getByLabelText('Database path')).toHaveValue('sales.db');
    expect(screen.getByText('Use a path relative to the configured Files.DatabaseRoot. Database must already exist.')).toBeInTheDocument();
    await userEvent.setup().click(screen.getByRole('button', { name: 'Run query and discover SQLite schema' }));

    expect(discover).toHaveBeenCalledOnce();
    expect(JSON.parse(provider.data!)).toMatchObject({ sqlite: { path: 'sales.db' } });
  } finally { workspace.dispose(); }
});

it('authors Oracle service connection and displays mandatory verified TCPS', () => {
  const workspace = new Blockly.Workspace();
  try {
    const read = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock('provider_oracle');
    provider.data = JSON.stringify({ schema: [], oracle: { host: 'oracle.example', port: '1521', serviceName: 'FREEPDB1' } });
    read.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
    render(<BlockProperties block={provider} inputSchema={[]} onChange={vi.fn()} onDiscover={vi.fn()} />);

    expect(screen.getByLabelText('Service name')).toHaveValue('FREEPDB1');
    expect(screen.getByText('Oracle connections use verified TCPS.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Run query and discover Oracle schema' })).toBeInTheDocument();
  } finally { workspace.dispose(); }
});

it('authors MongoDB aggregation discovery and secret-backed URI', async () => {
  const workspace = new Blockly.Workspace();
  try {
    const read = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock('provider_mongodb');
    provider.data = JSON.stringify({ schema: [], mongodb: {
      connectionUri: '${secret.MONGO_URI}', database: 'sales', collection: 'customers', query: '[]',
    } });
    read.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
    const discover = vi.fn();
    render(<BlockProperties block={provider} inputSchema={[]} onChange={vi.fn()} onDiscover={discover} />);
    fireEvent.change(screen.getByLabelText('Aggregation pipeline (JSON)'), { target: { value: '[{"$match":{"active":true}}]' } });
    await userEvent.setup().click(screen.getByRole('button', { name: 'Run query and discover MongoDB schema' }));

    expect(JSON.parse(provider.data!)).toMatchObject({ mongodb: {
      connectionUri: '${secret.MONGO_URI}', query: '[{"$match":{"active":true}}]',
    } });
    expect(screen.getByText('Nested objects and arrays become JSON text columns. URI credentials must be stored as a pipeline secret.')).toBeInTheDocument();
    expect(discover).toHaveBeenCalledOnce();
  } finally { workspace.dispose(); }
});

it('authors RabbitMQ connection, queue, ack policy, timeout, and message schema', () => {
  const workspace = new Blockly.Workspace();
  try {
    const read = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock('provider_rabbitmq');
    read.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
    provider.data = JSON.stringify({ schema: [{ name: 'id', type: 'int64', nullable: false }], rabbitmq: {
      host: '', hostVariable: '${env.RABBIT_HOST}', port: '5672', username: 'pipeline',
      password: '', passwordVariable: '${secret.RABBIT_PASSWORD}', virtualHost: '/', queue: 'orders', idleTimeoutMilliseconds: 5000,
      acknowledgmentMode: 'AfterDownstreamCommit', invalidMessageBehavior: 'Fail',
    } });

    render(<BlockProperties block={provider} inputSchema={[]} onChange={vi.fn()} onDiscover={vi.fn()} />);

    expect(screen.getByLabelText('Host variable')).toHaveValue('${env.RABBIT_HOST}');
    expect(screen.getByLabelText('Password secret reference variable')).toHaveValue('${secret.RABBIT_PASSWORD}');
    expect(screen.getByLabelText('Virtual host')).toHaveValue('/');
    expect(screen.getByLabelText('Existing queue')).toHaveValue('orders');
    expect(screen.getByLabelText('RabbitMQ idle timeout')).toHaveValue(5000);
    expect(screen.getByLabelText('RabbitMQ acknowledgment mode')).toHaveValue('AfterDownstreamCommit');
    expect(screen.getByLabelText('RabbitMQ invalid message behavior')).toHaveValue('Fail');
    expect(screen.getByLabelText('Use TLS')).not.toBeChecked();
  } finally { workspace.dispose(); }
});

it('authors Kafka connection and consumer settings', () => {
  const workspace = new Blockly.Workspace();
  try {
    const read = workspace.newBlock('pipeline_read');
    const provider = workspace.newBlock('provider_kafka');
    read.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
    provider.data = JSON.stringify({ kafka: { bootstrapServers: 'broker:9092', topic: 'orders', groupId: 'workers',
      securityProtocol: 'SaslSsl', passwordVariable: '${secret.KAFKA_PASSWORD}' } });
    render(<BlockProperties block={provider} inputSchema={[]} onChange={vi.fn()} onDiscover={vi.fn()} />);
    expect(screen.getByLabelText('Bootstrap servers')).toHaveValue('broker:9092');
    expect(screen.getByLabelText('Consumer group')).toHaveValue('workers');
    expect(screen.getByLabelText('Password secret reference variable')).toHaveValue('${secret.KAFKA_PASSWORD}');
    fireEvent.change(screen.getByLabelText('Kafka initial offset'), { target: { value: 'Earliest' } });
    expect(JSON.parse(provider.data!).kafka.initialOffset).toBe('Earliest');
  } finally { workspace.dispose(); }
});

it.each(['trigger_reactiveStart', 'trigger_reactiveStop'])('shows Kafka control settings without message schema for %s', type => {
  const workspace = new Blockly.Workspace();
  try {
    const trigger = workspace.newBlock(type);
    const provider = workspace.newBlock('provider_kafka');
    trigger.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
    render(<BlockProperties block={provider} inputSchema={[]} onChange={vi.fn()} onDiscover={vi.fn()} />);
    expect(screen.getByLabelText('Topic')).toBeInTheDocument();
    expect(screen.queryByLabelText('Kafka idle timeout')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Key column')).not.toBeInTheDocument();
    if (type === 'trigger_reactiveStart') {
      expect(screen.getByLabelText('Consumer group (optional)')).toBeInTheDocument();
      expect(screen.getByLabelText('Kafka initial offset')).toBeInTheDocument();
    } else {
      expect(screen.queryByLabelText('Consumer group (optional)')).not.toBeInTheDocument();
      expect(screen.getByText(/unique group per run/)).toBeInTheDocument();
    }
  } finally { workspace.dispose(); }
});

it('updates right-side output nullability when switching join types', async () => {
  const workspace = new Blockly.Workspace();
  try {
    const block = workspace.newBlock('pipeline_join');
    block.data = JSON.stringify({
      keys: [{ leftColumn: 'account', rightColumn: 'account_id' }],
      joinColumns: [{ source: 'region', target: { name: 'region', type: 'string', nullable: true } }],
      joinType: 'Left',
    });
    const provider = workspace.newBlock('provider_csv', 'join-provider');
    provider.data = JSON.stringify({ schema: [{ name: 'region', type: 'string', nullable: false }] });
    block.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
    const { rerender } = render(<BlockProperties block={block} inputSchema={[{ name: 'account', type: 'int64', nullable: false }]}
      onChange={vi.fn()} onDiscover={vi.fn()} />);

    fireEvent.change(screen.getByLabelText('Join type'), { target: { value: 'Inner' } });
    rerender(<BlockProperties block={block} inputSchema={[{ name: 'account', type: 'int64', nullable: false }]}
      onChange={vi.fn()} onDiscover={vi.fn()} />);

    expect(JSON.parse(block.data!)).toMatchObject({
      joinType: 'Inner', joinColumns: [{ target: { nullable: false } }],
    });
  } finally { workspace.dispose(); }
});
