import type { BlockDefinition } from './types';

export const legacyStepDefinitions: BlockDefinition[] = [
  { type: 'pipeline_csv', message0: 'CSV %1 delimiter %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' },
    { type: 'field_input', name: 'DELIMITER', text: ',' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], nextStatement: 'Pipeline', colour: 165, tooltip: 'Select this block to edit or discover its schema.' },
  { type: 'pipeline_parquet', message0: 'Write Parquet %1', args0: [{ type: 'input_value', name: 'PATH', check: 'String' }], previousStatement: 'Pipeline', colour: 20 },
  { type: 'pipeline_csvOutput', message0: 'Write CSV %1 delimiter %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' },
    { type: 'field_input', name: 'DELIMITER', text: ',' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], previousStatement: 'Pipeline', colour: 20 },
  { type: 'pipeline_parquetInput', message0: 'Read Parquet %1', args0: [{ type: 'input_value', name: 'PATH', check: 'String' }], nextStatement: 'Pipeline', colour: 165 },
  { type: 'pipeline_apiInput', message0: 'Fetch API', nextStatement: 'Pipeline', colour: 165, tooltip: 'Fetch JSON or XML data into rows.' },
  { type: 'pipeline_postgresInput', message0: 'Read PostgreSQL', nextStatement: 'Pipeline', colour: 165, tooltip: 'Read query results from an external PostgreSQL database.' },
  { type: 'pipeline_excelInput', message0: 'Read Excel %1 sheet %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' }, { type: 'field_input', name: 'SHEET', text: 'Sheet1' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], nextStatement: 'Pipeline', colour: 165 },
  { type: 'pipeline_excelOutput', message0: 'Write Excel %1 sheet %2 header %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' }, { type: 'field_input', name: 'SHEET', text: 'Sheet1' },
    { type: 'field_checkbox', name: 'HEADER', checked: true },
  ], previousStatement: 'Pipeline', colour: 20 },
];
