import type { Definition } from './types';

type TemplateCategory = string;
export interface PipelineTemplate {
  id: string;
  name: string;
  description: string;
  source: string;
  category: TemplateCategory;
  categoryIcon?: string;
  definition: Definition;
  environments?: Record<string, Record<string, string>>;
  demoSecrets?: Record<string, Record<string, string>>;
}

const development = (values: Record<string, string>) => ({ development: values });

const amount = { name: 'order_total', type: 'decimal' as const, nullable: false, precision: 12, scale: 2 };

const demoOrdersRead = {
  type: 'read' as const, id: 'demo-postgres', criteria: { kind: 'endOfInput' as const }, provider: {
    providerType: 'postgres' as const, id: 'demo-postgres-provider', host: '${env.POSTGRES_HOST}', port: '5432', database: 'sales_demo',
    username: 'pipeline_reader', password: '${secret.DEMO_POSTGRES_PASSWORD}', sslMode: 'Disable',
    query: 'SELECT order_id, region, order_total FROM demo_orders ORDER BY order_id',
    schema: [
      { name: 'order_id', type: 'int64' as const, nullable: false },
      { name: 'region', type: 'string' as const, nullable: false },
      amount,
    ],
  },
};

const csvWrite = (id: string, path: string) => ({
  type: 'write' as const, id, provider: { providerType: 'csv' as const, id: `${id}-provider`, path, schema: [], delimiter: ',', hasHeader: true },
});

const apiOrdersRead = {
  type: 'read' as const, id: 'orders-api', criteria: { kind: 'endOfInput' as const }, provider: {
    providerType: 'api' as const, id: 'orders-api-provider', url: '${env.API_BASE_URL}/orders', schema: [
      { name: 'order_id', type: 'int64' as const, nullable: false },
      { name: 'territory_code', type: 'string' as const, nullable: false },
      { name: 'status', type: 'string' as const, nullable: false },
      { name: 'amount', type: 'decimal' as const, nullable: false, precision: 12, scale: 2 },
    ], dataPath: 'orders', method: 'GET', format: 'json', authentication: 'none', useLinkHeader: false,
  },
};

const openOrdersFilter = { type: 'filter' as const, id: 'open-orders', criteria: { kind: 'compare' as const, column: 'status', operator: 'equal' as const, value: 'open' } };

const territoriesProvider = (id: string) => ({
  providerType: 'csv' as const, id, path: '${env.TERRITORIES_FILE}', schema: [
    { name: 'territory_code', type: 'string' as const, nullable: false },
    { name: 'territory_name', type: 'string' as const, nullable: false },
  ], delimiter: ',', hasHeader: true,
});

const territoryColumn = { source: 'territory_name', target: { name: 'territory_name', type: 'string' as const, nullable: true } };

