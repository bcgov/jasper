import { OrderReviewStatus } from './common';

export interface Order {
  id: string;
  packageId: number;
  priorityType: string;
  priorityTypeDesc?: string;
  courtListType: string;
  courtListTypeDescription?: string;
  packageDocumentId: string;
  packageName: string;
  receivedDate: string;
  processedDate: string;
  division: string;
  courtClass: string;
  courtFileNumber: string;
  styleOfCause: string;
  physicalFileId: string;
  status: OrderReviewStatus;
  packageDocuments: PackageDocument[];
  relevantCeisDocuments: RelevantCeisDocument[];
  supportingDocsCount: number;
  originalSentToName?: string;
}

export interface PackageDocument {
  documentId?: number;
  documentTypeDesc: string;
  referredDocument: boolean;
}

export interface RelevantCeisDocument {
  civilDocumentId?: number;
  documentTypeDesc: string;
}
