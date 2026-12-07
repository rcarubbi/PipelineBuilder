import type { Definition } from './types';
import { upgradeDefinition } from './upgrade';

export type TemplateCategory = 'Files' | 'Databases' | 'APIs' | 'Messaging';
export interface PipelineTemplate {
  id: string;
  name: string;
  description: string;
  source: string;
  category: TemplateCategory;
  definition: Definition;
}

const amount = { name: 'order_total', type: 'decimal' as const, nullable: false, precision: 12, scale: 2 };

const legacyPipelineTemplates: PipelineTemplate[] = [
  {
    id: 'postgres-region-sales',
    name: 'PostgreSQL sales by region',
    description: 'Read demo orders from the separate Compose database, then count orders and sum sales by region.',
    source: 'PostgreSQL', category: 'Databases',
    definition: { formatVersion: 1, steps: [
      { type: 'postgresInput', id: 'demo-postgres', host: 'demo-postgres', port: '5432', database: 'sales_demo',
        username: 'pipeline_reader', password: '${secret.DEMO_POSTGRES_PASSWORD}', sslMode: 'Disable',
        query: 'SELECT order_id, region, order_total FROM demo_orders ORDER BY order_id',
        schema: [
          { name: 'order_id', type: 'int64', nullable: false },
          { name: 'region', type: 'string', nullable: false },
          amount,
        ] },
      { type: 'groupAggregate', id: 'sales-by-region', groupBy: ['region'], maxGroups: 10000, aggregations: [
        { operation: 'Count', target: { name: 'order_count', type: 'int64', nullable: false } },
        { operation: 'Sum', source: 'order_total', target: { ...amount, name: 'sales_total' } },
      ] },
      { type: 'csvOutput', id: 'sales-csv', path: 'postgres_sales_by_region.csv', delimiter: ',', hasHeader: true },
    ] },
  },
  {
    id: 'postgres-order-territories',
    name: 'PostgreSQL orders with territory names',
    description: 'Read demo orders and enrich each row from a unique-key reference CSV.',
    source: 'PostgreSQL + Lookup', category: 'Databases',
    definition: { formatVersion: 1, steps: [
      { type: 'postgresInput', id: 'demo-postgres', host: 'demo-postgres', port: '5432', database: 'sales_demo',
        username: 'pipeline_reader', password: '${secret.DEMO_POSTGRES_PASSWORD}', sslMode: 'Disable',
        query: 'SELECT order_id, region, order_total FROM demo_orders ORDER BY order_id',
        schema: [
          { name: 'order_id', type: 'int64', nullable: false },
          { name: 'region', type: 'string', nullable: false },
          amount,
        ] },
      { type: 'lookup', id: 'region-lookup', path: 'regions.csv', schema: [
        { name: 'region', type: 'string', nullable: false },
        { name: 'territory_name', type: 'string', nullable: false },
      ], key: 'region', lookupKey: 'region', columns: [
        { source: 'territory_name', target: { name: 'territory_name', type: 'string', nullable: true } },
      ], onMissing: 'Fail', delimiter: ',' },
      { type: 'csvOutput', id: 'orders-csv', path: 'postgres_orders_with_territories.csv', delimiter: ',', hasHeader: true },
    ] },
  },
  {
    id: 'excel-inventory',
    name: 'Excel inventory by warehouse',
    description: 'Read the sample workbook and total stock by warehouse.',
    source: 'Excel', category: 'Files',
    definition: { formatVersion: 1, steps: [
      { type: 'excelInput', id: 'inventory-xlsx', path: 'inventory.xlsx', sheet: 'Inventory', hasHeader: true, schema: [
        { name: 'warehouse', type: 'string', nullable: false },
        { name: 'sku', type: 'string', nullable: false },
        { name: 'quantity', type: 'int64', nullable: false },
        { name: 'unit_cost', type: 'decimal', nullable: false, precision: 10, scale: 2 },
      ] },
      { type: 'groupAggregate', id: 'warehouse-totals', groupBy: ['warehouse'], maxGroups: 10000, aggregations: [
        { operation: 'Sum', source: 'quantity', target: { name: 'units_in_stock', type: 'int64', nullable: false } },
      ] },
      { type: 'csvOutput', id: 'inventory-csv', path: 'inventory_by_warehouse.csv', delimiter: ',', hasHeader: true },
    ] },
  },
  {
    id: 'api-open-orders',
    name: 'API open orders by territory',
    description: 'Fetch sample API orders, keep open orders, add territory names from CSV, and summarize sales.',
    source: 'Sample API', category: 'APIs',
    definition: { formatVersion: 1, steps: [
      { type: 'apiInput', id: 'orders-api', url: 'http://sample-api:8081/orders', schema: [
        { name: 'order_id', type: 'int64', nullable: false },
        { name: 'territory_code', type: 'string', nullable: false },
        { name: 'status', type: 'string', nullable: false },
        { name: 'amount', type: 'decimal', nullable: false, precision: 12, scale: 2 },
      ], dataPath: 'orders', method: 'GET', format: 'json', authentication: 'none', useLinkHeader: false },
      { type: 'filter', id: 'open-orders', criteria: { kind: 'compare', column: 'status', operator: 'equal', value: 'open' } },
      { type: 'lookup', id: 'territory-lookup', path: 'territories.csv', schema: [
        { name: 'territory_code', type: 'string', nullable: false },
        { name: 'territory_name', type: 'string', nullable: false },
      ], key: 'territory_code', lookupKey: 'territory_code', columns: [
        { source: 'territory_name', target: { name: 'territory_name', type: 'string', nullable: true } },
      ], onMissing: 'Fail', delimiter: ',' },
      { type: 'groupAggregate', id: 'territory-totals', groupBy: ['territory_name'], maxGroups: 10000, aggregations: [
        { operation: 'Count', target: { name: 'open_orders', type: 'int64', nullable: false } },
        { operation: 'Sum', source: 'amount', target: { name: 'open_sales', type: 'decimal', nullable: false, precision: 12, scale: 2 } },
      ] },
      { type: 'csvOutput', id: 'api-summary', path: 'api_open_orders_by_territory.csv', delimiter: ',', hasHeader: true },
    ] },
  },
  {
    id: 'api-orders-territory-join',
    name: 'API orders enriched with territories (join)',
    description: 'Keep open API orders and enrich them with territory names from the sample CSV using a left join.',
    source: 'Sample API + CSV join', category: 'APIs',
    definition: { formatVersion: 1, steps: [
      { type: 'apiInput', id: 'orders-api', url: 'http://sample-api:8081/orders', schema: [
        { name: 'order_id', type: 'int64', nullable: false },
        { name: 'territory_code', type: 'string', nullable: false },
        { name: 'status', type: 'string', nullable: false },
        { name: 'amount', type: 'decimal', nullable: false, precision: 12, scale: 2 },
      ], dataPath: 'orders', method: 'GET', format: 'json', authentication: 'none', useLinkHeader: false },
      { type: 'filter', id: 'open-orders', criteria: { kind: 'compare', column: 'status', operator: 'equal', value: 'open' } },
      { type: 'join', id: 'territory-join', path: 'territories.csv', format: 'csv', rightSchema: [
        { name: 'territory_code', type: 'string', nullable: false },
        { name: 'territory_name', type: 'string', nullable: false },
      ], keys: [{ leftColumn: 'territory_code', rightColumn: 'territory_code' }], columns: [
        { source: 'territory_name', target: { name: 'territory_name', type: 'string', nullable: true } },
      ], joinType: 'Left', delimiter: ',', hasHeader: true },
      { type: 'csvOutput', id: 'orders-csv', path: 'api_open_orders_with_territories.csv', delimiter: ',', hasHeader: true },
    ] },
  },
];