const sqlAndFileTemplates: PipelineTemplate[] = [
  {
    id: 'postgres-region-sales',
    name: 'PostgreSQL sales by region',
    description: 'Read demo orders from the separate Compose database, then count orders and sum sales by region.',
    source: 'PostgreSQL', category: 'Databases',
    environments: development({ POSTGRES_HOST: 'demo-postgres', OUTPUT_FILE: 'postgres_sales_by_region.csv' }),
    demoSecrets: development({ DEMO_POSTGRES_PASSWORD: 'local-demo-reader-password' }),
    definition: { formatVersion: 1, steps: [
      demoOrdersRead,
      { type: 'groupAggregate', id: 'sales-by-region', groupBy: ['region'], maxGroups: 10000, aggregations: [
        { operation: 'Count', target: { name: 'order_count', type: 'int64', nullable: false } },
        { operation: 'Sum', source: 'order_total', target: { ...amount, name: 'sales_total' } },
      ] },
      csvWrite('sales-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'postgres-order-territories',
    name: 'PostgreSQL orders with territory names',
    description: 'Read demo orders and enrich each row from a unique-key reference CSV.',
    source: 'PostgreSQL + Lookup', category: 'Databases',
    environments: development({ POSTGRES_HOST: 'demo-postgres', TERRITORIES_FILE: 'regions.csv', OUTPUT_FILE: 'postgres_orders_with_territories.csv' }),
    demoSecrets: development({ DEMO_POSTGRES_PASSWORD: 'local-demo-reader-password' }),
    definition: { formatVersion: 1, steps: [
      demoOrdersRead,
      { type: 'lookup', id: 'region-lookup', provider: { providerType: 'csv', id: 'region-lookup-provider', path: '${env.TERRITORIES_FILE}', schema: [
        { name: 'region', type: 'string', nullable: false },
        { name: 'territory_name', type: 'string', nullable: false },
      ], delimiter: ',', hasHeader: true }, key: 'region', lookupKey: 'region', columns: [territoryColumn], onMissing: 'Fail' },
      csvWrite('orders-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'excel-inventory',
    name: 'Excel inventory by warehouse',
    description: 'Read the sample workbook and total stock by warehouse.',
    source: 'Excel', category: 'Files',
    environments: development({ INPUT_FILE: 'inventory.xlsx', OUTPUT_FILE: 'inventory_by_warehouse.csv' }),
    definition: { formatVersion: 1, steps: [
      { type: 'read', id: 'inventory-xlsx', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'excel', id: 'inventory-xlsx-provider', path: '${env.INPUT_FILE}', sheet: 'Inventory', hasHeader: true, schema: [
          { name: 'warehouse', type: 'string', nullable: false },
          { name: 'sku', type: 'string', nullable: false },
          { name: 'quantity', type: 'int64', nullable: false },
          { name: 'unit_cost', type: 'decimal', nullable: false, precision: 10, scale: 2 },
        ],
      } },
      { type: 'groupAggregate', id: 'warehouse-totals', groupBy: ['warehouse'], maxGroups: 10000, aggregations: [
        { operation: 'Sum', source: 'quantity', target: { name: 'units_in_stock', type: 'int64', nullable: false } },
      ] },
      csvWrite('inventory-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'api-open-orders',
    name: 'API open orders by territory',
    description: 'Fetch sample API orders, keep open orders, add territory names from CSV, and summarize sales.',
    source: 'Sample API', category: 'APIs',
    environments: development({ API_BASE_URL: 'http://sample-api:8081', TERRITORIES_FILE: 'territories.csv', OUTPUT_FILE: 'api_open_orders_by_territory.csv' }),
    definition: { formatVersion: 1, steps: [
      apiOrdersRead,
      openOrdersFilter,
      { type: 'lookup', id: 'territory-lookup', provider: territoriesProvider('territory-lookup-provider'),
        key: 'territory_code', lookupKey: 'territory_code', columns: [territoryColumn], onMissing: 'Fail' },
      { type: 'groupAggregate', id: 'territory-totals', groupBy: ['territory_name'], maxGroups: 10000, aggregations: [
        { operation: 'Count', target: { name: 'open_orders', type: 'int64', nullable: false } },
        { operation: 'Sum', source: 'amount', target: { name: 'open_sales', type: 'decimal', nullable: false, precision: 12, scale: 2 } },
      ] },
      csvWrite('api-summary', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'api-orders-territory-join',
    name: 'API orders enriched with territories (join)',
    description: 'Keep open API orders and enrich them with territory names from the sample CSV using a left join.',
    source: 'Sample API + CSV join', category: 'APIs',
    environments: development({ API_BASE_URL: 'http://sample-api:8081', TERRITORIES_FILE: 'territories.csv', OUTPUT_FILE: 'api_open_orders_with_territories.csv' }),
    definition: { formatVersion: 1, steps: [
      apiOrdersRead,
      openOrdersFilter,
      { type: 'join', id: 'territory-join', provider: territoriesProvider('territory-join-provider'),
        keys: [{ leftColumn: 'territory_code', rightColumn: 'territory_code' }], columns: [territoryColumn], joinType: 'Left' },
      csvWrite('orders-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
];

const customerSchema = [
  { name: 'id', type: 'int64' as const, nullable: false },
  { name: 'name', type: 'string' as const, nullable: false },
  { name: 'age', type: 'int64' as const, nullable: false },
  { name: 'country', type: 'string' as const, nullable: false },
];

const customersCsvRead = (id: string) => ({
  type: 'read' as const, id, criteria: { kind: 'endOfInput' as const }, provider: {
    providerType: 'csv' as const, id: `${id}-provider`, path: '${env.INPUT_FILE}',
    schema: customerSchema, delimiter: ',', hasHeader: true,
  },
});

const inventoryExcelRead = (id: string) => ({
  type: 'read' as const, id, criteria: { kind: 'endOfInput' as const }, provider: {
    providerType: 'excel' as const, id: `${id}-provider`, path: '${env.INPUT_FILE}', sheet: 'Inventory', hasHeader: true,
    schema: [
      { name: 'warehouse', type: 'string' as const, nullable: false },
      { name: 'sku', type: 'string' as const, nullable: false },
      { name: 'quantity', type: 'int64' as const, nullable: false },
      { name: 'unit_cost', type: 'decimal' as const, nullable: false, precision: 10, scale: 2 },
    ],
  },
});

const ageFilter = (id: string) => ({
  type: 'filter' as const, id, criteria: { kind: 'compare' as const, column: 'age', operator: 'greaterOrEqual' as const, value: '18' },
});

const additionalTemplates: PipelineTemplate[] = [
  {
    id: 'customers-csv-to-parquet',
    name: 'Customers CSV to Parquet',
    description: 'Convert the sample customer CSV to a compact Parquet file.',
    source: 'CSV → Parquet', category: 'Files',
    environments: development({ INPUT_FILE: 'customers.csv', OUTPUT_FILE: 'customers.parquet' }),
    definition: { formatVersion: 1, steps: [
      customersCsvRead('customers-read'),
      { type: 'write', id: 'parquet-write', provider: { providerType: 'parquet', id: 'parquet-provider', path: '${env.OUTPUT_FILE}' } },
    ] },
  },
  {
    id: 'adult-customers-export',
    name: 'Adult customers export',
    description: 'Keep customers aged 18 or older and write the result to CSV.',
    source: 'CSV + Filter', category: 'Files',
    environments: development({ INPUT_FILE: 'customers.csv', OUTPUT_FILE: 'adult_customers.csv' }),
    definition: { formatVersion: 1, steps: [
      customersCsvRead('customers-read'), ageFilter('adults'),
      csvWrite('customers-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'customer-counts-by-country',
    name: 'Customer counts by country',
    description: 'Count sample customers in each country and export the summary.',
    source: 'CSV + Count', category: 'Files',
    environments: development({ INPUT_FILE: 'customers.csv', OUTPUT_FILE: 'customer_counts_by_country.csv' }),
    definition: { formatVersion: 1, steps: [
      customersCsvRead('customers-read'),
      { type: 'groupAggregate', id: 'country-counts', groupBy: ['country'], maxGroups: 10000, aggregations: [
        { operation: 'Count', target: { name: 'customer_count', type: 'int64', nullable: false } },
      ] },
      csvWrite('country-counts-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'low-stock-inventory',
    name: 'Low-stock inventory report',
    description: 'Filter the sample workbook to items with fewer than 25 units in stock.',
    source: 'Excel + Filter', category: 'Files',
    environments: development({ INPUT_FILE: 'inventory.xlsx', OUTPUT_FILE: 'low_stock_inventory.csv' }),
    definition: { formatVersion: 1, steps: [
      inventoryExcelRead('inventory-read'),
      { type: 'filter', id: 'low-stock', criteria: { kind: 'compare', column: 'quantity', operator: 'less', value: '25' } },
      csvWrite('low-stock-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'inventory-totals-by-sku',
    name: 'Inventory totals by SKU',
    description: 'Sum available units for each SKU across the sample workbook.',
    source: 'Excel + Sum', category: 'Files',
    environments: development({ INPUT_FILE: 'inventory.xlsx', OUTPUT_FILE: 'inventory_totals_by_sku.csv' }),
    definition: { formatVersion: 1, steps: [
      inventoryExcelRead('inventory-read'),
      { type: 'groupAggregate', id: 'sku-totals', groupBy: ['sku'], maxGroups: 10000, aggregations: [
        { operation: 'Sum', source: 'quantity', target: { name: 'units_in_stock', type: 'int64', nullable: false } },
      ] },
      csvWrite('sku-totals-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'postgres-high-value-orders',
    name: 'High-value PostgreSQL orders export',
    description: 'Filter demo orders to totals of at least 1,000 and export them.',
    source: 'PostgreSQL + Filter', category: 'Databases',
    environments: development({ POSTGRES_HOST: 'demo-postgres', OUTPUT_FILE: 'high_value_orders.csv' }),
    demoSecrets: development({ DEMO_POSTGRES_PASSWORD: 'local-demo-reader-password' }),
    definition: { formatVersion: 1, steps: [
      demoOrdersRead,
      { type: 'filter', id: 'high-value-orders', criteria: { kind: 'compare', column: 'order_total', operator: 'greaterOrEqual', value: '1000' } },
      csvWrite('high-value-orders-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'postgres-largest-order-by-region',
    name: 'Largest order by region',
    description: 'Find each region’s largest demo order and export the summary.',
    source: 'PostgreSQL + Max', category: 'Databases',
    environments: development({ POSTGRES_HOST: 'demo-postgres', OUTPUT_FILE: 'largest_order_by_region.csv' }),
    demoSecrets: development({ DEMO_POSTGRES_PASSWORD: 'local-demo-reader-password' }),
    definition: { formatVersion: 1, steps: [
      demoOrdersRead,
      { type: 'groupAggregate', id: 'largest-order', groupBy: ['region'], maxGroups: 10000, aggregations: [
        { operation: 'Max', source: 'order_total', target: { ...amount, name: 'largest_order_total' } },
      ] },
      csvWrite('largest-order-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'postgres-orders-to-parquet',
    name: 'PostgreSQL orders to Parquet',
    description: 'Snapshot demo orders to a Parquet file.',
    source: 'PostgreSQL → Parquet', category: 'Databases',
    environments: development({ POSTGRES_HOST: 'demo-postgres', OUTPUT_FILE: 'postgres_orders.parquet' }),
    demoSecrets: development({ DEMO_POSTGRES_PASSWORD: 'local-demo-reader-password' }),
    definition: { formatVersion: 1, steps: [
      demoOrdersRead,
      { type: 'write', id: 'orders-parquet', provider: { providerType: 'parquet', id: 'parquet-provider', path: '${env.OUTPUT_FILE}' } },
    ] },
  },
  {
    id: 'api-high-value-open-orders',
    name: 'High-value open orders export',
    description: 'Keep open API orders of at least 1,000 and export them.',
    source: 'Sample API + Filter', category: 'APIs',
    environments: development({ API_BASE_URL: 'http://sample-api:8081', OUTPUT_FILE: 'high_value_open_orders.csv' }),
    definition: { formatVersion: 1, steps: [
      apiOrdersRead,
      { type: 'filter', id: 'high-value-open-orders', criteria: { kind: 'logical', operator: 'and', children: [
        { kind: 'compare', column: 'status', operator: 'equal', value: 'open' },
        { kind: 'compare', column: 'amount', operator: 'greaterOrEqual', value: '1000' },
      ] } },
      csvWrite('high-value-open-orders-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'api-order-totals-by-status',
    name: 'Order totals by status',
    description: 'Count and sum API orders for each status.',
    source: 'Sample API + Count + Sum', category: 'APIs',
    environments: development({ API_BASE_URL: 'http://sample-api:8081', OUTPUT_FILE: 'order_totals_by_status.csv' }),
    definition: { formatVersion: 1, steps: [
      apiOrdersRead,
      { type: 'groupAggregate', id: 'order-status-totals', groupBy: ['status'], maxGroups: 10000, aggregations: [
        { operation: 'Count', target: { name: 'order_count', type: 'int64', nullable: false } },
        { operation: 'Sum', source: 'amount', target: { name: 'total_amount', type: 'decimal', nullable: false, precision: 12, scale: 2 } },
      ] },
      csvWrite('status-totals-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'sqlserver-demo-orders',
    name: 'SQL Server demo orders to CSV',
    description: 'Read the Compose SQL Server demo orders and export them to CSV.',
    source: 'SQL Server', category: 'Databases',
    environments: development({ SQLSERVER_HOST: 'sqlserver', SQLSERVER_PORT: '1433', SQLSERVER_DATABASE: 'sales_demo', OUTPUT_FILE: 'sqlserver_demo_orders.csv' }),
    demoSecrets: development({ SQLSERVER_PASSWORD: 'LocalReader123!' }),
    definition: { formatVersion: 1, steps: [
      { type: 'read', id: 'sqlserver-orders', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'sqlserver', id: 'sqlserver-provider', host: '${env.SQLSERVER_HOST}', port: '${env.SQLSERVER_PORT}',
        database: '${env.SQLSERVER_DATABASE}', username: 'pipeline_reader', password: '${secret.SQLSERVER_PASSWORD}',
        query: 'SELECT order_id, region, order_total FROM dbo.demo_orders ORDER BY order_id', trustServerCertificate: true,
        schema: [
          { name: 'order_id', type: 'int64', nullable: false },
          { name: 'region', type: 'string', nullable: false },
          amount,
        ],
      } },
      csvWrite('sqlserver-orders-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'sqlite-demo-orders',
    name: 'SQLite demo orders to CSV',
    description: 'Read the Compose SQLite demo database and export its orders to CSV.',
    source: 'SQLite', category: 'Databases',
    environments: development({ SQLITE_DATABASE: 'sales.db', OUTPUT_FILE: 'sqlite_demo_orders.csv' }),
    definition: { formatVersion: 1, steps: [
      { type: 'read', id: 'sqlite-orders', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'sqlite', id: 'sqlite-provider', path: '${env.SQLITE_DATABASE}',
        query: 'SELECT order_id, region, order_total FROM demo_orders ORDER BY order_id',
        schema: [
          { name: 'order_id', type: 'int64', nullable: false },
          { name: 'region', type: 'string', nullable: false },
          amount,
        ],
      } },
      csvWrite('sqlite-orders-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'oracle-demo-orders',
    name: 'Oracle demo orders to CSV',
    description: 'Read the Compose Oracle demo orders and export them to CSV.',
    source: 'Oracle', category: 'Databases',
    environments: development({ ORACLE_HOST: 'oracle', ORACLE_PORT: '1521', ORACLE_SERVICE: 'XEPDB1', OUTPUT_FILE: 'oracle_demo_orders.csv' }),
    demoSecrets: development({ ORACLE_PASSWORD: 'LocalOracle123!' }),
    definition: { formatVersion: 1, steps: [
      { type: 'read', id: 'oracle-orders', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'oracle', id: 'oracle-provider', host: '${env.ORACLE_HOST}', port: '${env.ORACLE_PORT}',
        serviceName: '${env.ORACLE_SERVICE}', username: 'pipeline_demo', password: '${secret.ORACLE_PASSWORD}',
        query: 'SELECT order_id, region, order_total FROM demo_orders ORDER BY order_id', disableTls: true,
        schema: [
          { name: 'ORDER_ID', type: 'int64', nullable: false },
          { name: 'REGION', type: 'string', nullable: false },
          { name: 'ORDER_TOTAL', type: 'decimal', nullable: false, precision: 12, scale: 2 },
        ],
      } },
      csvWrite('oracle-orders-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'mongodb-demo-orders',
    name: 'MongoDB demo orders to CSV',
    description: 'Read the Compose MongoDB demo orders and export them to CSV.',
    source: 'MongoDB', category: 'Databases',
    environments: development({ MONGODB_DATABASE: 'sales_demo', MONGODB_COLLECTION: 'demo_orders', OUTPUT_FILE: 'mongodb_demo_orders.csv' }),
    demoSecrets: development({ MONGODB_URI: 'mongodb://mongodb:27017/?replicaSet=rs0' }),
    definition: { formatVersion: 1, steps: [
      { type: 'read', id: 'mongodb-orders', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'mongodb', id: 'mongodb-provider', connectionUri: '${secret.MONGODB_URI}',
        database: '${env.MONGODB_DATABASE}', collection: '${env.MONGODB_COLLECTION}',
        query: '[{"$project":{"_id":0,"order_id":1,"region":1,"order_total":1}},{"$sort":{"order_id":1}}]', disableTls: true,
        schema: [
          { name: 'order_id', type: 'int64', nullable: false },
          { name: 'region', type: 'string', nullable: false },
          amount,
        ],
      } },
      csvWrite('mongodb-orders-csv', '${env.OUTPUT_FILE}'),
    ] },
  },
  {
    id: 'adult-customers-to-api',
    name: 'Adult customers to sample API',
    description: 'Send customers aged 18 or older to the sample API’s upsert endpoint.',
    source: 'CSV + Filter → HTTP API', category: 'APIs',
    environments: development({ INPUT_FILE: 'customers.csv', API_BASE_URL: 'http://sample-api:8081' }),
    definition: { formatVersion: 1, steps: [
      customersCsvRead('customers-read'), ageFilter('adults'),
      { type: 'write', id: 'customers-api-write', provider: {
        providerType: 'api', id: 'customers-api', url: '${env.API_BASE_URL}/customers', schema: [], dataPath: '',
        method: 'POST', format: 'json', authentication: 'none', useLinkHeader: false, batchSize: 0,
      } },
    ] },
  },
];

const postgresOutputTemplate: PipelineTemplate = {
  id: 'customers-to-postgres',
  name: 'Customers CSV to PostgreSQL',
  description: 'Load customers.csv into public.imported_customers on the Compose PostgreSQL demo instance. Upsert by customer ID; configure another writable database in the provider properties.',
  source: 'CSV → PostgreSQL', category: 'Databases',
  environments: development({ INPUT_FILE: 'customers.csv', POSTGRES_HOST: 'demo-postgres' }),
  demoSecrets: development({ DEMO_POSTGRES_WRITER_PASSWORD: 'local-demo-writer-password' }),
  definition: {
    formatVersion: 1,
    steps: [
      { type: 'read', id: 'customers-read', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'csv', id: 'customers-source', path: '${env.INPUT_FILE}', schema: [
          { name: 'id', type: 'int64', nullable: false },
          { name: 'name', type: 'string', nullable: false },
          { name: 'age', type: 'int64', nullable: false },
          { name: 'country', type: 'string', nullable: false },
        ], delimiter: ',', hasHeader: true,
      } },
      { type: 'write', id: 'postgres-write', provider: {
        providerType: 'postgres', id: 'customers-destination', host: '${env.POSTGRES_HOST}', port: '5432',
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
  environments: development({ INPUT_FILE: 'customers.csv', API_BASE_URL: 'http://sample-api:8081' }),
  definition: {
    formatVersion: 1,
    steps: [
      { type: 'read', id: 'customers-read', criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'csv', id: 'customers-source', path: '${env.INPUT_FILE}', schema: [
          { name: 'id', type: 'int64', nullable: false },
          { name: 'name', type: 'string', nullable: false },
          { name: 'age', type: 'int64', nullable: false },
          { name: 'country', type: 'string', nullable: false },
        ], delimiter: ',', hasHeader: true,
      } },
      { type: 'write', id: 'api-write', provider: {
        providerType: 'api', id: 'customers-api', url: '${env.API_BASE_URL}/customers', schema: [], dataPath: '',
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
  host: '${env.RABBITMQ_HOST}', port: '5672', username: 'pipelines', password: '${secret.RABBITMQ_PASSWORD}', virtualHost: '/',
};

const rabbitToCsvTemplate: PipelineTemplate = {
  id: 'rabbitmq-to-csv',
  name: 'RabbitMQ queue to CSV',
  description: 'Drain the demo pipeline-in queue in batches of 100, acknowledging each batch only after the CSV part commits.',
  source: 'RabbitMQ → CSV', category: 'Messaging',
  environments: development({ RABBITMQ_HOST: 'rabbitmq', INPUT_QUEUE: 'pipeline-in', OUTPUT_FILE: 'rabbit_messages.csv' }),
  demoSecrets: development({ RABBITMQ_PASSWORD: 'local-development-only' }),
  definition: {
    formatVersion: 1,
    steps: [
      { type: 'read', id: 'rabbit-read', criteria: { kind: 'endOfInput' }, batchSize: 100, maxBatchIntervalMilliseconds: 1000, provider: {
        providerType: 'rabbitmq', id: 'rabbit-source', ...rabbitConnection, queue: '${env.INPUT_QUEUE}', exchange: '', routingKey: '',
        schema: rabbitSchema, idleTimeoutMilliseconds: 5000, acknowledgmentMode: 'AfterDownstreamCommit', invalidMessageBehavior: 'Fail',
      } },
      { type: 'write', id: 'csv-write', provider: {
        providerType: 'csv', id: 'csv-destination', path: '${env.OUTPUT_FILE}', schema: [], delimiter: ',', hasHeader: true,
      } },
    ],
  },
};

const rabbitToRabbitTemplate: PipelineTemplate = {
  id: 'rabbitmq-to-rabbitmq',
  name: 'RabbitMQ queue to RabbitMQ exchange',
  description: 'Consume pipeline-in and republish each validated message to the pipeline-events exchange with routing key processed.',
  source: 'RabbitMQ → RabbitMQ', category: 'Messaging',
  environments: development({ RABBITMQ_HOST: 'rabbitmq', INPUT_QUEUE: 'pipeline-in', OUTPUT_EXCHANGE: 'pipeline-events', ROUTING_KEY: 'processed' }),
  demoSecrets: development({ RABBITMQ_PASSWORD: 'local-development-only' }),
  definition: {
    formatVersion: 1,
    steps: [
      { type: 'read', id: 'rabbit-read', criteria: { kind: 'endOfInput' }, batchSize: 50, maxBatchIntervalMilliseconds: 500, provider: {
        providerType: 'rabbitmq', id: 'rabbit-source', ...rabbitConnection, queue: '${env.INPUT_QUEUE}', exchange: '', routingKey: '',
        schema: rabbitSchema, idleTimeoutMilliseconds: 5000, acknowledgmentMode: 'AfterDownstreamCommit', invalidMessageBehavior: 'WarnAndSkip',
      } },
      { type: 'write', id: 'rabbit-write', provider: {
        providerType: 'rabbitmq', id: 'rabbit-destination', ...rabbitConnection, queue: '', exchange: '${env.OUTPUT_EXCHANGE}',
        routingKey: '${env.ROUTING_KEY}', schema: [],
      } },
    ],
  },
};

const rabbitContinuousTemplate: PipelineTemplate = {
  id: 'rabbitmq-continuous',
  name: 'RabbitMQ continuous capture',
  description: 'Stay subscribed until stopped (or 1000 records), acknowledge on receipt, and skip malformed messages with a warning.',
  source: 'RabbitMQ (continuous)', category: 'Messaging',
  environments: development({ RABBITMQ_HOST: 'rabbitmq', INPUT_QUEUE: 'pipeline-in', OUTPUT_FILE: 'rabbit_continuous.csv' }),
  demoSecrets: development({ RABBITMQ_PASSWORD: 'local-development-only' }),
  definition: {
    formatVersion: 1,
    steps: [
      { type: 'read', id: 'rabbit-read', criteria: { kind: 'manualStop' }, maxRecords: 1000, batchSize: 25, maxBatchIntervalMilliseconds: 1000, provider: {
        providerType: 'rabbitmq', id: 'rabbit-source', ...rabbitConnection, queue: '${env.INPUT_QUEUE}', exchange: '', routingKey: '',
        schema: rabbitSchema, idleTimeoutMilliseconds: 10000, acknowledgmentMode: 'OnReceipt', invalidMessageBehavior: 'WarnAndSkip',
      } },
      { type: 'filter', id: 'has-message', criteria: { kind: 'null', column: 'message', isNull: false } },
      { type: 'write', id: 'csv-write', provider: {
        providerType: 'csv', id: 'csv-destination', path: '${env.OUTPUT_FILE}', schema: [], delimiter: ',', hasHeader: true,
      } },
    ],
  },
};

const kafkaToKafkaTemplate: PipelineTemplate = {
  id: 'kafka-to-kafka',
  name: 'Kafka topic to Kafka topic',
  description: 'Read JSON messages from the Compose pipeline-in topic and publish them to pipeline-out.',
  source: 'Kafka → Kafka', category: 'Messaging',
  environments: development({ KAFKA_BOOTSTRAP_SERVERS: 'kafka:19092', INPUT_TOPIC: 'pipeline-in', OUTPUT_TOPIC: 'pipeline-out', CONSUMER_GROUP: 'pipeline-builder-demo' }),
  definition: { formatVersion: 1, steps: [
    { type: 'read', id: 'kafka-read', criteria: { kind: 'endOfInput' }, batchSize: 50, maxBatchIntervalMilliseconds: 1000,
      provider: { providerType: 'kafka', id: 'kafka-source', bootstrapServers: '${env.KAFKA_BOOTSTRAP_SERVERS}', topic: '${env.INPUT_TOPIC}',
        groupId: '${env.CONSUMER_GROUP}', schema: rabbitSchema, initialOffset: 'Earliest' } },
    { type: 'write', id: 'kafka-write', provider: { providerType: 'kafka', id: 'kafka-destination',
      bootstrapServers: '${env.KAFKA_BOOTSTRAP_SERVERS}', topic: '${env.OUTPUT_TOPIC}', groupId: '', schema: [] } },
  ] },
};

const rabbitToKafkaTemplate: PipelineTemplate = {
  id: 'rabbitmq-to-kafka',
  name: 'RabbitMQ to Kafka bridge',
  description: 'Consume demo RabbitMQ messages and publish them to a Kafka topic.',
  source: 'RabbitMQ → Kafka', category: 'Messaging',
  environments: development({ RABBITMQ_HOST: 'rabbitmq', INPUT_QUEUE: 'pipeline-in', KAFKA_BOOTSTRAP_SERVERS: 'kafka:19092', OUTPUT_TOPIC: 'pipeline-out' }),
  demoSecrets: development({ RABBITMQ_PASSWORD: 'local-development-only' }),
  definition: { formatVersion: 1, steps: [
    { type: 'read', id: 'rabbit-read', criteria: { kind: 'endOfInput' }, batchSize: 50, maxBatchIntervalMilliseconds: 1000,
      provider: { providerType: 'rabbitmq', id: 'rabbit-source', ...rabbitConnection, queue: '${env.INPUT_QUEUE}', exchange: '', routingKey: '',
        schema: rabbitSchema, idleTimeoutMilliseconds: 5000, acknowledgmentMode: 'AfterDownstreamCommit', invalidMessageBehavior: 'Fail' } },
    { type: 'write', id: 'kafka-write', provider: { providerType: 'kafka', id: 'kafka-destination',
      bootstrapServers: '${env.KAFKA_BOOTSTRAP_SERVERS}', topic: '${env.OUTPUT_TOPIC}', groupId: '', schema: [] } },
  ] },
};

const kafkaToCsvTemplate: PipelineTemplate = {
  id: 'kafka-to-csv',
  name: 'Kafka topic to CSV archive',
  description: 'Read demo messages from Kafka and archive them to CSV.',
  source: 'Kafka → CSV', category: 'Messaging',
  environments: development({ KAFKA_BOOTSTRAP_SERVERS: 'kafka:19092', INPUT_TOPIC: 'pipeline-in', CONSUMER_GROUP: 'pipeline-csv-archive', OUTPUT_FILE: 'kafka_messages.csv' }),
  definition: { formatVersion: 1, steps: [
    { type: 'read', id: 'kafka-read', criteria: { kind: 'endOfInput' }, batchSize: 50, maxBatchIntervalMilliseconds: 1000,
      provider: { providerType: 'kafka', id: 'kafka-source', bootstrapServers: '${env.KAFKA_BOOTSTRAP_SERVERS}', topic: '${env.INPUT_TOPIC}',
        groupId: '${env.CONSUMER_GROUP}', schema: rabbitSchema, initialOffset: 'Earliest' } },
    { type: 'write', id: 'csv-write', provider: {
      providerType: 'csv', id: 'csv-destination', path: '${env.OUTPUT_FILE}', schema: [], delimiter: ',', hasHeader: true,
    } },
  ] },
};

export const pipelineTemplates: PipelineTemplate[] = [
  ...sqlAndFileTemplates,
  ...additionalTemplates,
  postgresOutputTemplate,
  apiOutputTemplate,
  rabbitToCsvTemplate,
  rabbitToRabbitTemplate,
  rabbitContinuousTemplate,
  kafkaToKafkaTemplate,
  rabbitToKafkaTemplate,
  kafkaToCsvTemplate,
].map(template => {
  const secretNames = [...new Set([...JSON.stringify(template.definition).matchAll(/\$\{secret\.([A-Za-z_][A-Za-z0-9_]*)\}/g)]
    .map(([, name]) => name))];
  return {
    ...template,
    definition: { ...template.definition, ...(secretNames.length ? { secretNames } : {}) },
  };
});
