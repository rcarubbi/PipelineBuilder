import type * as Blockly from 'blockly/core';

export const triggerRabbitmqSection = {
  matches: (block: Blockly.Block) => block.type === 'trigger_rabbitmqStart' || block.type === 'trigger_rabbitmqStop',
  Component: TriggerRabbitmqSection,
};

function TriggerRabbitmqSection() {
  return <p className="muted">Connect a RabbitMQ provider to configure the broker. Each environment has its own control queue.
    Start requires a publisher message ID; redelivery is deduplicated per pipeline, trigger and environment.</p>;
}
