import { DivisionEnum } from '@/types/common';
import { CourtListAppearance } from '@/types/courtlist';

export function getNoteLabels(appearance: CourtListAppearance) {
  const physicalFileId =
    appearance.courtDivisionCd === DivisionEnum.R
      ? appearance.justinNo
      : appearance.physicalFileId;
  if (
    !physicalFileId?.trim() ||
    !appearance.courtClassCd?.trim() ||
    !appearance.courtDivisionCd?.trim() ||
    !appearance.appearanceId?.trim()
  ) {
    return null;
  }
  return {
    physicalFileId,
    courtClassCd: appearance.courtClassCd,
    division: appearance.courtDivisionCd,
    appearanceId: appearance.appearanceId,
  };
}

export function getAppearanceKey(appearance: CourtListAppearance) {
  const fileId =
    appearance.courtDivisionCd === DivisionEnum.R
      ? appearance.justinNo
      : appearance.physicalFileId;
  return JSON.stringify([
    appearance.courtDivisionCd,
    appearance.courtClassCd,
    fileId,
    appearance.appearanceId,
  ]);
}
