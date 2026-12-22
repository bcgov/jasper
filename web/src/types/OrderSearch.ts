export type OrderSearchSortField =
  | 'OrderId'
  | 'PackageNumber'
  | 'Status'
  | 'SubmitStatus'
  | 'Signed'
  | 'Received'
  | 'OrderType'
  | 'Priority';

export interface OrderSearchCriteria {
  orderId?: string | null;
  packageNumber?: number | null;
  judgeId?: number | null;
  orderTypeCode?: string | null;
  priorityCode?: string | null;
  status?: string | null;
  submitStatus?: string | null;
  signed?: boolean | null;
  receivedFrom?: string | null;
  receivedTo?: string | null;
}

export interface OrderSearchPageOptions {
  page: number;
  pageSize: number;
  sortField: OrderSearchSortField;
  descending: boolean;
}

export interface OrderSearchRow {
  orderId: string;
  packageNumber?: number | null;
  judgeId?: number | null;
  judgeName?: string | null;
  orderTypeCode?: string | null;
  priorityCode?: string | null;
  status?: string | number | null;
  submitStatus?: string | number | null;
  signed?: boolean | null;
  receivedUtc?: string | null;
}

export interface OrderSearchResponse {
  records: OrderSearchRow[];
  totalCount: number;
}

export interface OrderAdminDetailsResponse extends OrderSearchRow {
  updatedUtc?: string | null;
  processedUtc?: string | null;
  fileNumber?: string | null;
  styleOfCause?: string | null;
  location?: string | null;
  automaticReassignmentDaysRemaining?: number | null;
}

export interface OrderReassignmentJudge {
  judgeId: number;
  displayName: string;
  email?: string | null;
}

export interface OrderReassignmentRequest {
  judgeId: number;
}

export interface OrderReassignmentResponse {
  judgeId: number;
  judgeName: string;
}

export interface OrderSearchJudgesResponse {
  assignedJudges: {
    judgeId: number;
    displayName?: string | null;
  }[];
}
