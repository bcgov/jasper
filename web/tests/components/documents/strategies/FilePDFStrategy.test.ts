import { FilePDFStrategy } from '@/components/documents/strategies/FilePDFStrategy';
import { usePDFViewerStore } from '@/stores';
import type { StoreDocument } from '@/stores/PDFViewerStore';
import { DivisionEnum } from '@/types/common';
import { DocumentRequestType } from '@/types/shared';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { inject } from 'vue';

vi.mock('@/stores', () => ({
  usePDFViewerStore: vi.fn(),
}));
vi.mock('vue', async (importOriginal) => {
  const actual = await importOriginal<typeof import('vue')>();
  return {
    ...actual,
    inject: vi.fn(),
  };
});

const mockedUsePDFViewerStore = vi.mocked(usePDFViewerStore);
const mockedInject = vi.mocked(inject);

const createDocument = (isCriminal: boolean): StoreDocument => ({
  documentName: 'Document',
  documentId: 'document-1',
  physicalFileId: 'file-1',
  groupKeyOne: '',
  groupKeyTwo: '',
  request: {
    type: DocumentRequestType.File,
    data: {
      partId: '',
      profSeqNo: '',
      courtLevelCd: 'P',
      courtClassCd: 'A',
      appearanceId: '',
      documentId: 'encoded-document-id',
      courtDivisionCd: 'R',
      fileId: 'file-1',
      isCriminal,
      correlationId: '',
    },
  },
});

describe('FilePDFStrategy annotation context', () => {
  beforeEach(() => {
    mockedUsePDFViewerStore.mockReturnValue({
      hasPdfData: vi.fn(),
      getPdfItems: vi.fn(),
      clearPdfItems: vi.fn(),
    } as unknown as ReturnType<typeof usePDFViewerStore>);
    mockedInject.mockImplementation((key) =>
      key === 'filesService' ? ({ generatePdf: vi.fn() } as never) : undefined
    );
  });

  it.each([
    [false, 'civil-document:file-1:document-1'],
    [true, 'criminal-document:file-1:document-1'],
  ])(
    'resolves a single %s document',
    async (isCriminal, expectedDocumentKey) => {
      const strategy = new FilePDFStrategy();

      const context = await strategy.resolveAnnotationContext(
        [createDocument(isCriminal)],
        { base64Pdf: 'cGRm', pageRanges: [{ start: 0, end: 0 }] }
      );

      const division = isCriminal ? DivisionEnum.R : DivisionEnum.I;

      expect(context).toEqual({
        documents: [
          {
            documentKey: expectedDocumentKey,
            sourceDocumentId: 'document-1',
            documentHash:
              'sha256:c35b21d6ca39aa7cc3b79a705d989f1a6e88b99ab43988d74048799e3db926a3',
            labels: {
              physicalFileId: 'file-1',
              division,
              courtClassCd: 'A',
              documentId: 'document-1',
              isCriminal: String(isCriminal),
            },
          },
        ],
      });
    }
  );

  it('does not enable persistence for multiple documents', async () => {
    const strategy = new FilePDFStrategy();

    await expect(
      strategy.resolveAnnotationContext(
        [createDocument(false), createDocument(false)],
        { base64Pdf: 'cGRm', pageRanges: [] }
      )
    ).resolves.toBeUndefined();
  });
});
