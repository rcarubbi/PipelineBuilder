import type { BlockDefinition } from './types';
import { providerKinds } from '../../pipeline/providers';

export const providerDefinitions: BlockDefinition[] = [
  { type: 'provider_csv', message0: 'CSV %1 delimiter %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' }, { type: 'input_value', name: 'DELIMITER', check: 'String' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], output: 'DataProvider', colour: 165, tooltip: 'CSV data provider.' },
  { type: 'provider_excel', message0: 'Excel %1 sheet %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' }, { type: 'input_value', name: 'SHEET', check: 'String' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], output: 'DataProvider', colour: 165, tooltip: 'Excel data provider.' },
  { type: 'provider_parquet', message0: 'Parquet %1', args0: [{ type: 'input_value', name: 'PATH', check: 'String' }], output: 'DataProvider', colour: 165, tooltip: 'Parquet data provider.' },
  { type: 'provider_api', message0: 'API', output: 'DataProvider', colour: 165, tooltip: 'HTTP API data provider.' },
  { type: 'provider_postgres', message0: 'PostgreSQL', output: 'DataProvider', colour: 165, tooltip: 'PostgreSQL data provider.' },
  { type: 'provider_sqlserver', message0: 'SQL Server', output: 'DataProvider', colour: 165, tooltip: 'SQL Server data provider.' },
  { type: 'provider_sqlite', message0: 'SQLite', output: 'DataProvider', colour: 165, tooltip: 'SQLite data provider.' },
  { type: 'provider_oracle', message0: 'Oracle', output: 'DataProvider', colour: 165, tooltip: 'Oracle data provider.' },
  { type: 'provider_mongodb', message0: 'MongoDB', output: 'DataProvider', colour: 165, tooltip: 'MongoDB data provider.' },
  { type: 'provider_rabbitmq', message0: 'RabbitMQ', output: 'DataProvider', colour: 165, tooltip: 'Consume or publish JSON messages using RabbitMQ.' },
  { type: 'provider_kafka', message0: 'Kafka', output: 'DataProvider', colour: 165, tooltip: 'Consume or publish JSON messages using Kafka.' },
  { type: 'provider_plugin', message0: 'Unavailable provider', output: 'DataProvider', colour: 165,
    tooltip: 'This provider plugin is not included in the frontend release.' },
  ...providerKinds().map(kind => kind.blockDefinition as BlockDefinition),
];
