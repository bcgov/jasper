import { LookupCode } from '../types/common';
import { HttpService } from './HttpService';

export class LookupService {
  private readonly httpService: HttpService;
  private readonly baseUrl: string = 'api/codes';

  constructor(httpService: HttpService) {
    this.httpService = httpService;
  }

  async getCourtClasses(): Promise<LookupCode[]> {
    return await this.httpService.get<LookupCode[]>(
      `${this.baseUrl}/court/classes`
    );
  }

  getRoles(): Promise<LookupCode[]> {
    return this.httpService.get<LookupCode[]>(`${this.baseUrl}/roles`);
  }

  getOrderTypes(signal?: AbortSignal): Promise<LookupCode[]> {
    return this.httpService.get<LookupCode[]>(
      `${this.baseUrl}/orders/types`,
      {},
      { signal, suppressErrorNotification: true }
    );
  }

  getOrderPriorities(signal?: AbortSignal): Promise<LookupCode[]> {
    return this.httpService.get<LookupCode[]>(
      `${this.baseUrl}/orders/priorities`,
      {},
      { signal, suppressErrorNotification: true }
    );
  }

  getOrderStatuses(signal?: AbortSignal): Promise<LookupCode[]> {
    return this.httpService.get<LookupCode[]>(
      `${this.baseUrl}/orders/statuses`,
      {},
      { signal, suppressErrorNotification: true }
    );
  }

  getOrderSubmitStatuses(signal?: AbortSignal): Promise<LookupCode[]> {
    return this.httpService.get<LookupCode[]>(
      `${this.baseUrl}/orders/submit-statuses`,
      {},
      { signal, suppressErrorNotification: true }
    );
  }
}
