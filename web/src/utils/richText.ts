import type { Node as ProseMirrorNode } from '@tiptap/pm/model';

const parserTags = new Set([
  'p',
  'br',
  'b',
  'strong',
  'i',
  'em',
  'ol',
  'ul',
  'li',
  'span',
  'article',
  'blockquote',
  'div',
  'h1',
  'h2',
  'h3',
  'h4',
  'h5',
  'h6',
  'pre',
  'section',
]);
const nonContentTags = new Set([
  'audio',
  'embed',
  'iframe',
  'link',
  'noscript',
  'object',
  'script',
  'style',
  'template',
  'title',
  'video',
]);

export function prepareRichTextHtml(html: string): string {
  // Rebuild inert input from safe tags and attributes before Tiptap parses it.
  const template = document.createElement('template');
  template.innerHTML = html;

  const elements = Array.from(template.content.querySelectorAll('*'));
  for (const element of elements.reverse()) {
    const tag = element.localName;
    if (!(element instanceof HTMLElement) || nonContentTags.has(tag)) {
      element.remove();
      continue;
    }

    const { fontWeight, fontStyle, whiteSpace } = element.style;
    const weight = fontWeight === 'normal' ? '400' : fontWeight;
    const preserveSpace = whiteSpace === 'pre-wrap';
    let safeTag = parserTags.has(tag) ? tag : '';
    // Keep adjacent pasted table cells from running into one another.
    if (tag === 'td' || tag === 'th') safeTag = 'div';
    // A semantic tag would reapply a mark that its explicit style clears.
    if (
      ((tag === 'b' || tag === 'strong') && weight === '400') ||
      ((tag === 'i' || tag === 'em') && fontStyle === 'normal')
    ) {
      safeTag = 'span';
    } else if (!safeTag && (weight || fontStyle || preserveSpace)) {
      safeTag = 'span';
    }
    const safe = safeTag
      ? document.createElement(safeTag)
      : document.createDocumentFragment();

    if (safe instanceof HTMLElement) {
      safe.style.fontWeight = weight;
      safe.style.fontStyle = fontStyle;
      if (preserveSpace) safe.style.whiteSpace = whiteSpace;
      if (tag === 'ol') {
        const start = element.getAttribute('start')?.trim() ?? '';
        if (/^[+-]?\d+$/.test(start) && Number.isSafeInteger(Number(start))) {
          safe.setAttribute('start', start);
        }
      }
    }
    while (element.firstChild) safe.appendChild(element.firstChild);
    element.replaceWith(safe);
  }

  // ProseMirror's clipboard parser treats a final <br> as a cursor filler.
  for (const br of template.content.querySelectorAll('br')) {
    if (!br.nextSibling) br.after(document.createElement('span'));
  }
  return template.innerHTML;
}

export function isRichTextEmpty(doc: ProseMirrorNode): boolean {
  return doc.textContent.trim() === '';
}

export function serializeRichText(doc: ProseMirrorNode): string {
  if (isRichTextEmpty(doc)) return '';

  const lines: string[] = [];

  const writeParagraph = (
    paragraph: ProseMirrorNode,
    prefix = '',
    continuation = ''
  ) => {
    let text = '';
    paragraph.forEach((node) => {
      text += node.type.name === 'hardBreak' ? '\n' : (node.text ?? '');
    });
    text.split(/\r\n?|\n/).forEach((line, index) => {
      lines.push(`${index === 0 ? prefix : continuation}${line}`.trimEnd());
    });
  };

  const writeList = (list: ProseMirrorNode, parents: readonly string[]) => {
    const start: unknown = list.attrs.start;
    const first =
      typeof start === 'number' && Number.isSafeInteger(start) ? start : 1;
    const ordered = list.type.name === 'orderedList';
    list.forEach((item, _offset, index) => {
      const path = [...parents, ordered ? String(first + index) : '*'];
      const separator = path.every((part) => part === '*') ? '' : '.';
      const marker = `${path.join(separator)}${ordered ? '.' : ''} `;
      const continuation = ' '.repeat(marker.length);
      item.forEach((block, _offset, blockIndex) => {
        if (block.type.name === 'paragraph') {
          writeParagraph(
            block,
            blockIndex === 0 ? marker : continuation,
            continuation
          );
        } else {
          writeList(block, path);
        }
      });
    });
  };

  doc.forEach((block) => {
    if (block.type.name === 'paragraph') writeParagraph(block);
    else writeList(block, []);
  });

  while (lines.at(-1) === '') lines.pop();
  return lines.join('\n');
}
