import type { LookupCode } from '@/types/common';
import { DateTime } from 'luxon';

export function orderReportingLabel(
  items: LookupCode[],
  value?: string | number | null
) {
  if (value == null) return '';
  return items.find((item) => item.code === value)?.shortDesc ?? value;
}

export function formatOrderReportingDateTime(timestamp?: string | null) {
  if (!timestamp) return '';
  const time = DateTime.fromISO(timestamp, { zone: 'UTC-7' });
  return time.isValid ? time.toFormat('dd-MMM-yyyy h:mm a') : '';
}
