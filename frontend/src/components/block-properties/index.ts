import { apiSection } from './api';
import { postgresSection } from './postgres';
import { rabbitmqSection } from './rabbitmq';
import { groupAggregateSection } from './groupAggregate';
import { lookupSection } from './lookup';
import { joinSection } from './join';

export const blockSections = [apiSection, postgresSection, rabbitmqSection, groupAggregateSection, lookupSection, joinSection];
