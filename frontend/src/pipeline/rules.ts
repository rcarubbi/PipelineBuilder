import type { ReadCriterion, Step, DataProvider } from './types';

// Frontend copy for immediate designer feedback; the backend Domain is authoritative.
const hasCriterion = (candidate: ReadCriterion | undefined, kind: ReadCriterion['kind']): boolean =>
  candidate !== undefined && (candidate.kind === kind ||
    (candidate.kind === 'logical' && candidate.children.some(child => hasCriterion(child, kind))));

export function validateRunningAggregation(steps: Step[]) {
  const read = steps[0];
  const write = steps.at(-1);
  const continuous = (criterion: ReadCriterion | undefined) => hasCriterion(criterion, 'manualStop') && !hasCriterion(criterion, 'endOfInput');
  if (read.type === 'read' && hasCriterion(read.criteria, 'manualStop') && !['rabbitmq', 'kafka'].includes(read.provider.providerType))
    throw new Error('Manual stop is valid only for messaging providers such as RabbitMQ.');
  const readIsContinuous = read.type === 'read' && continuous(read.criteria);
  if (steps.some(step => step.type === 'groupAggregate') && read.type === 'read' && (read.provider.providerType === 'rabbitmq' || read.provider.providerType === 'kafka')) {
    const label = read.provider.providerType === 'kafka' ? 'Kafka' : 'RabbitMQ';
    if (!read.maxRecords) throw new Error(`${label} grouping requires a hard source record limit.`);
    if (readIsContinuous) throw new Error(`${label} grouping cannot use a manual-stop-only read.`);
  }
  for (const [index, step] of steps.entries()) {
    if (step.type !== 'groupAggregate') continue;
    if (step.mode !== 'running') {
      if (readIsContinuous)
        throw new Error('Whole-run aggregation cannot finish on a manual-stop-only read; choose Running aggregation.');
      if (read.type === 'read' && (read.provider.providerType === 'rabbitmq' || read.provider.providerType === 'kafka') && read.provider.acknowledgmentMode !== 'OnReceipt')
        throw new Error(`Whole-run aggregation on ${read.provider.providerType === 'kafka' ? 'Kafka' : 'RabbitMQ'} requires On receipt acknowledgments.`);
      continue;
    }
    if (read.type !== 'read' || !read.batchSize) throw new Error('Running aggregation requires Read batching.');
    if (index !== steps.length - 2 || write?.type !== 'write') throw new Error('Running aggregation must feed Write directly.');
    const provider = write.provider;
    if (provider.providerType === 'api') throw new Error('Running aggregation does not support API output.');
    if ((provider.providerType === 'rabbitmq' || provider.providerType === 'kafka') && !provider.publishUpdateEvents)
      throw new Error(`Enable Publish update events for ${provider.providerType === 'kafka' ? 'Kafka' : 'RabbitMQ'} running aggregation.`);
    if ((provider.providerType === 'postgres' || provider.providerType === 'sqlserver' || provider.providerType === 'sqlite' ||
      provider.providerType === 'oracle' || provider.providerType === 'mongodb') && provider.writeMode !== 'Upsert')
      throw new Error(`${provider.providerType === 'postgres' ? 'PostgreSQL' : provider.providerType} running aggregation requires Upsert output.`);
  }
}

export function validateRabbitTrigger(kind: 'start' | 'stop', provider: DataProvider) {
  if (provider.providerType !== 'rabbitmq') throw new Error('RabbitMQ triggers require a RabbitMQ provider.');
  if (kind === 'start' && !provider.queue)
    throw new Error('Set the control queue on the RabbitMQ provider for every Start trigger.');
  if (kind === 'stop' && (!provider.exchange || !provider.routingKey))
    throw new Error('Set the exchange and routing key on the RabbitMQ provider for every Stop trigger.');
}
