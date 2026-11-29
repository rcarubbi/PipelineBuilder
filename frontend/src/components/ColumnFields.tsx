import { columnTypes, type Column } from '../pipeline/types';
import { Input } from './ui/input';
import { Select } from './ui/select';
import { SwitchField } from './ui/switch-field';
import { VariableModeField } from './VariableModeField';

export function ColumnFields({ column, onChange, scaleMax, nameLabel = 'Name', typeLabel = 'Type' }: {
  column: Column; onChange: (changes: Partial<Column>) => void; scaleMax?: number; nameLabel?: string; typeLabel?: string;
}) {
  return <>
    <label>{nameLabel}<Input value={column.name} onChange={e => onChange({ name: e.target.value })} /></label>
    <VariableModeField label={typeLabel} variable={!!column.typeVariable} variableValue={column.typeVariable ?? ''} placeholder="${var.COLUMN_TYPE}"
      onModeChange={mode => onChange({ typeVariable: mode ? column.typeVariable || '${var.COLUMN_TYPE}' : '' })}
      onVariableChange={typeVariable => onChange({ typeVariable })}>
      <label className="field-control"><span className="visually-hidden">{typeLabel}</span><Select value={column.type} onChange={e => onChange({ type: e.target.value as Column['type'] })}>
        {columnTypes.map(type => <option key={type}>{type}</option>)}
      </Select></label>
    </VariableModeField>
    <VariableModeField label="Nullable" variable={!!column.nullableVariable} variableValue={column.nullableVariable ?? ''} placeholder="${env.NULLABLE}"
      onModeChange={mode => onChange({ nullableVariable: mode ? column.nullableVariable || '${env.NULLABLE}' : '' })}
      onVariableChange={nullableVariable => onChange({ nullableVariable })}>
      <SwitchField label="Nullable" checked={column.nullable} onCheckedChange={nullable => onChange({ nullable })} />
    </VariableModeField>
    {(column.type === 'decimal' || column.typeVariable) && <div className="pair">
      <VariableModeField label="Precision" variable={!!column.precisionVariable} variableValue={column.precisionVariable ?? ''} placeholder="${var.PRECISION}"
        onModeChange={mode => onChange({ precisionVariable: mode ? column.precisionVariable || '${var.PRECISION}' : '' })}
        onVariableChange={precisionVariable => onChange({ precisionVariable })}>
        <label className="field-control"><span className="visually-hidden">Precision</span><Input type="number" min="1" max="28" value={column.precision ?? 18}
          onChange={e => onChange({ precision: Number(e.target.value) })} /></label>
      </VariableModeField>
      <VariableModeField label="Scale" variable={!!column.scaleVariable} variableValue={column.scaleVariable ?? ''} placeholder="${var.SCALE}"
        onModeChange={mode => onChange({ scaleVariable: mode ? column.scaleVariable || '${var.SCALE}' : '' })}
        onVariableChange={scaleVariable => onChange({ scaleVariable })}>
        <label className="field-control"><span className="visually-hidden">Scale</span><Input type="number" min="0" max={scaleMax ?? column.precision ?? 18} value={column.scale ?? 2}
          onChange={e => onChange({ scale: Number(e.target.value) })} /></label>
      </VariableModeField>
    </div>}
  </>;
}
