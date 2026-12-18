import { arrangeToolbarItems } from '@/components/documents/viewer/documentToolbar';
import type { ToolbarItem } from '@nutrient-sdk/viewer';
import { describe, expect, it } from 'vitest';

describe('documentToolbar', () => {
  it('appends the default toolbar item types in their configured order', () => {
    const result = arrangeToolbarItems([]);

    expect(result).toEqual([
      { type: 'line' },
      { type: 'arrow' },
      { type: 'rectangle' },
      { type: 'ellipse' },
      { type: 'polygon' },
      { type: 'cloudy-polygon' },
      { type: 'polyline' },
      { type: 'ink' },
      { type: 'highlighter' },
      { type: 'text-highlighter' },
      { type: 'ink-eraser' },
      { type: 'content-editor' },
      { type: 'search' },
      { type: 'export-pdf' },
    ]);
  });

  it('preserves existing items and inserts text-related defaults after text', () => {
    const items = [{ type: 'custom' }, { type: 'text' }] as ToolbarItem[];

    const result = arrangeToolbarItems(items);

    expect(result.slice(0, 2)).toEqual([{ type: 'custom' }, { type: 'text' }]);
  });

  it('does not duplicate items that already exist', () => {
    const result = arrangeToolbarItems([
      { type: 'line' },
      { type: 'search' },
    ] as ToolbarItem[]);

    expect(result.filter((item) => item.type === 'line')).toHaveLength(1);
    expect(result.filter((item) => item.type === 'search')).toHaveLength(1);
  });
});
