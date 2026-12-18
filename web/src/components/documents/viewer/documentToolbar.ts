import type { ToolbarItem } from '@nutrient-sdk/viewer';

export function arrangeToolbarItems(allItems: ToolbarItem[]): ToolbarItem[] {
  const desiredTypes: ToolbarItem['type'][] = [
    'line',
    'arrow',
    'rectangle',
    'ellipse',
    'polygon',
    'cloudy-polygon',
    'polyline',
    'ink',
    'highlighter',
    'text-highlighter',
    'ink-eraser',
    'content-editor',
    'search',
    'export-pdf',
  ];

  const desiredTypeSet = new Set(desiredTypes);
  const desiredItems: ToolbarItem[] = desiredTypes.map(
    (type) => allItems.find((item) => item.type === type) ?? { type }
  );
  const remainingItems = allItems.filter(
    (item) => !desiredTypeSet.has(item.type)
  );
  const textIndex = remainingItems.findIndex((item) => item.type === 'text');
  const insertAt = textIndex === -1 ? remainingItems.length : textIndex + 1;

  return [
    ...remainingItems.slice(0, insertAt),
    ...desiredItems,
    ...remainingItems.slice(insertAt),
  ];
}
