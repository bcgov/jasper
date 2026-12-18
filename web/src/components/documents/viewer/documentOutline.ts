import type NutrientViewer from '@nutrient-sdk/viewer';
import type { Instance } from '@nutrient-sdk/viewer';
import type { AnyPDFViewerStrategy } from '../strategies/PDFStrategyFactory';
import type {
  EmbeddedOutlineAwarePDFViewerStrategy,
  OutlineItem,
} from '../strategies/PDFViewerTypes';

function supportsEmbeddedOutline(
  strategy: AnyPDFViewerStrategy
): strategy is AnyPDFViewerStrategy &
  EmbeddedOutlineAwarePDFViewerStrategy<unknown, unknown> {
  return (
    typeof (strategy as { createOutlineWithEmbeddedOutline?: unknown })
      .createOutlineWithEmbeddedOutline === 'function'
  );
}

function convertOutlineListToItems(outlineList: any): OutlineItem[] {
  const outlineElements = Array.isArray(outlineList)
    ? outlineList
    : (outlineList?.toArray?.() ?? Array.from(outlineList ?? []));

  return outlineElements.map((element: any) =>
    convertOutlineElementToItem(element)
  );
}

function convertOutlineElementToItem(element: any): OutlineItem {
  if (!element || typeof element.title !== 'string') {
    throw new TypeError('Embedded outline element is malformed.');
  }

  const childItems = convertOutlineListToItems(element.children);
  const actionPageIndex = element.action?.pageIndex;

  return {
    title: element.title,
    pageIndex:
      typeof actionPageIndex === 'number' ? actionPageIndex : undefined,
    isExpanded: element.isExpanded,
    children: childItems.length > 0 ? childItems : undefined,
  };
}

async function getEmbeddedOutline(
  instance: Instance
): Promise<OutlineItem[] | undefined> {
  if (typeof instance.getDocumentOutline !== 'function') {
    console.warn(
      'Embedded outline API is unavailable; continuing without embedded outline.'
    );
    return undefined;
  }

  try {
    const embeddedOutline = await instance.getDocumentOutline();
    const outlineItems = convertOutlineListToItems(embeddedOutline);
    return outlineItems.length > 0 ? outlineItems : undefined;
  } catch (error) {
    console.warn(
      'Failed to extract embedded outline; continuing without embedded outline.',
      error
    );
    return undefined;
  }
}

function createOutlineElement(
  item: OutlineItem,
  nutrientViewer: typeof NutrientViewer
): InstanceType<typeof NutrientViewer.OutlineElement> {
  const baseElement = {
    title: item.title,
    action:
      item.pageIndex === undefined
        ? undefined
        : new nutrientViewer.Actions.GoToAction({ pageIndex: item.pageIndex }),
    isExpanded: true,
  };

  if (item.children?.length) {
    return new nutrientViewer.OutlineElement({
      ...baseElement,
      children: nutrientViewer.Immutable.List(
        item.children.map((child) =>
          createOutlineElement(child, nutrientViewer)
        )
      ),
    });
  }

  return new nutrientViewer.OutlineElement(baseElement);
}

export async function applyDocumentOutline(
  instance: Instance,
  strategy: AnyPDFViewerStrategy,
  nutrientViewer: typeof NutrientViewer,
  rawData: unknown,
  apiResponse: unknown
): Promise<void> {
  let outline: OutlineItem[];
  if (supportsEmbeddedOutline(strategy)) {
    const customOutline = strategy.createOutlineWithEmbeddedOutline(
      rawData,
      apiResponse,
      await getEmbeddedOutline(instance)
    );
    if (!customOutline?.length) {
      return;
    }
    outline = customOutline;
  } else {
    outline = strategy.createOutline(rawData, apiResponse) ?? [];
  }

  await instance.setDocumentOutline(
    nutrientViewer.Immutable.List(
      outline.map((item) => createOutlineElement(item, nutrientViewer))
    )
  );
}
