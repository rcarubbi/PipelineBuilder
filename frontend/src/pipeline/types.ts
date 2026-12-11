export const columnTypes = ['string', 'boolean', 'int64', 'decimal', 'double', 'date', 'timestamp'] as const;
type ColumnType = typeof columnTypes[number];
export interface Column {
  name: string; type: ColumnType; nullable: boolean; precision?: number; scale?: number;
  typeVariable?: string; nullableVariable?: string; precisionVariable?: string; scaleVariable?: string;
}
export interface Mapping { source: string; target: Column; format?: string | null }
interface JoinKey { leftColumn: string; rightColumn: string }
interface JoinColumn { source: string; target: Column }
export type AggregateOperation = 'Count' | 'Sum' | 'Min' | 'Max';
export interface Aggregation { operation: AggregateOperation; source?: string; target: Column }
export type ComparisonOperator = 'equal' | 'notEqual' | 'greater' | 'greaterOrEqual' | 'less' | 'lessOrEqual';
export type ReadCriterion =
  | { kind: 'row'; predicate: Predicate }
  | { kind: 'endOfInput' }
  | { kind: 'manualStop' }
  | { kind: 'logical'; operator: 'and' | 'or' | 'not'; children: ReadCriterion[] };
export type Predicate =
  | { kind: 'compare'; column: string; operator: ComparisonOperator; value: string; columnExpression?: TextExpression; valueExpression?: TextExpression; operatorVariable?: string }
  | { kind: 'null'; column: string; isNull: boolean; isNullVariable?: string }
  | { kind: 'logical'; operator: 'and' | 'or' | 'not'; children: Predicate[] };
export type TextExpression =
  | { kind: 'literal'; id: string; value: string }
  | { kind: 'concat'; id: string; left: TextExpression; right: TextExpression }
  | { kind: 'variable' | 'environment'; id: string; name: string }
  | { kind: 'utc'; id: string; format: string; formatExpression?: TextExpression }
  | { kind: 'secret'; id: string; name: string };
import type { ProviderType } from './providers';
export type DataProvider =
  | { providerType: 'csv'; id: string; path: string; pathExpression?: TextExpression; schema: Column[]; delimiter: string; delimiterExpression?: TextExpression; hasHeader: boolean; hasHeaderVariable?: string }
  | { providerType: 'excel'; id: string; path: string; pathExpression?: TextExpression; schema?: Column[]; sheet: string; sheetExpression?: TextExpression; hasHeader: boolean; hasHeaderVariable?: string }
  | { providerType: 'parquet'; id: string; path: string; pathExpression?: TextExpression; schema?: Column[] }
  | { providerType: 'api'; id: string; url: string; schema: Column[]; dataPath: string; method: string; format: string; authentication: string; username?: string; password?: string; token?: string; apiKeyName?: string; apiKey?: string; oauthTokenUrl?: string; clientId?: string; clientSecret?: string; scope?: string; nextPath?: string; useLinkHeader: boolean; useLinkHeaderVariable?: string; body?: string; headers?: Record<string, string>; batchSize?: number }
  | { providerType: 'postgres'; id: string; host: string; port: string; database: string; username: string; password: string; sslMode: string; query: string; schema: Column[]; writeMode?: 'Insert' | 'Upsert'; destination?: 'Direct' | 'Staging'; targetSchema?: string; targetTable?: string; conflictColumns?: string[] }
  | { providerType: 'sqlserver'; id: string; host: string; port: string; database: string; username: string; password: string; query: string; schema: Column[]; trustServerCertificate?: boolean; writeMode?: 'Insert' | 'Upsert'; destination?: 'Direct' | 'Staging'; targetSchema?: string; targetTable?: string; conflictColumns?: string[] }
  | { providerType: 'sqlite'; id: string; path: string; query: string; schema: Column[]; writeMode?: 'Insert' | 'Upsert'; destination?: 'Direct' | 'Staging'; targetTable?: string; conflictColumns?: string[] }
  | { providerType: 'oracle'; id: string; host: string; port: string; serviceName: string; username: string; password: string; query: string; schema: Column[]; disableTls?: boolean; writeMode?: 'Insert' | 'Upsert'; targetSchema?: string; targetTable?: string; conflictColumns?: string[] }
  | { providerType: 'mongodb'; id: string; connectionUri: string; database: string; collection: string; query: string; schema: Column[]; disableTls?: boolean; writeMode?: 'Insert' | 'Upsert'; keyColumns?: string[] }
  | { providerType: 'rabbitmq'; id: string; host: string; port: string; username: string; password: string; virtualHost: string; queue: string; exchange: string; routingKey: string; schema: Column[]; idleTimeoutMilliseconds?: number; acknowledgmentMode?: 'AfterDownstreamCommit' | 'OnReceipt'; invalidMessageBehavior?: 'Fail' | 'WarnAndSkip'; sslEnabled?: boolean; publishUpdateEvents?: boolean }
  | { providerType: 'kafka'; id: string; bootstrapServers: string; topic: string; groupId: string; schema: Column[]; securityProtocol?: string; saslMechanism?: string; username?: string; password?: string; initialOffset?: string; idleTimeoutMilliseconds?: number; acknowledgmentMode?: 'AfterDownstreamCommit' | 'OnReceipt'; invalidMessageBehavior?: 'Fail' | 'WarnAndSkip'; publishUpdateEvents?: boolean; keyColumn?: string | null }
  | { providerType: 'plugin'; id: string; moduleId: string; kindId: string; configVersion: number; config: unknown; schema: Column[] };
