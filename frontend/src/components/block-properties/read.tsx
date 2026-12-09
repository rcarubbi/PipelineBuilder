import type * as Blockly from 'blockly/core';
import { Input } from '../ui/input';
import type { SectionProps } from './types';

export const readSection = {
  matches: (block: Blockly.Block) => block.type === 'pipeline_read',
  Component: ReadSection,
};

function ReadSection({ configuration, data }: SectionProps) {
  return <>
    <p className="muted">Connect a criterion to “until”. End of input reads to the natural end (RabbitMQ: queue empty after its idle timeout);
      manual stop keeps a messaging read waiting and is valid for RabbitMQ and Kafka. A row condition stops before the first matching record.</p>
    <label>Maximum input records<Input aria-label="Maximum input records" type="number" min={0} step={1}
      value={Number(configuration.maxRecords ?? 0)} onChange={event => data({ maxRecords: Number(event.target.value) })} /></label>
    <p className="muted">Finite sources read to end of input. RabbitMQ and Kafka read until their idle timeout unless set to Until stopped.</p>
    <label>Batch size<Input aria-label="Read batch size" type="number" min={0} max={100000} step={1}
      value={Number(configuration.batchSize ?? 0)} onChange={event => data({ batchSize: Number(event.target.value) })} /></label>
    <label>Maximum flush interval (milliseconds)<Input aria-label="Maximum batch flush interval" type="number" min={1} max={3600000} step={1}
      value={Number(configuration.maxBatchIntervalMilliseconds ?? 1000)}
      disabled={Number(configuration.batchSize ?? 0) === 0}
      onChange={event => data({ maxBatchIntervalMilliseconds: Number(event.target.value) })} /></label>
    <p className="muted">0 batch size keeps the whole run as one batch. Downstream transforms inherit Read batch boundaries.</p>
  </>;
}
