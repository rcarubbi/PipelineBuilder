export const providerTypes = ['csv', 'excel', 'parquet', 'api', 'postgres', 'sqlserver', 'sqlite', 'oracle', 'mongodb', 'rabbitmq', 'kafka'] as const;
export type ProviderType = typeof providerTypes[number];

interface ProviderInfo { label: string; blockType: `provider_${ProviderType}`; canWrite: boolean; canTrigger?: boolean }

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

export const providerBlockTypes = providerTypes.map(type => providers[type].blockType);
export const isProviderType = (value: unknown): value is ProviderType => typeof value === 'string' && value in providers;
export const isProviderBlockType = (type: string) => (providerBlockTypes as string[]).includes(type);
export const isTriggerProviderBlockType = (type: string) => providerTypes.some(provider => providers[provider].canTrigger && providers[provider].blockType === type);
export const providerLabel = (type: ProviderType) => providers[type].label;
const writeLabels = providerTypes.filter(type => providers[type].canWrite).map(providerLabel);
export const writeSupportMessage = `Write supports ${writeLabels.slice(0, -1).join(', ')}, or ${writeLabels.at(-1)} providers.`;
