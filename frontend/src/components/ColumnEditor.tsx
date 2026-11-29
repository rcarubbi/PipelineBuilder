import type { Column } from '../pipeline/types';
import { IconButton } from './Icon';
import { ColumnFields } from './ColumnFields';

export function ColumnEditor({ columns, onChange }: { columns: Column[]; onChange: (columns: Column[]) => void }) {
  function update(index: number, changes: Partial<Column>) { onChange(columns.map((c, i) => i === index ? { ...c, ...changes } : c)); }
  return <div className="column-editor">
    {columns.map((column, index) => <fieldset key={index}>
      <legend>Column {index + 1}</legend>
      <ColumnFields column={column} onChange={changes => update(index, changes)} />
      <IconButton icon="trash" label={`Remove column ${index + 1}`} onClick={() => onChange(columns.filter((_, i) => i !== index))} />
    </fieldset>)}
    <IconButton icon="add" label="Add column" onClick={() => onChange([...columns, { name: `column${columns.length + 1}`, type: 'string', nullable: false }])} />
  </div>;
}
