import type { ContentEditing } from '@nutrient-sdk/viewer';
import type NutrientViewer from '@nutrient-sdk/viewer';

export function createContentEditingFallbackFonts(
  nutrientViewer: typeof NutrientViewer
) {
  // Content editing requires a custom font for embedded fonts with missing glyphs.
  return [
    new nutrientViewer.Font({
      name: 'WorkSans-Medium.ttf',
      callback: (fontFileName) =>
        fetch(`${import.meta.env.BASE_URL}styles/${fontFileName}`).then(
          (response) => {
            if (response.status === 200) {
              return response.blob();
            }
            throw new Error(`Failed to load font: ${fontFileName}`);
          }
        ),
    }),
  ];
}

// Nutrient's Arial can also be missing glyphs, so use Work Sans for Arial.
export const contentEditingFontMatcher: ContentEditing.FontMatcher = (
  match,
  fontInfo,
  availableFonts
) => {
  const isSubsetFont = Boolean(fontInfo.subsetInfo);
  const originalFontName = fontInfo.subsetInfo?.demangledName ?? fontInfo.name;
  const isArial = [originalFontName, match].some((name) =>
    name?.toLowerCase().includes('arial')
  );

  if (!isSubsetFont && !isArial) {
    return undefined;
  }

  const fallback = availableFonts.find((font) =>
    font.family?.toLowerCase().includes('work sans')
  );
  return fallback ? { font: fallback, size: fontInfo.fontSize } : undefined;
};
