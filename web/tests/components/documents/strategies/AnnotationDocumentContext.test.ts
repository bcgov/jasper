import {
  AnnotationDocumentKind,
  buildAnnotationDocumentKey,
  createPdfDocumentHash,
} from '@/components/documents/strategies/AnnotationDocumentContext';
import { describe, expect, it } from 'vitest';

describe('AnnotationDocumentContext', () => {
  it('builds a namespaced and encoded document key', () => {
    expect(
      buildAnnotationDocumentKey({
        kind: AnnotationDocumentKind.CIVIL_DOCUMENT,
        scopeId: 'file:123',
        sourceDocumentId: 'document/456',
      })
    ).toBe('civil-document:file%3A123:document%2F456');
  });

  it('hashes the exact PDF payload', async () => {
    await expect(createPdfDocumentHash('cGRm')).resolves.toBe(
      'sha256:c35b21d6ca39aa7cc3b79a705d989f1a6e88b99ab43988d74048799e3db926a3'
    );
  });

  it('hashes a PDF data URL without including its prefix', async () => {
    await expect(
      createPdfDocumentHash('data:application/pdf;base64,cGRm')
    ).resolves.toBe(
      'sha256:c35b21d6ca39aa7cc3b79a705d989f1a6e88b99ab43988d74048799e3db926a3'
    );
  });
});
