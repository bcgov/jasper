import {
  contentEditingFontMatcher,
  createContentEditingFallbackFonts,
} from '@/components/documents/viewer/documentViewerFonts';
import { describe, expect, it, vi } from 'vitest';

describe('documentViewerFonts', () => {
  it('creates the Work Sans fallback font configuration', () => {
    const fontInstances: unknown[] = [];
    const nutrientViewer = {
      Font: class {
        constructor(public readonly config: unknown) {
          fontInstances.push(this);
        }
      },
    };

    const fonts = createContentEditingFallbackFonts(nutrientViewer as never);

    expect(fonts).toHaveLength(1);
    expect(fonts[0]).toBe(fontInstances[0]);
    expect((fonts[0] as unknown as { config: unknown }).config).toEqual(
      expect.objectContaining({ name: 'WorkSans-Medium.ttf' })
    );
  });

  it('loads a fallback font from the styles directory', async () => {
    const nutrientViewer = {
      Font: class {
        constructor(public readonly config: unknown) {
          Object.assign(this, config);
        }
      },
    };
    const fetchMock = vi
      .spyOn(globalThis, 'fetch')
      .mockResolvedValue(new Response(new Blob(['font']), { status: 200 }));
    const fonts = createContentEditingFallbackFonts(nutrientViewer as never);
    const callback = (
      fonts[0] as unknown as {
        config: { callback: (name: string) => Promise<Blob> };
      }
    ).config.callback;

    await callback('WorkSans-Medium.ttf');

    expect(fetchMock).toHaveBeenCalledWith(
      expect.stringContaining('styles/WorkSans-Medium.ttf')
    );
    fetchMock.mockRestore();
  });

  it('matches subset fonts to an available Work Sans family', () => {
    const workSans = { family: 'Work Sans', name: 'Work Sans', size: 12 };

    const result = contentEditingFontMatcher(
      'CustomFont',
      {
        subsetInfo: { demangledName: 'CustomFont' },
        name: 'SubsetFont',
        fontSize: 12,
      },
      [workSans]
    );

    expect(result).toEqual({ font: workSans, size: 12 });
  });

  it('matches Arial to an available Work Sans family', () => {
    const workSans = { family: 'Work Sans', name: 'Work Sans', size: 14 };

    const result = contentEditingFontMatcher(
      'Arial',
      { name: 'Arial', fontSize: 14 },
      [workSans]
    );

    expect(result).toEqual({ font: workSans, size: 14 });
  });

  it('returns undefined for unrelated non-subset fonts', () => {
    expect(
      contentEditingFontMatcher('Calibri', { name: 'Calibri', fontSize: 12 }, [
        { family: 'Work Sans', name: 'Work Sans', size: 12 },
      ])
    ).toBeUndefined();
  });
});
