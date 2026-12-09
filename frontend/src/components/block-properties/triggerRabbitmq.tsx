import type * as Blockly from 'blockly/core';

export const triggerRabbitmqSection = {
  matches: (block: Blockly.Block) => block.type === 'trigger_reactiveStart' || block.type === 'trigger_reactiveStop',
  Component: TriggerRabbitmqSection,
};

function TriggerRabbitmqSection() {
  return <p className="muted">Connect a RabbitMQ or Kafka provider for control events. RabbitMQ Start requires a publisher message ID;
    Kafka Start deduplicates by topic, partition and offset.</p>;
}
