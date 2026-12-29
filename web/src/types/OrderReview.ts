import { OrderReviewStatus } from './common';

export interface DeskOrderReviewDetails {
  reasons: string;
  directions: string;
  orderTerms: string[];
  isClerkToSign: boolean;
}

export interface OrderReview {
  comments: string;
  signed: boolean;
  status: OrderReviewStatus;
  documentData: string;
  supportingDocumentData: string;
  isAppendedPageDirty?: boolean;
  deskOrderDetails?: DeskOrderReviewDetails;
}
