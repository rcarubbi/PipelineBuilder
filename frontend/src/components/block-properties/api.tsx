import { apiReadDefaults, readProviderSettings, updateProviderSetting } from '../../blockly/providerAuthoring';
import type * as Blockly from 'blockly/core';
import { ColumnEditor } from '../ColumnEditor';
import { IconButton } from '../Icon';
import { VariableModeField } from '../VariableModeField';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { Textarea } from '../ui/textarea';
import { SwitchField } from '../ui/switch-field';
import { getBlockData, updateBlockData } from '../../blockly/blockData';
import type { SectionProps } from './types';

export const apiSection = {
  matches: (block: Blockly.Block) => block.type === 'provider_api' || block.type === 'pipeline_apiInput' || block.type === 'pipeline_write' && block.getInputTargetBlock('PROVIDER')?.type === 'provider_api',
  Component: ApiSection,
};

function ApiSection({ block, onChange, onDiscover, providerOutput }: SectionProps) {
      const apiBlock = block.type === 'pipeline_write' ? block.getInputTargetBlock('PROVIDER')! : block;
      const apiConfiguration = getBlockData(apiBlock);
      const api = readProviderSettings(apiBlock, 'api');
      const dataPaths = Array.isArray(api.dataPaths) ? api.dataPaths as string[] : [];
      const setApi = (name: string, value: unknown) => {
        updateProviderSetting(apiBlock, 'api', name, value);
        onChange();
      };
      const text = (name: string, label: string, placeholder = '') => <label>{label}<Input value={String(api[name] ?? '')} placeholder={placeholder} onChange={e => setApi(name, e.target.value)} /></label>;
      return <>
        {text('url', 'URL', 'https://example.com/api/items')}
        {providerOutput ? <>
          <label>Write method<Select aria-label="API write method" value={String(api.writeMethod ?? 'POST')} onChange={e => setApi('writeMethod', e.target.value)}>
            <option>POST</option><option>PUT</option><option>PATCH</option>
          </Select></label>
          <label>Batch size<Input aria-label="API batch size" type="number" min={0} max={1024} step={1} value={Number(api.batchSize ?? 0)}
            onChange={e => setApi('batchSize', Number(e.target.value))} /></label>
          <p className="muted">0 sends one JSON object per request. Positive values send JSON arrays, up to 1024 rows and 1 MiB per request. A failed request stops the run; accepted rows cannot be rolled back and a run retry may resend them.</p>
        </> : <>
          <VariableModeField label="Method" variable={!!api.methodVariable} variableValue={String(api.methodVariable ?? '')} placeholder="${var.METHOD}"
            onModeChange={mode => { if (mode && !api.methodVariable) setApi('methodVariable', '${var.METHOD}'); else if (!mode) setApi('methodVariable', ''); }}
            onVariableChange={value => setApi('methodVariable', value)}>
            <label className="field-control"><span className="visually-hidden">Method</span><Select value={String(api.method ?? apiReadDefaults.method)} onChange={e => setApi('method', e.target.value)}><option>GET</option><option>POST</option></Select></label>
          </VariableModeField>
          <VariableModeField label="Response format" variable={!!api.formatVariable} variableValue={String(api.formatVariable ?? '')} placeholder="${var.FORMAT}"
            onModeChange={mode => { if (mode && !api.formatVariable) setApi('formatVariable', '${var.FORMAT}'); else if (!mode) setApi('formatVariable', ''); }}
            onVariableChange={value => setApi('formatVariable', value)}>
            <label className="field-control"><span className="visually-hidden">Response format</span><Select value={String(api.format ?? apiReadDefaults.format)} onChange={e => setApi('format', e.target.value)}><option value="auto">Auto (Content-Type)</option><option value="json">JSON</option><option value="xml">XML</option></Select></label>
          </VariableModeField>
          <label>Rows path<Select aria-label="Discovered response paths" value={String(api.dataPath ?? '')} onChange={e => {
            setApi('dataPath', e.target.value);
            onDiscover();
          }}>
            <option value="">Response root</option>
            {dataPaths.map(path => <option key={path} value={path}>{path.replace(/[./]/g, ' › ')}</option>)}
            {Boolean(api.dataPath) && !dataPaths.includes(String(api.dataPath)) &&
              <option value={String(api.dataPath)}>{String(api.dataPath).replace(/[./]/g, ' › ')}</option>}
          </Select></label>
          {text('dataPath', 'Custom JSON/XML path')}
          {text('body', 'POST body (JSON)')}
        </>}
        <label>Custom headers (JSON object)<Textarea value={JSON.stringify(api.headers ?? {})} onChange={e => {
          try { setApi('headers', JSON.parse(e.target.value)); } catch { /* Keep the last valid serialized header map. */ }
        }} /></label>
        <VariableModeField label="Authentication" variable={!!api.authenticationVariable} variableValue={String(api.authenticationVariable ?? '')} placeholder="${var.AUTH_MODE}"
          onModeChange={mode => { if (mode && !api.authenticationVariable) setApi('authenticationVariable', '${var.AUTH_MODE}'); else if (!mode) setApi('authenticationVariable', ''); }}
          onVariableChange={value => setApi('authenticationVariable', value)}>
          <label className="field-control"><span className="visually-hidden">Authentication</span><Select value={String(api.authentication ?? apiReadDefaults.authentication)} onChange={e => setApi('authentication', e.target.value)}><option value="none">None</option><option value="basic">Basic</option><option value="bearer">Bearer</option><option value="apiKey">API key header</option><option value="oauth2">OAuth 2.0 Client Credentials</option></Select></label>
        </VariableModeField>
        {(api.authentication === 'basic' || api.authenticationVariable) && <>{text('username', 'Username')}{text('password', 'Password', '${secret.NAME}')}</>}
        {(api.authentication === 'bearer' || api.authenticationVariable) && text('token', 'Bearer token', '${secret.NAME}')}
        {(api.authentication === 'apiKey' || api.authenticationVariable) && <>{text('apiKeyName', 'API key header')}{text('apiKey', 'API key', '${secret.NAME}')}</>}
        {(api.authentication === 'oauth2' || api.authenticationVariable) && <>{text('oauthTokenUrl', 'Token URL')}{text('clientId', 'Client ID')}{text('clientSecret', 'Client secret', '${secret.NAME}')}{text('scope', 'Scope (optional)')}</>}
        {!providerOutput && <>
          {text('nextPath', 'HATEOAS next path (optional)')}
          <VariableModeField label="Link rel=next header" variable={!!api.useLinkHeaderVariable} variableValue={String(api.useLinkHeaderVariable ?? '')} placeholder="${env.USE_LINK_HEADER}"
            onModeChange={mode => { if (mode && !api.useLinkHeaderVariable) setApi('useLinkHeaderVariable', '${env.USE_LINK_HEADER}'); else if (!mode) setApi('useLinkHeaderVariable', ''); }}
            onVariableChange={value => setApi('useLinkHeaderVariable', value)}>
            <SwitchField label='Use Link rel="next" header' checked={Boolean(api.useLinkHeader)} onCheckedChange={checked => setApi('useLinkHeader', checked)} />
          </VariableModeField>
          <IconButton icon="search" label="Fetch sample and discover schema" onClick={onDiscover} />
          <ColumnEditor columns={apiConfiguration.schema ?? []} onChange={schema => {
            updateBlockData(apiBlock, { schema });
            onChange();
          }} />
        </>}
      </>;
}
