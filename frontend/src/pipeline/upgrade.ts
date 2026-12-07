import type { Definition, DefinitionV2, Step, V2Step } from './types';

export function upgradeDefinition(definition: Definition): DefinitionV2 {
  if (definition.formatVersion === 2) return definition as DefinitionV2;
  const ids = new Set(definition.steps.map(step => step.id));
  const providerId = (id: string) => {
    let provider = `${id}-provider`;
    let suffix = 1;
    while (ids.has(provider)) provider = `${id}-provider-${suffix++}`;
    ids.add(provider);
    return provider;
  };
  const steps = definition.steps.map((step): Step => {
    switch (step.type) {
      case 'csv': return { type: 'read', id: step.id, criteria: { kind: 'endOfInput' }, provider: { providerType: 'csv', id: providerId(step.id), path: step.path, ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}), schema: step.schema, delimiter: step.delimiter, hasHeader: step.hasHeader, ...(step.hasHeaderVariable ? { hasHeaderVariable: step.hasHeaderVariable } : {}) } };
      case 'parquetInput': return { type: 'read', id: step.id, criteria: { kind: 'endOfInput' }, provider: { providerType: 'parquet', id: providerId(step.id), path: step.path, ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}), schema: step.schema } };
      case 'excelInput': return { type: 'read', id: step.id, criteria: { kind: 'endOfInput' }, provider: { providerType: 'excel', id: providerId(step.id), path: step.path, ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}), schema: step.schema, sheet: step.sheet, hasHeader: step.hasHeader, ...(step.hasHeaderVariable ? { hasHeaderVariable: step.hasHeaderVariable } : {}) } };
      case 'apiInput': return { type: 'read', id: step.id, criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'api', id: providerId(step.id), url: step.url, schema: step.schema, dataPath: step.dataPath,
        method: step.method, format: step.format, authentication: step.authentication, username: step.username ?? '',
        password: step.password ?? '', token: step.token ?? '', apiKeyName: step.apiKeyName ?? '', apiKey: step.apiKey ?? '',
        oauthTokenUrl: step.oauthTokenUrl ?? '', clientId: step.clientId ?? '', clientSecret: step.clientSecret ?? '',
        scope: step.scope ?? '', nextPath: step.nextPath ?? '', useLinkHeader: step.useLinkHeader,
        ...(step.useLinkHeaderVariable ? { useLinkHeaderVariable: step.useLinkHeaderVariable } : {}),
        body: step.body ?? '', headers: step.headers ?? {},
      } };
      case 'postgresInput': return { type: 'read', id: step.id, criteria: { kind: 'endOfInput' }, provider: {
        providerType: 'postgres', id: providerId(step.id), host: step.host, port: step.port, database: step.database,
        username: step.username, password: step.password, sslMode: step.sslMode, query: step.query, schema: step.schema,
      } };
      case 'parquet': return { type: 'write', id: step.id, provider: { providerType: 'parquet', id: providerId(step.id), path: step.path, ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}) } };
      case 'csvOutput': return { type: 'write', id: step.id, provider: { providerType: 'csv', id: providerId(step.id), path: step.path, ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}), schema: [], delimiter: step.delimiter, hasHeader: step.hasHeader, ...(step.hasHeaderVariable ? { hasHeaderVariable: step.hasHeaderVariable } : {}) } };
      case 'excelOutput': return { type: 'write', id: step.id, provider: { providerType: 'excel', id: providerId(step.id), path: step.path, ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}), sheet: step.sheet, hasHeader: step.hasHeader, ...(step.hasHeaderVariable ? { hasHeaderVariable: step.hasHeaderVariable } : {}) } };
      case 'lookup': return { type: 'lookup', id: step.id, key: step.key, lookupKey: step.lookupKey, columns: step.columns, onMissing: step.onMissing,
        provider: step.provider ?? { providerType: 'csv', id: providerId(step.id), path: step.path ?? '', ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}), schema: step.schema ?? [], delimiter: step.delimiter ?? ',', hasHeader: true } };
      case 'join': return { type: 'join', id: step.id, keys: step.keys, columns: step.columns, joinType: step.joinType,
        provider: step.provider ?? (step.format === 'parquet'
          ? { providerType: 'parquet', id: providerId(step.id), path: step.path ?? '', ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}), schema: step.rightSchema }
          : { providerType: 'csv', id: providerId(step.id), path: step.path ?? '', ...(step.pathExpression ? { pathExpression: step.pathExpression } : {}), schema: step.rightSchema ?? [], delimiter: step.delimiter ?? ',', hasHeader: step.hasHeader !== false }) };
      default: return step;
    }
  });
  return { ...definition, formatVersion: 2, steps: steps as V2Step[] };
}
