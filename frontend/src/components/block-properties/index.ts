import { apiSection } from './api';
import { postgresSection } from './postgres';
import { rabbitmqSection } from './rabbitmq';
import { groupAggregateSection } from './groupAggregate';
import { lookupSection } from './lookup';
import { joinSection } from './join';
import { triggerFileSection } from './triggerFile';
import { triggerRabbitmqSection } from './triggerRabbitmq';
import { csvOutputSection, csvSection } from './csv';
import { mapSection } from './map';
import { predicateColumnSection, predicateCompareSection, predicateNullSection, predicateLogicSection } from './predicates';
import { filterSection } from './filter';
import { validateRowsSection } from './validateRows';
import { readSection } from './read';

export const blockSections = [apiSection, postgresSection, rabbitmqSection, groupAggregateSection, lookupSection, joinSection,
  triggerFileSection, triggerRabbitmqSection, csvOutputSection, csvSection, mapSection, predicateColumnSection,
  predicateCompareSection, predicateNullSection, predicateLogicSection, filterSection, validateRowsSection, readSection];
