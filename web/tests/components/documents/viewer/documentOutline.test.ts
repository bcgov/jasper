import type { OutlineItem } from '@/components/documents/strategies/PDFViewerTypes';
import { applyDocumentOutline } from '@/components/documents/viewer/documentOutline';
import { describe, expect, it, vi } from 'vitest';

const createNutrientViewer = () => ({
  Font: class {},
  Actions: {
    GoToAction: class {
      constructor(public readonly config: unknown) {}
    },
  },
  OutlineElement: class {
    constructor(public readonly config: unknown) {}
  },
  Immutable: {
    List: (items: unknown[]) => items,
  },
});

const createInstance = () => ({
  getDocumentOutline: vi.fn(),
  setDocumentOutline: vi.fn(),
});

const createStrategy = (outline?: OutlineItem[]) => ({
  createOutline: vi.fn(() => outline),
  createOutlineWithEmbeddedOutline: undefined,
});

describe('documentOutline', () => {
  it('clears the outline when a strategy returns no custom outline', async () => {
    const instance = createInstance();

    await applyDocumentOutline(
      instance as never,
      createStrategy() as never,
      createNutrientViewer() as never,
      {},
      {}
    );

    expect(instance.setDocumentOutline).toHaveBeenCalledWith([]);
  });

  it('does not read an embedded outline for strategies without embedded support', async () => {
    const instance = createInstance();
    const outline = [{ title: 'Normal outline', pageIndex: 0 }];
    const strategy = createStrategy(outline);

    await applyDocumentOutline(
      instance as never,
      strategy as never,
      createNutrientViewer() as never,
      {},
      {}
    );

    expect(instance.getDocumentOutline).not.toHaveBeenCalled();
    expect(strategy.createOutline).toHaveBeenCalledWith({}, {});
  });

  it('expands every level of a generated outline', async () => {
    const instance = createInstance();
    const outline = [
      {
        title: 'Level one',
        children: [
          {
            title: 'Level two',
            children: [{ title: 'Level three', pageIndex: 2 }],
          },
        ],
      },
    ];

    await applyDocumentOutline(
      instance as never,
      createStrategy(outline) as never,
      createNutrientViewer() as never,
      {},
      {}
    );

    const result = instance.setDocumentOutline.mock.calls[0][0] as Array<{
      config: {
        isExpanded: boolean;
        children: Array<{
          config: {
            isExpanded: boolean;
            children: Array<{ config: { isExpanded: boolean } }>;
          };
        }>;
      };
    }>;
    expect(result[0].config.isExpanded).toBe(true);
    expect(result[0].config.children[0].config.isExpanded).toBe(true);
    expect(
      result[0].config.children[0].config.children[0].config.isExpanded
    ).toBe(true);
  });

  it('passes converted embedded outline items to the strategy', async () => {
    const instance = createInstance();
    instance.getDocumentOutline.mockResolvedValue([
      {
        title: 'Existing item',
        isExpanded: false,
        action: { pageIndex: 2 },
        children: [],
      },
    ]);
    const createOutlineWithEmbeddedOutline = vi.fn(
      (_rawData, _apiResponse, embeddedOutline) => embeddedOutline
    );

    await applyDocumentOutline(
      instance as never,
      {
        createOutline: vi.fn(),
        createOutlineWithEmbeddedOutline,
      } as never,
      createNutrientViewer() as never,
      { document: true },
      { base64Pdf: 'pdf' }
    );

    expect(createOutlineWithEmbeddedOutline).toHaveBeenCalledWith(
      { document: true },
      { base64Pdf: 'pdf' },
      [
        {
          title: 'Existing item',
          pageIndex: 2,
          isExpanded: false,
          children: undefined,
        },
      ]
    );
  });

  it('does not set an outline when an embedded-aware strategy returns none', async () => {
    const instance = createInstance();
    instance.getDocumentOutline.mockResolvedValue([]);

    await applyDocumentOutline(
      instance as never,
      {
        createOutline: vi.fn(),
        createOutlineWithEmbeddedOutline: vi.fn(() => undefined),
      } as never,
      createNutrientViewer() as never,
      {},
      {}
    );

    expect(instance.setDocumentOutline).not.toHaveBeenCalled();
  });

  it('continues without an embedded outline when extraction fails', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const instance = createInstance();
    const extractionError = new Error('outline load failed');
    instance.getDocumentOutline.mockRejectedValue(extractionError);
    const createOutlineWithEmbeddedOutline = vi.fn(() => undefined);

    await applyDocumentOutline(
      instance as never,
      {
        createOutline: vi.fn(),
        createOutlineWithEmbeddedOutline,
      } as never,
      createNutrientViewer() as never,
      {},
      {}
    );

    expect(createOutlineWithEmbeddedOutline).toHaveBeenCalledWith(
      {},
      {},
      undefined
    );
    expect(warn).toHaveBeenCalledWith(
      'Failed to extract embedded outline; continuing without embedded outline.',
      extractionError
    );
    warn.mockRestore();
  });

  it('treats malformed embedded outline data as unavailable', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const instance = createInstance();
    instance.getDocumentOutline.mockResolvedValue([{ title: 123 }]);
    const createOutlineWithEmbeddedOutline = vi.fn(() => undefined);

    await applyDocumentOutline(
      instance as never,
      {
        createOutline: vi.fn(),
        createOutlineWithEmbeddedOutline,
      } as never,
      createNutrientViewer() as never,
      {},
      {}
    );

    expect(createOutlineWithEmbeddedOutline).toHaveBeenCalledWith(
      {},
      {},
      undefined
    );
    expect(warn).toHaveBeenCalledWith(
      'Failed to extract embedded outline; continuing without embedded outline.',
      expect.any(TypeError)
    );
    warn.mockRestore();
  });
});
