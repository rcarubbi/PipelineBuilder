import type * as Blockly from 'blockly/core';
import { readProviderSettings, updateProviderSetting } from '../../blockly/providerAuthoring';
import { getBlockData, updateBlockData } from '../../blockly/blockData';
import { ColumnEditor } from '../ColumnEditor';
import { VariableModeField } from '../VariableModeField';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { SwitchField } from '../ui/switch-field';
import type { SectionProps } from './types';

export const kafkaSection = {
  matches: (block: Blockly.Block) => block.type === 'provider_kafka' || block.type === 'pipeline_write' && block.getInputTargetBlock('PROVIDER')?.type === 'provider_kafka',
  Component: KafkaSection,
};

function KafkaSection({ block, onChange, providerOutput }: SectionProps) {
  const target = block.type === 'pipeline_write' ? block.getInputTargetBlock('PROVIDER')! : block;
  const control = target.getParent()?.type.startsWith('trigger_reactive') ?? false;
  const stopControl = target.getParent()?.type === 'trigger_reactiveStop';
  const settings = readProviderSettings(target, 'kafka');
  const set = (name: string, value: unknown) => { updateProviderSetting(target, 'kafka', name, value); onChange(); };
  const text = (name: string, label: string, placeholder: string) => <VariableModeField key={name} label={label}
    variable={Boolean(settings[`${name}Variable`])} variableValue={String(settings[`${name}Variable`] ?? '')} placeholder={placeholder}
    onModeChange={mode => set(`${name}Variable`, mode ? settings[`${name}Variable`] || placeholder : '')}
    onVariableChange={value => set(`${name}Variable`, value)}>
    <label className="field-control"><span className="visually-hidden">{label}</span>
      <Input value={String(settings[name] ?? '')} placeholder={placeholder} onChange={event => set(name, event.target.value)} /></label>
  </VariableModeField>;
  const select = (name: string, label: string, values: string[], fallback: string) =>
    <label>{label}<Select aria-label={`Kafka ${label.toLowerCase()}`} value={String(settings[name] ?? fallback)}
      onChange={event => set(name, event.target.value)}>{values.map(value => <option key={value} value={value}>{value}</option>)}</Select></label>;
  return <>
    {text('bootstrapServers', 'Bootstrap servers', '${env.KAFKA_BOOTSTRAP_SERVERS}')}
    {text('topic', 'Topic', '${env.KAFKA_TOPIC}')}
    {select('securityProtocol', 'Security protocol', ['Plaintext', 'Ssl', 'SaslPlaintext', 'SaslSsl'], 'Plaintext')}
    {String(settings.securityProtocol ?? 'Plaintext').startsWith('Sasl') && <>
      {select('saslMechanism', 'SASL mechanism', ['Plain', 'ScramSha256', 'ScramSha512'], 'Plain')}
      {text('username', 'Username', '${env.KAFKA_USERNAME}')}
      {text('password', 'Password secret reference', '${secret.KAFKA_PASSWORD}')}
    </>}
    {control ? <>
      {stopControl ? <p className="muted">Stop uses a unique group per run and receives new messages only.</p> : <>
        {text('groupId', 'Consumer group (optional)', '${env.KAFKA_GROUP_ID}')}
        {select('initialOffset', 'Initial offset', ['Latest', 'Earliest'], 'Latest')}
        <p className="muted">Leave the group empty to use an automatically generated control subscription group.</p>
      </>}
    </> : providerOutput ? <>
      {text('keyColumn', 'Key column', '${env.KAFKA_KEY_COLUMN}')}
      <SwitchField label="Publish update events" checked={Boolean(settings.publishUpdateEvents)}
        onCheckedChange={checked => set('publishUpdateEvents', checked)} />
    </> : <>
      {text('groupId', 'Consumer group', '${env.KAFKA_GROUP_ID}')}
      {select('initialOffset', 'Initial offset', ['Latest', 'Earliest'], 'Latest')}
      <label>Idle timeout (milliseconds)<Input aria-label="Kafka idle timeout" type="number" min={1} max={3600000}
        value={Number(settings.idleTimeoutMilliseconds ?? 5000)} onChange={event => set('idleTimeoutMilliseconds', Number(event.target.value))} /></label>
      {select('acknowledgmentMode', 'Acknowledgment mode', ['AfterDownstreamCommit', 'OnReceipt'], 'AfterDownstreamCommit')}
      {select('invalidMessageBehavior', 'Invalid message behavior', ['Fail', 'WarnAndSkip'], 'Fail')}
      <ColumnEditor columns={getBlockData(target).schema ?? []} onChange={schema => { updateBlockData(target, { schema }); onChange(); }} />
    </>}
  </>;
}