const postgresOutputTemplate: PipelineTemplate = {
  id: 'customers-to-postgres',
  name: 'Customers CSV to PostgreSQL',
  description: 'Load customers.csv into public.imported_customers on the Compose PostgreSQL demo instance. Upsert by customer ID; configure another writable database in the provider properties.',
  source: 'CSV → PostgreSQL', category: 'Databases',
  definition: {
    formatVersion: 2,
    steps: [
      { type: 'read', id: 'customers-read', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'csv', id: 'customers-source', path: 'customers.csv', schema: [
          { name: 'id', type: 'int64', nullable: false },
          { name: 'name', type: 'string', nullable: false },
          { name: 'age', type: 'int64', nullable: false },
          { name: 'country', type: 'string', nullable: false },
        ], delimiter: ',', hasHeader: true,
      } },
      { type: 'write', id: 'postgres-write', provider: {
        providerType: 'postgres', id: 'customers-destination', host: 'demo-postgres', port: '5432',
        database: 'sales_demo', username: 'pipeline_writer', password: '${secret.DEMO_POSTGRES_WRITER_PASSWORD}', sslMode: 'Disable',
        query: '', schema: [], writeMode: 'Upsert', destination: 'Direct', targetSchema: 'public', targetTable: 'imported_customers', conflictColumns: ['id'],
      } },
    ],
  },
};

const apiOutputTemplate: PipelineTemplate = {
  id: 'customers-to-api',
  name: 'Customers CSV to API',
  description: 'Send sample customer rows to the Compose sample API’s in-memory /customers endpoint. It upserts by ID; each row is sent separately.',
  source: 'CSV → HTTP API', category: 'APIs',
  definition: {
    formatVersion: 2,
    steps: [
      { type: 'read', id: 'customers-read', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'csv', id: 'customers-source', path: 'customers.csv', schema: [
          { name: 'id', type: 'int64', nullable: false },
          { name: 'name', type: 'string', nullable: false },
          { name: 'age', type: 'int64', nullable: false },
          { name: 'country', type: 'string', nullable: false },
        ], delimiter: ',', hasHeader: true,
      } },
      { type: 'write', id: 'api-write', provider: {
        providerType: 'api', id: 'customers-api', url: 'http://sample-api:8081/customers', schema: [], dataPath: '',
        method: 'POST', format: 'json', authentication: 'none', useLinkHeader: false, batchSize: 0,
      } },
    ],
  },
};