type BuiltinDataProvider = Exclude<DataProvider, { providerType: 'plugin' }>;
type _ProviderTypesMatch = [Exclude<ProviderType, BuiltinDataProvider['providerType']>, Exclude<BuiltinDataProvider['providerType'], ProviderType>] extends [never, never] ? true : never;
export const providerTypesMatch: _ProviderTypesMatch = true;
export type Step =
  | { type: 'read'; id: string; provider: DataProvider; criteria?: ReadCriterion; maxRecords?: number; batchSize?: number; maxBatchIntervalMilliseconds?: number }
  | { type: 'write'; id: string; provider: DataProvider }
  | { type: 'map'; id: string; mappings: Mapping[] }
  | { type: 'filter'; id: string; criteria: Predicate }
  | { type: 'validateRows'; id: string; rules: { name: string; criteria: Predicate }[]; onInvalid: 'Fail' | 'Skip' }
  | { type: 'groupAggregate'; id: string; groupBy: string[]; aggregations: Aggregation[]; maxGroups: number; mode?: 'wholeRun' | 'running' }
  | { type: 'lookup'; id: string; provider: DataProvider; key: string; lookupKey: string; columns: Mapping[]; onMissing: 'Fail' | 'Keep' | 'Skip' }
  | { type: 'join'; id: string; provider: DataProvider; keys: JoinKey[]; columns: JoinColumn[]; joinType: 'Inner' | 'Left' };
export interface Definition {
  formatVersion: 1; steps: Step[]; variables?: { name: string; value: TextExpression }[];
  environmentExpressions?: { environment: string; name: string; value: TextExpression }[];
}
export interface PipelineDocument {
  name: string;
  definition: Definition;
  workspace: Record<string, unknown>;
  environments: Record<string, Record<string, string>>;
  triggers?: PipelineTrigger[];
}
export type PipelineTrigger =
  | { id: string; type: 'schedule'; schedule: string; environments: string[] }
  | { id: string; type: 'file'; path: string; change: 'added' | 'updated'; environments: string[] }
  | { id: string; type: 'pipeline'; sourcePipelineId: string; sourceEnvironment: string; result: 'Success' | 'Error'; environments: string[] }
  | { id: string; type: 'reactiveStart'; provider: DataProvider; environments: string[] }
  | { id: string; type: 'reactiveStop'; provider: DataProvider; environments: string[] };
export interface SavedPipeline { id: string; revision: number; document: PipelineDocument }
export interface PipelineSecret { name: string; configured: boolean; referencedBy: string[] }
export interface PipelineSummary {
  id: string; name: string; revision: number; environments: string[];
  triggers?: PipelineTrigger[];
}
export interface PipelineList { pipelines: PipelineSummary[]; page: number; hasMore: boolean; totalCount: number }
export interface Analysis {
  issues: { blockId: string; message: string }[];
  schemas: { blockId: string; input: Column[]; output: Column[] }[];
}
interface StepExecutionLog {
  stepId: string; stepType: string; status: string; startedAt: string; finishedAt: string | null; error: string | null;
}
export interface Run {
  id: string; pipelineId: string; pipelineName?: string | null; revision: number; environment: string;
  status: 'Queued' | 'Running' | 'Succeeded' | 'Failed' | 'Cancelled' | 'Stopped' | 'Interrupted';
  rowsRead: number; rowsWritten: number; rowsRejected?: number; error: string | null; blockId: string | null;
  createdAt: string; startedAt: string | null; finishedAt: string | null; trigger: string; triggeredBy?: string | null;
  stepLogs?: StepExecutionLog[]; parentRunId?: string | null;
  stopState?: 'None' | 'Requested' | 'Completed';
}
export interface RunHistory { runs: Run[]; page: number; hasMore: boolean; totalCount: number; pipelineName?: string | null }
interface ScheduledPipeline { pipelineId: string; pipelineName: string; environment: string }
export interface Schedule {
  id: string; alias: string; cronExpression: string; isEnabled: boolean; revision: number;
  pipelines: ScheduledPipeline[]; nextRuns: string[];
}
export function inferSchemas(definition: Definition): Analysis['schemas'] {
  let current: Column[] = [];
  return definition.steps.map(step => {
    const input = current;
    if (step.type === 'read') current = step.provider.schema ?? [];
    if (step.type === 'map') current = step.mappings.map(m => m.target);
    if (step.type === 'groupAggregate') current = [
      ...step.groupBy.flatMap(name => { const column = current.find(c => c.name === name); return column ? [column] : []; }),
      ...step.aggregations.map(aggregation => aggregation.target),
    ];
    if (step.type === 'lookup') current = [...current, ...step.columns.map(mapping => mapping.target)];
    if (step.type === 'join') current = [...current, ...step.columns.map(column => column.target)];
    if (step.type === 'validateRows') { /* validation preserves schema */ }
    return { blockId: step.id, input, output: step.type === 'write' ? [] : current };
  });
}

