import { apiSection } from './api';
import { postgresSection } from './postgres';
import { mongoSection, oracleSection, sqlServerSection, sqliteSection } from './databases';
import { rabbitmqSection } from './rabbitmq';
import { kafkaSection } from './kafka';
import { groupAggregateSection } from './groupAggregate';
import { lookupSection } from './lookup';
import { joinSection } from './join';
import { triggerFileSection } from './triggerFile';
import { triggerRabbitmqSection } from './triggerRabbitmq';
import { csvSection } from './csv';
import { mapSection } from './map';
import { predicateColumnSection, predicateCompareSection, predicateNullSection, predicateLogicSection } from './predicates';
import { filterSection } from './filter';
import { validateRowsSection } from './validateRows';
import { readSection } from './read';

export const blockSections = [apiSection, postgresSection, sqlServerSection, sqliteSection, oracleSection, mongoSection, rabbitmqSection, kafkaSection, groupAggregateSection, lookupSection, joinSection,
  triggerFileSection, triggerRabbitmqSection, csvSection, mapSection, predicateColumnSection,
  predicateCompareSection, predicateNullSection, predicateLogicSection, filterSection, validateRowsSection, readSection];