const rabbitSchema = [
  { name: 'id', type: 'int64' as const, nullable: false },
  { name: 'message', type: 'string' as const, nullable: true },
];

const rabbitConnection = {
  host: 'rabbitmq', port: '5672', username: 'pipelines', password: '${secret.RABBITMQ_PASSWORD}', virtualHost: '/',
};

const rabbitToCsvTemplate: PipelineTemplate = {
  id: 'rabbitmq-to-csv',
  name: 'RabbitMQ queue to CSV',
  description: 'Drain the demo pipeline-in queue in batches of 100, acknowledging each batch only after the CSV part commits.',
  source: 'RabbitMQ → CSV', category: 'Messaging',
  definition: {
    formatVersion: 2,
    steps: [
      { type: 'read', id: 'rabbit-read', criteria: { kind: 'endOfInput' }, batchSize: 100, maxBatchIntervalMilliseconds: 1000, provider: {
        providerType: 'rabbitmq', id: 'rabbit-source', ...rabbitConnection, queue: 'pipeline-in', exchange: '', routingKey: '',
        schema: rabbitSchema, idleTimeoutMilliseconds: 5000, acknowledgmentMode: 'AfterDownstreamCommit', invalidMessageBehavior: 'Fail',
      } },
      { type: 'write', id: 'csv-write', provider: {
        providerType: 'csv', id: 'csv-destination', path: 'rabbit_messages.csv', schema: [], delimiter: ',', hasHeader: true,
      } },
    ],
  },
};

const rabbitToRabbitTemplate: PipelineTemplate = {
  id: 'rabbitmq-to-rabbitmq',
  name: 'RabbitMQ queue to RabbitMQ exchange',
  description: 'Consume pipeline-in and republish each validated message to the pipeline-events exchange with routing key processed.',
  source: 'RabbitMQ → RabbitMQ', category: 'Messaging',
  definition: {
    formatVersion: 2,
    steps: [
      { type: 'read', id: 'rabbit-read', criteria: { kind: 'endOfInput' }, batchSize: 50, maxBatchIntervalMilliseconds: 500, provider: {
        providerType: 'rabbitmq', id: 'rabbit-source', ...rabbitConnection, queue: 'pipeline-in', exchange: '', routingKey: '',
        schema: rabbitSchema, idleTimeoutMilliseconds: 5000, acknowledgmentMode: 'AfterDownstreamCommit', invalidMessageBehavior: 'WarnAndSkip',
      } },
      { type: 'write', id: 'rabbit-write', provider: {
        providerType: 'rabbitmq', id: 'rabbit-destination', ...rabbitConnection, queue: '', exchange: 'pipeline-events',
        routingKey: 'processed', schema: [],
      } },
    ],
  },
};

const rabbitContinuousTemplate: PipelineTemplate = {
  id: 'rabbitmq-continuous',
  name: 'RabbitMQ continuous capture',
  description: 'Stay subscribed until stopped (or 1000 records), acknowledge on receipt, and skip malformed messages with a warning.',
  source: 'RabbitMQ (continuous)', category: 'Messaging',
  definition: {
    formatVersion: 2,
    steps: [
      { type: 'read', id: 'rabbit-read', criteria: { kind: 'manualStop' }, maxRecords: 1000, batchSize: 25, maxBatchIntervalMilliseconds: 1000, provider: {
        providerType: 'rabbitmq', id: 'rabbit-source', ...rabbitConnection, queue: 'pipeline-in', exchange: '', routingKey: '',
        schema: rabbitSchema, idleTimeoutMilliseconds: 10000, acknowledgmentMode: 'OnReceipt', invalidMessageBehavior: 'WarnAndSkip',
      } },
      { type: 'filter', id: 'has-message', criteria: { kind: 'null', column: 'message', isNull: false } },
      { type: 'write', id: 'csv-write', provider: {
        providerType: 'csv', id: 'csv-destination', path: 'rabbit_continuous.csv', schema: [], delimiter: ',', hasHeader: true,
      } },
    ],
  },
};

export const pipelineTemplates: PipelineTemplate[] = [
  ...legacyPipelineTemplates.map(template => ({ ...template, definition: upgradeDefinition(template.definition) })),
  postgresOutputTemplate,
  apiOutputTemplate,
  rabbitToCsvTemplate,
  rabbitToRabbitTemplate,
  rabbitContinuousTemplate,
];
