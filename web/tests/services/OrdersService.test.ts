import { IHttpService } from '@/services/HttpService';
import { OrderService } from '@/services/OrderService';
import { Order, OrderReview } from '@/types';
import { OrderPriorityEnum, OrderReviewStatus } from '@/types/common';
import type {
  OrderSearchCriteria,
  OrderSearchPageOptions,
} from '@/types/OrderSearch';
import { beforeEach, describe, expect, it, Mock, vi } from 'vitest';

const mockHttpService = {
  get: vi.fn(),
  post: vi.fn(),
  put: vi.fn(),
  patch: vi.fn(),
  delete: vi.fn(),
} as unknown as IHttpService;

class TestableOrderService extends OrderService {
  constructor() {
    super(mockHttpService);
  }
}

describe('OrderService', () => {
  let service: OrderService;

  beforeEach(() => {
    vi.clearAllMocks();
    service = new TestableOrderService();
  });

  describe('administrative reporting', () => {
    const options: OrderSearchPageOptions = {
      page: 3,
      pageSize: 25,
      sortField: 'SubmitStatus',
      descending: false,
    };
    const filters: OrderSearchCriteria = {
      orderId: ' 64b000000000000000000001 ',
      packageNumber: 0,
      judgeId: 0,
      orderTypeCode: 'PSC',
      priorityCode: 'NoPriority',
      status: OrderReviewStatus.AwaitingDocumentation,
      submitStatus: 'Sending',
      signed: false,
      receivedFrom: '2026-01-01',
      receivedTo: '2026-07-01',
    };
    const parameters = { ...filters, orderId: filters.orderId?.trim() };

    it('requests administrative details using only the encoded route ID', async () => {
      const response = { orderId: 'legacy/id', packageNumber: 0 };
      const { signal } = new AbortController();
      vi.mocked(mockHttpService.get).mockResolvedValueOnce(response);

      await expect(
        service.getOrderAdminDetails(response.orderId, signal)
      ).resolves.toBe(response);
      expect(mockHttpService.get).toHaveBeenCalledExactlyOnceWith(
        'api/orders/admin/legacy%2Fid',
        {},
        { signal, suppressErrorNotification: true }
      );
    });

    it('deletes by encoded route ID and discards the empty response', async () => {
      const { signal } = new AbortController();
      vi.mocked(mockHttpService.delete).mockResolvedValueOnce('');

      await expect(service.deleteAdminOrder('legacy/id', signal)).resolves.toBeUndefined();
      expect(mockHttpService.delete).toHaveBeenCalledExactlyOnceWith(
        'api/orders/admin/legacy%2Fid',
        {},
        'json',
        { signal, suppressErrorNotification: true }
      );
    });

    it('sends exact scalar filters and explicit pagination and sorting', async () => {
      const response = { records: [], totalCount: 0 };
      const { signal } = new AbortController();
      vi.mocked(mockHttpService.get).mockResolvedValueOnce(response);

      await expect(
        service.searchOrders(filters, options, signal)
      ).resolves.toBe(response);
      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders/search',
        { ...parameters, ...options },
        { signal, suppressErrorNotification: true }
      );
    });

    it('omits empty, whitespace, undefined and null criteria', async () => {
      await service.searchOrders(
        {
          orderId: '  ',
          judgeId: null,
          packageNumber: undefined,
          signed: null,
          receivedFrom: '',
          receivedTo: null,
        },
        options
      );

      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders/search',
        options,
        { signal: undefined, suppressErrorNotification: true }
      );
    });

    it('loads assigned judges independently', async () => {
      const response = {
        assignedJudges: [{ judgeId: 19, displayName: 'Judge A' }],
      };
      const { signal } = new AbortController();
      vi.mocked(mockHttpService.get).mockResolvedValueOnce(response);

      await expect(service.getOrderSearchJudges(signal)).resolves.toBe(
        response
      );
      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders/search/judges',
        {},
        { signal, suppressErrorNotification: true }
      );
    });

    it('requests the original CSV Blob with filters and omits all table options', async () => {
      const blob = new Blob(['\ufeffID\r\n'], { type: 'text/csv' });
      const { signal } = new AbortController();
      vi.mocked(mockHttpService.get).mockResolvedValueOnce(blob);
      const criteria = {
        ...filters,
        ...options,
        priorityCode: OrderPriorityEnum.Other,
      };

      await expect(service.exportOrders(criteria, signal)).resolves.toBe(blob);
      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders/search/export',
        { ...parameters, priorityCode: OrderPriorityEnum.Other },
        { signal, responseType: 'blob', suppressErrorNotification: true }
      );
    });
  });

  const mockOrders: Order[] = [
    {
      id: '1',
      packageId: 12345,
      packageDocumentId: '340',
      packageName: 'test 1',
      receivedDate: '2026-01-15',
      processedDate: '2026-01-20',
      courtClass: 'CC',
      courtFileNumber: 'CF-2026-001',
      styleOfCause: 'R v Smith',
      physicalFileId: 'file-001',
      status: OrderReviewStatus.Pending,
      priorityType: '',
      courtListType: '',
      packageDocuments: [],
      relevantCeisDocuments: [],
      hasSupportingDocs: false,
    },
    {
      id: '2',
      packageId: 67890,
      packageDocumentId: '341',
      packageName: 'test 2',
      receivedDate: '2026-01-14',
      processedDate: '2026-01-21',
      courtClass: 'CV',
      courtFileNumber: 'CV-2026-001',
      styleOfCause: 'Jones v Brown',
      physicalFileId: 'file-002',
      status: OrderReviewStatus.Approved,
      priorityType: '',
      courtListType: '',
      packageDocuments: [],
      relevantCeisDocuments: [],
      hasSupportingDocs: false,
    },
  ];

  describe('getOrders', () => {
    it('should fetch orders with judgeId when provided', async () => {
      const judgeId = 123;
      (mockHttpService.get as Mock).mockResolvedValueOnce(mockOrders);

      const result = await service.getOrders(judgeId);

      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders?judgeId=123'
      );
      expect(result).toEqual(mockOrders);
    });

    it('should fetch orders with empty judgeId when null is provided', async () => {
      (mockHttpService.get as Mock).mockResolvedValueOnce(mockOrders);

      const result = await service.getOrders(null);

      expect(mockHttpService.get).toHaveBeenCalledWith('api/orders?judgeId=');
      expect(result).toEqual(mockOrders);
    });

    it('should fetch orders with empty judgeId when no parameter is provided', async () => {
      (mockHttpService.get as Mock).mockResolvedValueOnce(mockOrders);

      const result = await service.getOrders();

      expect(mockHttpService.get).toHaveBeenCalledWith('api/orders?judgeId=');
      expect(result).toEqual(mockOrders);
    });

    it('should handle empty orders array', async () => {
      (mockHttpService.get as Mock).mockResolvedValueOnce([]);

      const result = await service.getOrders(123);

      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders?judgeId=123'
      );
      expect(result).toEqual([]);
    });

    it('should handle API errors', async () => {
      const error = new Error('API Error');
      (mockHttpService.get as Mock).mockRejectedValueOnce(error);

      await expect(service.getOrders(123)).rejects.toThrow('API Error');
      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders?judgeId=123'
      );
    });

    it('should fetch orders with judgeId 0', async () => {
      (mockHttpService.get as Mock).mockResolvedValueOnce(mockOrders);

      const result = await service.getOrders(0);

      expect(mockHttpService.get).toHaveBeenCalledWith('api/orders?judgeId=0');
      expect(result).toEqual(mockOrders);
    });
  });

  describe('getOrder', () => {
    it('should fetch a single order with judgeId when provided', async () => {
      const order = mockOrders[0];
      (mockHttpService.get as Mock).mockResolvedValueOnce(order);

      const result = await service.getOrder('1', 123);

      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders/1?judgeId=123'
      );
      expect(result).toEqual(order);
    });

    it('should fetch a single order with empty judgeId when null is provided', async () => {
      const order = mockOrders[0];
      (mockHttpService.get as Mock).mockResolvedValueOnce(order);

      const result = await service.getOrder('1', null);

      expect(mockHttpService.get).toHaveBeenCalledWith('api/orders/1?judgeId=');
      expect(result).toEqual(order);
    });

    it('should fetch a single order with judgeId 0', async () => {
      const order = mockOrders[0];
      (mockHttpService.get as Mock).mockResolvedValueOnce(order);

      const result = await service.getOrder('1', 0);

      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders/1?judgeId=0'
      );
      expect(result).toEqual(order);
    });

    it('should handle API errors', async () => {
      const error = new Error('API Error');
      (mockHttpService.get as Mock).mockRejectedValueOnce(error);

      await expect(service.getOrder('1', 123)).rejects.toThrow('API Error');
      expect(mockHttpService.get).toHaveBeenCalledWith(
        'api/orders/1?judgeId=123'
      );
    });
  });

  describe('review', () => {
    const mockReview: OrderReview = {
      comments: 'Looks good',
      signed: true,
      status: OrderReviewStatus.Approved,
      documentData: 'doc-data',
      supportingDocumentData: 'supporting-doc-data',
    };

    it('should patch the order review for the given orderId', async () => {
      (mockHttpService.patch as Mock).mockResolvedValueOnce(undefined);

      await service.review('1', mockReview);

      expect(mockHttpService.patch).toHaveBeenCalledWith(
        'api/orders/1/review',
        mockReview,
        {},
        'json',
        { suppressErrorNotification: true }
      );
    });

    it('should handle API errors', async () => {
      const error = new Error('API Error');
      (mockHttpService.patch as Mock).mockRejectedValueOnce(error);

      await expect(service.review('1', mockReview)).rejects.toThrow(
        'API Error'
      );
      expect(mockHttpService.patch).toHaveBeenCalledWith(
        'api/orders/1/review',
        mockReview,
        {},
        'json',
        { suppressErrorNotification: true }
      );
    });
  });
});
