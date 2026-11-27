import { formatDateTime } from './date';

it('formats a local date and time with day-month-year order', () => {
  expect(formatDateTime('2026-11-27T14:30:05')).toBe('27/11/2026, 14:30:05');
});
