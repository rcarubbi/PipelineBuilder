import { readProviderSettings, updateProviderSetting } from '../../blockly/providerAuthoring';
import type * as Blockly from 'blockly/core';
import { ColumnEditor } from '../ColumnEditor';
import { VariableModeField } from '../VariableModeField';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { SwitchField } from '../ui/switch-field';
import { getBlockData, updateBlockData } from '../../blockly/blockData';
import type { SectionProps } from './types';

export const rabbitmqSection = {
  matches: (block: Blockly.Block) => block.type === 'provider_rabbitmq' || block.type === 'pipeline_write' && block.getInputTargetBlock('PROVIDER')?.type === 'provider_rabbitmq',
  Component: RabbitMqSection,
};

function RabbitMqSection({ block, onChange, providerOutput }: SectionProps) {
      const rabbitBlock = block.type === 'pipeline_write' ? block.getInputTargetBlock('PROVIDER')! : block;
      const triggerParent = rabbitBlock.getParent()?.type.startsWith('trigger_rabbitmq') ?? false;
      const rabbit = readProviderSettings(rabbitBlock, 'rabbitmq');
      const setRabbit = (name: string, value: unknown) => {
        updateProviderSetting(rabbitBlock, 'rabbitmq', name, value);
        onChange();
      };
      const text = (name: string, label: string, placeholder: string, fallback = '') => {
        const variableName = `${name}Variable`;
        return <VariableModeField key={name} label={label} variable={Boolean(rabbit[variableName])}
          variableValue={String(rabbit[variableName] ?? '')} placeholder={placeholder}
          onModeChange={mode => setRabbit(variableName, mode ? rabbit[variableName] || placeholder : '')}
          onVariableChange={value => setRabbit(variableName, value)}>
          <label className="field-control"><span className="visually-hidden">{label}</span>
            <Input value={String(rabbit[name] ?? fallback)} placeholder={placeholder}
              onChange={event => setRabbit(name, event.target.value)} /></label>
        </VariableModeField>;
      };
      return <>
        {text('host', 'Host', '${env.RABBITMQ_HOST}')}
        {text('port', 'Port', '${env.RABBITMQ_PORT}', '5672')}
        {text('username', 'Username', '${env.RABBITMQ_USERNAME}')}
        {text('password', 'Password secret reference', '${secret.RABBITMQ_PASSWORD}')}
        {text('virtualHost', 'Virtual host', '${env.RABBITMQ_VHOST}', '/')}
        <SwitchField label="Use TLS" checked={Boolean(rabbit.sslEnabled)}
          onCheckedChange={checked => setRabbit('sslEnabled', checked)} />
        {providerOutput ? <>
          {text('exchange', 'Existing exchange', '${env.RABBITMQ_EXCHANGE}')}
          {text('routingKey', 'Routing key', '${env.RABBITMQ_ROUTING_KEY}')}
          {!triggerParent && <SwitchField label="Publish update events" checked={Boolean(rabbit.publishUpdateEvents)}
            onCheckedChange={checked => setRabbit('publishUpdateEvents', checked)} />}
          <p className="muted">Publishes persistent JSON messages with publisher confirms.{!triggerParent &&
            ' Publish update events wraps running-aggregate rows in a versioned update envelope.'}</p>
        </> : <>
          {text('queue', triggerParent ? 'Control queue' : 'Existing queue', '${env.RABBITMQ_QUEUE}')}
          {!triggerParent && <>
            <label>Idle timeout (milliseconds)<Input aria-label="RabbitMQ idle timeout" type="number" min={1} max={3600000}
              value={Number(rabbit.idleTimeoutMilliseconds ?? 5000)}
              onChange={event => setRabbit('idleTimeoutMilliseconds', Number(event.target.value))} /></label>
            <label>Acknowledgment<Select aria-label="RabbitMQ acknowledgment mode"
              value={String(rabbit.acknowledgmentMode ?? 'AfterDownstreamCommit')}
              onChange={event => setRabbit('acknowledgmentMode', event.target.value)}>
              <option value="AfterDownstreamCommit">After downstream commit</option>
              <option value="OnReceipt">On receipt</option>
            </Select></label>
            <label>Invalid message<Select aria-label="RabbitMQ invalid message behavior"
              value={String(rabbit.invalidMessageBehavior ?? 'Fail')}
              onChange={event => setRabbit('invalidMessageBehavior', event.target.value)}>
              <option value="Fail">Fail execution</option>
              <option value="WarnAndSkip">Warn and skip</option>
            </Select></label>
            <p className="muted">Consumes messages from an existing queue. Invalid messages are rejected without requeue.</p>
            <ColumnEditor columns={getBlockData(rabbitBlock).schema ?? []} onChange={schema => {
              updateBlockData(rabbitBlock, { schema }); onChange();
            }} />
          </>}
        </>}
      </>;
}
