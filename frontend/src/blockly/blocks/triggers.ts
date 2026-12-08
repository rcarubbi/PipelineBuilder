import type { BlockDefinition } from './types';

export const triggerBlockTypes = ['trigger_schedule', 'trigger_file', 'trigger_pipeline', 'trigger_rabbitmqStart', 'trigger_rabbitmqStop'];

export const triggerDefinitions: BlockDefinition[] = [
  { type: 'trigger_schedule', message0: 'When schedule %1 runs in environment %2', args0: [
    { type: 'field_dropdown', name: 'SCHEDULE', options: [['Select schedule', '']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_schedule_options', 'trigger_environment_options'], colour: 45, tooltip: 'Choose a saved schedule and target environment.' },
  { type: 'trigger_file', message0: 'When file %1 is %2 in environment %3', args0: [
    { type: 'field_input', name: 'PATH', text: '' },
    { type: 'field_dropdown', name: 'CHANGE', options: [['added', 'added'], ['updated', 'updated']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Watch a path in the backend input directory.' },
  { type: 'trigger_pipeline', message0: 'When pipeline %1 in environment %2 finishes with %3 in environment %4', args0: [
    { type: 'field_dropdown', name: 'SOURCE_PIPELINE', options: [['Select pipeline', '']] },
    { type: 'field_dropdown', name: 'SOURCE_ENVIRONMENT', options: [['Any environment', 'Any']] },
    { type: 'field_dropdown', name: 'RESULT', options: [['Success', 'Success'], ['Error', 'Error']] },
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], extensions: ['trigger_pipeline_options', 'trigger_environment_options'], colour: 45, tooltip: 'Choose a source pipeline, source environment, and target environment.' },
  { type: 'trigger_rabbitmqStart', message0: 'When RabbitMQ Start message arrives in environment %1', args0: [
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], message1: 'using %1', args1: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }],
    extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Listen on this environment’s control queue (the provider queue) and start one run per message ID.' },
  { type: 'trigger_rabbitmqStop', message0: 'When RabbitMQ Stop message arrives in environment %1', args0: [
    { type: 'field_dropdown', name: 'ENVIRONMENT', options: [['Select environment', '']] },
  ], message1: 'using %1', args1: [{ type: 'input_value', name: 'PROVIDER', check: 'DataProvider' }],
    extensions: ['trigger_environment_options'], colour: 45, tooltip: 'Bind the provider exchange and routing key while a run is active; a Stop message drains that run.' },
];
