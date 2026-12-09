import { describe, expect, it } from 'vitest';
import { isProviderType, isTriggerProviderBlockType, providerBlockTypes, providerLabel, providerTypes, writeSupportMessage } from './providers';
import { validateRabbitTrigger } from './rules';
import type { DataProvider } from './types';

describe('provider registry', () => {
  it('derives block types, labels and guards', () => {
    expect(providerBlockTypes).toEqual(providerTypes.map(type => `provider_${type}`));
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
