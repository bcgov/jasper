import { CourtLevelEnum } from '@/types/common';

export const isProhibitedCourtLevel = (courtLevel?: string | null): boolean => {
  const code = courtLevel?.trim().toUpperCase();
  return code === CourtLevelEnum.S || code === CourtLevelEnum.A;
};
