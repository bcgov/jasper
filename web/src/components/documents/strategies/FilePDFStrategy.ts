import { BaseStoreBackedPDFStrategy } from './BaseStoreBackedPDFStrategy';
import { OutlineItem, PDFViewerInformationContext } from './PDFViewerTypes';
import { buildGroupedEntriesOutline } from './OutlineBuilder';
import { GeneratePdfResponse } from '@/components/documents/models/GeneratePdf';
import { FilesService } from '@/services/FilesService';
import { usePDFViewerStore } from '@/stores';
import { StoreDocument } from '@/stores/PDFViewerStore';
import { inject } from 'vue';
import {
  AnnotationDocumentKind,
  buildAnnotationDocumentKey,
  createPdfDocumentHash,
  PDFAnnotationContext,
} from './AnnotationDocumentContext';

export class FilePDFStrategy extends BaseStoreBackedPDFStrategy<
  StoreDocument,
  StoreDocument[],
  GeneratePdfResponse
> {
  protected readonly store = usePDFViewerStore();
  protected readonly filesService: FilesService;

  constructor() {
    super();

    const service = inject<FilesService>('filesService');

    if (!service) {
      throw new Error('FilesService is not available!');
    }

    this.filesService = service;
  }

  processDataForAPI(rawData: StoreDocument[]): StoreDocument[] {
    return rawData;
  }

  async generatePDF(
    processedData: StoreDocument[]
  ): Promise<GeneratePdfResponse> {
    return await this.filesService.generatePdf(
      processedData.map((document) => document.request)
    );
  }

  extractBase64PDF(apiResponse: GeneratePdfResponse): string {
    return apiResponse.base64Pdf;
  }

  extractPageRanges(
    apiResponse: GeneratePdfResponse
  ): Array<{ start: number; end?: number }> | undefined {
    return apiResponse.pageRanges;
  }

  createOutline(
    rawData: StoreDocument[],
    apiResponse: GeneratePdfResponse
  ): OutlineItem[] {
    return buildGroupedEntriesOutline(
      rawData.map((document, index) => ({
        groupKeyOne: document.groupKeyOne,
        groupKeyTwo: document.groupKeyTwo,
        title: this.getOutlineDocumentTitle(document),
        pageIndex: apiResponse.pageRanges?.[index]?.start,
      }))
    );
  }

  resolveInformationContext(
    rawData: StoreDocument[]
  ): PDFViewerInformationContext | undefined {
    const document = rawData.find((item) => item.physicalFileId);

    if (!document) {
      return undefined;
    }

    return {
      physicalFileId: document.physicalFileId,
      isCriminal: document.request.data.isCriminal === true,
    };
  }

  async resolveAnnotationContext(
    rawData: StoreDocument[],
    apiResponse: GeneratePdfResponse
  ): Promise<PDFAnnotationContext | undefined> {
    if (rawData.length !== 1) {
      return undefined;
    }

    const document = rawData[0];
    const sourceDocumentId =
      document.documentId || document.request.data.documentId;
    const scopeId = document.physicalFileId;

    if (!sourceDocumentId || !scopeId) {
      return undefined;
    }

    const kind = document.request.data.isCriminal
      ? AnnotationDocumentKind.CRIMINAL_DOCUMENT
      : AnnotationDocumentKind.CIVIL_DOCUMENT;

    return {
      documents: [
        {
          documentKey: buildAnnotationDocumentKey({
            kind,
            scopeId,
            sourceDocumentId,
          }),
          sourceDocumentId,
          documentHash: await createPdfDocumentHash(apiResponse.base64Pdf),
          documentSourceDate: document.request.data.date?.toISOString(),
          labels: {
            physicalFileId: scopeId,
            division: document.request.data.courtDivisionCd,
            courtClassCd: document.request.data.courtClassCd,
            documentId: sourceDocumentId,
            isCriminal: String(document.request.data.isCriminal),
          },
        },
      ],
    };
  }

  protected getOutlineDocumentTitle(document: StoreDocument): string {
    return document.documentName || 'Document';
  }
}
