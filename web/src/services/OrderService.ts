import { Order, OrderReview } from '@/types';
import type {
  OrderAdminDetailsResponse,
  OrderReassignmentJudge,
  OrderReassignmentRequest,
  OrderReassignmentResponse,
  OrderSearchCriteria,
  OrderSearchJudgesResponse,
  OrderSearchPageOptions,
  OrderSearchResponse,
} from '@/types/OrderSearch';
import { IHttpService } from './HttpService';
import { ServiceBase } from './ServiceBase';

export class OrderService extends ServiceBase {
  private readonly baseUrl: string = 'api/orders';

  constructor(httpService: IHttpService) {
    super(httpService);
  }

  review = (orderId: string, review: OrderReview): Promise<void> => {
    return this.httpService.patch(
      `${this.baseUrl}/${orderId}/review`,
      review,
      {},
      'json',
      { suppressErrorNotification: true }
    );
  };

  getOrders(judgeId: number | null = null): Promise<Order[]> {
    return this.httpService.get<Order[]>(`api/orders?judgeId=${judgeId ?? ''}`);
  }

  getOrder(orderId: string, judgeId: number | null): Promise<Order> {
    return this.httpService.get<Order>(
      `api/orders/${orderId}?judgeId=${judgeId ?? ''}`
    );
  }

  getOrderAdminDetails(
    orderId: string,
    signal?: AbortSignal
  ): Promise<OrderAdminDetailsResponse> {
    return this.httpService.get<OrderAdminDetailsResponse>(
      `${this.baseUrl}/admin/${encodeURIComponent(orderId)}`,
      {},
      { signal, suppressErrorNotification: true }
    );
  }

  getOrderReassignmentJudges(
    signal?: AbortSignal
  ): Promise<OrderReassignmentJudge[]> {
    return this.httpService.get<OrderReassignmentJudge[]>(
      `${this.baseUrl}/admin/reassignment/judges`,
      {},
      { signal, suppressErrorNotification: true }
    );
  }

  reassignOrder(
    orderId: string,
    request: OrderReassignmentRequest,
    signal?: AbortSignal
  ): Promise<OrderReassignmentResponse> {
    return this.httpService.patch<OrderReassignmentResponse>(
      `${this.baseUrl}/admin/${encodeURIComponent(orderId)}/assignment`,
      request,
      {},
      'json',
      { signal, suppressErrorNotification: true }
    );
  }

  async deleteAdminOrder(orderId: string, signal?: AbortSignal): Promise<void> {
    await this.httpService.delete<void>(
      `${this.baseUrl}/admin/${encodeURIComponent(orderId)}`,
      {},
      'json',
      { signal, suppressErrorNotification: true }
    );
  }

  searchOrders(
    criteria: OrderSearchCriteria,
    options: OrderSearchPageOptions,
    signal?: AbortSignal
  ): Promise<OrderSearchResponse> {
    return this.httpService.get<OrderSearchResponse>(
      `${this.baseUrl}/search`,
      {
        ...this.searchParameters(criteria),
        page: options.page,
        pageSize: options.pageSize,
        sortField: options.sortField,
        descending: options.descending,
      },
      { signal, suppressErrorNotification: true }
    );
  }

  getOrderSearchJudges(
    signal?: AbortSignal
  ): Promise<OrderSearchJudgesResponse> {
    return this.httpService.get<OrderSearchJudgesResponse>(
      `${this.baseUrl}/search/judges`,
      {},
      { signal, suppressErrorNotification: true }
    );
  }

  exportOrders(
    criteria: OrderSearchCriteria,
    signal?: AbortSignal
  ): Promise<Blob> {
    return this.httpService.get<Blob>(
      `${this.baseUrl}/search/export`,
      this.searchParameters(criteria),
      { signal, responseType: 'blob', suppressErrorNotification: true }
    );
  }

  private searchParameters(criteria: OrderSearchCriteria) {
    const params = {
      orderId: criteria.orderId?.trim(),
      packageNumber: criteria.packageNumber,
      judgeId: criteria.judgeId,
      orderTypeCode: criteria.orderTypeCode,
      priorityCode: criteria.priorityCode,
      status: criteria.status,
      submitStatus: criteria.submitStatus,
      signed: criteria.signed,
      receivedFrom: criteria.receivedFrom?.trim(),
      receivedTo: criteria.receivedTo?.trim(),
    };

    return Object.fromEntries(
      Object.entries(params).filter(
        ([, value]) => value != null && value !== ''
      )
    );
  }
}
