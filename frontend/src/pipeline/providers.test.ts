import { describe, expect, it } from 'vitest';
import { isProviderType, isTriggerProviderBlockType, providerBlockTypes, providerLabel, providerTypes, registerProviderKind, writeSupportMessage } from './providers';
import { validateRabbitTrigger } from './rules';
import type { DataProvider } from './types';

describe('provider registry', () => {
  it('derives block types, labels and guards', () => {
    expect(providerBlockTypes()).toEqual(providerTypes.map(type => `provider_${type}`));
    expect(providerLabel('postgres')).toBe('PostgreSQL');
    expect(providerLabel('sqlserver')).toBe('SQL Server');
    expect(providerLabel('sqlite')).toBe('SQLite');
    expect(providerLabel('oracle')).toBe('Oracle');
    expect(providerLabel('mongodb')).toBe('MongoDB');
    expect(isProviderType('rabbitmq')).toBe(true);
    expect(isProviderType('ftp')).toBe(false);
    expect(writeSupportMessage).toBe('Write supports CSV, Excel, Parquet, API, PostgreSQL, SQL Server, SQLite, Oracle, MongoDB, RabbitMQ, or Kafka providers.');
  });
  it('identifies reactive provider blocks from registry capabilities', () => {
    expect(isTriggerProviderBlockType('provider_rabbitmq')).toBe(true);
    expect(isTriggerProviderBlockType('provider_kafka')).toBe(true);
    expect(isTriggerProviderBlockType('provider_csv')).toBe(false);
    expect(isTriggerProviderBlockType('provider_unknown')).toBe(false);
  });
  it('registers a compiled provider plugin in the provider catalog', () => {
    registerProviderKind({
      moduleId: 'test.connector', kindId: 'source', label: 'Test source', blockType: 'provider_test-connector-source',
      configVersion: 1, capabilities: ['rowSource', 'startTrigger'],
      blockDefinition: { type: 'provider_test-connector-source', output: 'DataProvider' },
      schema: [{ name: 'id', type: 'string', nullable: false }],
      compile: () => ({ config: { endpoint: '${env.ENDPOINT}' } }), serialize: () => ({}),
    });
    registerProviderKind({
      moduleId: 'test.connector', kindId: 'batch', label: 'Test batch source', blockType: 'provider_test-connector-batch',
      configVersion: 3, capabilities: ['rowSource', 'stopTrigger'],
      blockDefinition: { type: 'provider_test-connector-batch', output: 'DataProvider' },
      schema: [{ name: 'key', type: 'int64', nullable: false }],
      compile: () => ({ config: { batch: true } }), serialize: () => ({}),
    });
    expect(providerBlockTypes()).toContain('provider_test-connector-source');
    expect(providerBlockTypes()).toContain('provider_test-connector-batch');
    expect(isTriggerProviderBlockType('provider_test-connector-source', 'start')).toBe(true);
    expect(isTriggerProviderBlockType('provider_test-connector-source', 'stop')).toBe(false);
    expect(isTriggerProviderBlockType('provider_test-connector-batch', 'stop')).toBe(true);
    expect(providerLabel('provider_test-connector-batch')).toBe('Test batch source');
    expect(providerLabel('provider_test-connector-source')).toBe('Test source');
  });
  it('rejects plugin provider blocks with direct text fields', () => {
    expect(() => registerProviderKind({
      moduleId: 'test.direct-field', kindId: 'source', label: 'Invalid source', blockType: 'provider_test-direct-field',
      configVersion: 1, capabilities: ['rowSource'],
      blockDefinition: { type: 'provider_test-direct-field', args0: [{ type: 'field_input', name: 'PATH' }] },
      schema: [{ name: 'id', type: 'string', nullable: false }],
      compile: () => ({ config: {} }), serialize: () => ({}),
    })).toThrow("Invalid or duplicate provider kind 'test.direct-field/source'.");
  });
});

describe('rabbit trigger rules', () => {
  const rabbit = (queue: string, exchange: string, routingKey: string) => ({ providerType: 'rabbitmq', queue, exchange, routingKey }) as DataProvider;
  it('requires queue for start and exchange plus routing key for stop', () => {
    expect(() => validateRabbitTrigger('start', rabbit('', '', ''))).toThrow('control queue');
    expect(() => validateRabbitTrigger('stop', rabbit('q', 'x', ''))).toThrow('routing key');
    expect(() => validateRabbitTrigger('start', rabbit('q', '', ''))).not.toThrow();
    expect(() => validateRabbitTrigger('start', { providerType: 'csv' } as DataProvider)).toThrow('RabbitMQ provider');
  });
});
