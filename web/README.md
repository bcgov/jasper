w# SCV.App

## Rich-text editor

The shared [rich-text editor](src/components/shared/RichTextEditor.vue) accepts
paragraphs, line breaks, bold, italic, and ordered or bulleted lists. Tiptap
parses legacy template markup after the editor strips unsafe and unsupported
HTML. Pasted headings and table cells become ordinary text blocks; links,
images, and font faces are not imported.

Plain-text paste keeps blank lines. HTML paste keeps explicit breaks and
supports `<pre>` and inline `white-space: pre-wrap` through Tiptap; it does not
reproduce the source document's CSS whitespace rules or layout.
