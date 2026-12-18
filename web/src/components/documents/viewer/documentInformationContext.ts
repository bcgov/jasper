import type { AnyPDFViewerStrategy } from '../strategies/PDFStrategyFactory';
import type { PDFViewerInformationContext } from '../strategies/PDFViewerTypes';

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null;

const getString = (value: unknown): string | undefined =>
  typeof value === 'string' && value.length > 0 ? value : undefined;

function getKnownRawItems(rawData: unknown): unknown[] {
  if (Array.isArray(rawData)) {
    return rawData;
  }

  if (!isRecord(rawData)) {
    return [];
  }

  return Object.values(rawData).flatMap((value) => {
    if (Array.isArray(value)) {
      return value;
    }
    if (!isRecord(value)) {
      return [];
    }
    return Object.values(value).flatMap((nestedValue) =>
      Array.isArray(nestedValue) ? nestedValue : []
    );
  });
}

function resolveInformationContextFromItem(
  item: unknown
): PDFViewerInformationContext | undefined {
  if (!isRecord(item)) {
    return undefined;
  }

  const physicalFileId = getString(item.physicalFileId);
  const request = item.request;
  const requestData = isRecord(request) ? request.data : undefined;
  if (physicalFileId && isRecord(requestData)) {
    return {
      physicalFileId,
      isCriminal: requestData.isCriminal === true,
    };
  }

  const appearance = item.appearance;
  if (isRecord(appearance)) {
    const appearanceFileId =
      physicalFileId || getString(appearance.physicalFileId);
    if (appearanceFileId) {
      return {
        physicalFileId: appearanceFileId,
        isCriminal: true,
      };
    }
  }

  const labels = item.labels;
  if (physicalFileId && isRecord(labels)) {
    return {
      physicalFileId,
      isCriminal: getString(labels.isCriminal)?.toLowerCase() === 'true',
    };
  }
  return undefined;
}

export function resolveDocumentInformationContext(
  strategy: AnyPDFViewerStrategy,
  rawData: unknown
): PDFViewerInformationContext | undefined {
  const strategyContext = strategy.resolveInformationContext?.(rawData);
  if (strategyContext) {
    return strategyContext;
  }

  for (const item of getKnownRawItems(rawData)) {
    const itemContext = resolveInformationContextFromItem(item);
    if (itemContext) {
      return itemContext;
    }
  }
  return undefined;
}
