import type { Block } from 'blockly/core';
import type { ComponentType } from 'react';
import type { Column, DataProvider } from './types';
import type { PipelineTemplate } from './templates';

export const providerTypes = ['csv', 'excel', 'parquet', 'api', 'postgres', 'sqlserver', 'sqlite', 'oracle', 'mongodb', 'rabbitmq', 'kafka'] as const;
export type ProviderType = typeof providerTypes[number];

export interface ProviderInfo { label: string; blockType: string; canWrite: boolean; canTrigger?: boolean }
export type ProviderPluginCapability = 'rowSource' | 'startTrigger' | 'stopTrigger';
export interface ProviderPluginPropertiesProps {
  block: Block; inputSchema: Column[]; onChange: () => void; onDiscover: () => void;
  role?: 'read' | 'write' | 'reference';
}
export interface ProviderPluginKindFrontend {
  moduleId: string; kindId: string; label: string; blockType: string; configVersion: number;
  capabilities: ProviderPluginCapability[]; blockDefinition: Record<string, unknown>; schema: Column[];
  textProperties?: string[]; sensitiveProperties?: string[];
  templates?: PipelineTemplate[];
  compile(block: Block, action: 'read' | 'write' | 'reference'): { config: unknown };
  serialize(provider: Extract<DataProvider, { providerType: 'plugin' }>, action: 'read' | 'write'): Record<string, unknown>;
  Properties?: ComponentType<ProviderPluginPropertiesProps>;
}

const kinds = new Map<string, ProviderPluginKindFrontend>();
const keyOf = (moduleId: string, kindId: string) => `${moduleId}/${kindId}`;
const validId = (id: string) => /^[a-z0-9][a-z0-9.-]{0,127}$/.test(id);
export function registerProviderKind(kind: ProviderPluginKindFrontend) {
  const key = keyOf(kind.moduleId, kind.kindId);
  if (!validId(kind.moduleId) || !validId(kind.kindId) || kinds.has(key) ||
      [...kinds.values()].some(existing => existing.blockType === kind.blockType) ||
      !kind.blockType.startsWith('provider_') || kind.blockDefinition.type !== kind.blockType ||
       !Number.isInteger(kind.configVersion) || kind.configVersion < 1 || !kind.capabilities.includes('rowSource') || !kind.schema.length ||
        !Array.isArray(kind.textProperties) || !Array.isArray(kind.sensitiveProperties) ||
        [...kind.textProperties, ...kind.sensitiveProperties].some(name => !/^[A-Za-z][A-Za-z0-9_.-]{0,127}$/.test(name) || name.split('.').some(part => part === '*' || part === '[*]')) ||
       kind.sensitiveProperties.some(name => !kind.textProperties?.includes(name)))
    throw new Error(`Invalid or duplicate provider kind '${key}'.`);
  kinds.set(key, kind);
}
export const providerKinds = () => [...kinds.values()];
export const providerKind = (moduleId: string, kindId: string) => kinds.get(keyOf(moduleId, kindId));
export const providerKindForBlock = (blockType: string) => [...kinds.values()].find(kind => kind.blockType === blockType);

export const providers: Record<ProviderType, ProviderInfo> = {
  csv: { label: 'CSV', blockType: 'provider_csv', canWrite: true },
  excel: { label: 'Excel', blockType: 'provider_excel', canWrite: true },
  parquet: { label: 'Parquet', blockType: 'provider_parquet', canWrite: true },
  api: { label: 'API', blockType: 'provider_api', canWrite: true },
  postgres: { label: 'PostgreSQL', blockType: 'provider_postgres', canWrite: true },
  sqlserver: { label: 'SQL Server', blockType: 'provider_sqlserver', canWrite: true },
  sqlite: { label: 'SQLite', blockType: 'provider_sqlite', canWrite: true },
  oracle: { label: 'Oracle', blockType: 'provider_oracle', canWrite: true },
  mongodb: { label: 'MongoDB', blockType: 'provider_mongodb', canWrite: true },
  rabbitmq: { label: 'RabbitMQ', blockType: 'provider_rabbitmq', canWrite: true, canTrigger: true },
  kafka: { label: 'Kafka', blockType: 'provider_kafka', canWrite: true, canTrigger: true },
};

export const providerBlockTypes = () => [ ...providerTypes.map(type => providers[type].blockType), ...providerKinds().map(kind => kind.blockType) ];
export const isProviderType = (value: unknown): value is ProviderType => typeof value === 'string' && value in providers;
export const isProviderBlockType = (type: string) => providerBlockTypes().includes(type) || type === 'provider_plugin';
export const isTriggerProviderBlockType = (type: string, trigger?: 'start' | 'stop') => type === 'provider_plugin' ||
  providerTypes.some(provider => providers[provider].canTrigger && providers[provider].blockType === type) ||
  (kind => trigger === 'start' ? kind?.capabilities.includes('startTrigger') === true : trigger === 'stop'
    ? kind?.capabilities.includes('stopTrigger') === true
    : kind?.capabilities.some(capability => capability === 'startTrigger' || capability === 'stopTrigger') === true)(providerKindForBlock(type));
export const providerLabel = (type: ProviderType | string) => isProviderType(type) ? providers[type].label :
  providerKindForBlock(type)?.label ?? 'Unavailable plugin';
const writeLabels = providerTypes.filter(type => providers[type].canWrite).map(providerLabel);
export const writeSupportMessage = `Write supports ${writeLabels.slice(0, -1).join(', ')}, or ${writeLabels.at(-1)} providers.`;
