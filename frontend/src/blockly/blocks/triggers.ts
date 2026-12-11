import type { BlockDefinition } from './types';

export const triggerBlockTypes = ['trigger_schedule', 'trigger_file', 'trigger_pipeline', 'trigger_reactiveStart', 'trigger_reactiveStop'];

export const triggerDefinitions: BlockDefinition[] = [
  { type: 'trigger_schedule', message0: 'When schedule %1 runs in environment %2', args0: [
    { type: 'field_dropdown', name: 'SCHEDULE', options: [['Select schedule', '']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_schedule_options', 'trigger_environment_options'], colour: 45, tooltip: 'Choose a saved schedule and target environment.' },
  { type: 'trigger_file', message0: 'When file %1 is %2 in environment %3', args0: [
    { type: 'input_value', name: 'PATH', check: 'String' },
    { type: 'field_dropdown', name: 'CHANGE', options: [['added', 'added'], ['updated', 'updated']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Watch a path in the backend input directory.' },
  { type: 'trigger_pipeline', message0: 'When pipeline %1 in environment %2 finishes with %3 in environment %4', args0: [
    { type: 'field_dropdown', name: 'SOURCE_PIPELINE', options: [['Select pipeline', '']] },
    { type: 'field_dropdown', name: 'SOURCE_ENVIRONMENT', options: [['Any environment', 'Any']] },
    { type: 'field_dropdown', name: 'RESULT', options: [['Success', 'Success'], ['Error', 'Error']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_pipeline_options', 'trigger_environment_options'], colour: 45, tooltip: 'Choose a source pipeline, source environment, and target environment.' },
  { type: 'trigger_reactiveStart', message0: 'When a Start event arrives in environment %1', args0: [
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], message1: 'using %1', args1: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }],
    extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Start a run when the connected reactive provider receives an event.' },
  { type: 'trigger_reactiveStop', message0: 'When a Stop event arrives in environment %1', args0: [
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], message1: 'using %1', args1: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }],
    extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Stop active runs when the connected reactive provider receives an event.' },
];
