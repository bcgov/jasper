import { isRichTextEmpty, prepareRichTextHtml, serializeRichText } from '@/utils/richText';
import { createDocument, getSchema } from '@tiptap/core';
import StarterKit from '@tiptap/starter-kit';
import { describe, expect, it } from 'vitest';

const schema = getSchema([StarterKit]);
const parse = (html: string) => createDocument(prepareRichTextHtml(html), schema);

describe('prepareRichTextHtml', () => {
  it('strips active markup and resource references before Tiptap parses HTML', () => {
    const html = prepareRichTextHtml(
      '<p onclick="ignored()" style="background-image: url(https://example.invalid/background)">' +
      '<a href="https://example.invalid/details">Application details</a>' +
      '<img src="https://example.invalid/image" onerror="ignored()">' +
      '<iframe src="https://example.invalid/frame"></iframe>' +
      '<style>p { color: red }</style><script>discarded()</script></p>'
    );

    expect(html).toBe('<p>Application details</p>');
  });
});

describe('serializeRichText', () => {
  it('keeps Unicode, entities, paragraph boundaries, hard breaks and internal blank lines', () => {
    const doc = parse(
      '<p><strong>Jos\u00e9\u2019s</strong> application &amp; materials</p><p></p>' +
      '<p>Filed<br><em>Monday</em>&nbsp;\u2014 4 pm.</p><p>&nbsp;</p><p></p>'
    );

    expect(serializeRichText(doc)).toBe(
      'Jos\u00e9\u2019s application & materials\n\nFiled\nMonday\u00a0\u2014 4 pm.'
    );
  });

  it('keeps each list separate, with explicit markers, starts and continuations', () => {
    const doc = parse(
      '<p>Provide:</p><ol start="4"><li><p>First<br>line two</p>' +
      '<ul><li>Attachment</li></ul><p>Then file.</p></li>' +
      '<li><p></p></li><li>Last.</li></ol><p>Also:</p>' +
      '<ul><li>Copy</li></ul><ol start="2"><li>Serve</li></ol>'
    );

    expect(serializeRichText(doc)).toBe(
      'Provide:\n4. First\n   line two\n4.* Attachment\n   Then file.' +
      '\n5.\n6. Last.\nAlso:\n* Copy\n2. Serve'
    );
  });
});

describe('isRichTextEmpty', () => {
  it.each([
    '',
    '<p></p>',
    '<p><br></p>',
    '<p></p><p></p>',
    '<p>   \t </p>',
    '<p>&nbsp;&nbsp;</p>',
    '<p><strong><em>&nbsp;</em></strong></p>',
    '<ol><li><p></p></li><li>&nbsp;</li></ol>',
    '<ul><li><p><br></p></li></ul>',
  ])('does not count markup or markers as text (%j)', (html) => {
    const doc = parse(html);
    expect(isRichTextEmpty(doc)).toBe(true);
    expect(serializeRichText(doc)).toBe('');
  });

  it.each([
    ['<p>Text</p>', 'Text'],
    ['<p><em>Text</em></p>', 'Text'],
    ['<ol><li>Term</li></ol>', '1. Term'],
    ['<p>\u1455\u14c2\u14ef</p>', '\u1455\u14c2\u14ef'],
    ['<p>[date]</p>', '[date]'],
  ])('recognizes meaningful text (%j)', (html, expected) => {
    const doc = parse(html);
    expect(isRichTextEmpty(doc)).toBe(false);
    expect(serializeRichText(doc)).toBe(expected);
  });
});
