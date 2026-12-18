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

export interface OrderSearchJudgesResponse {
  assignedJudges: {
    judgeId: number;
    displayName?: string | null;
  }[];
}
