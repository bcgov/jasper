import { Order, OrderReview } from '@/types';
import type { OrderTermTemplate } from '@/types/OrderTermTemplate';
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

  getOrderTermTemplates(): Promise<OrderTermTemplate[]> {
    return this.httpService.get<OrderTermTemplate[]>(
      'api/order-term-templates',
      {},
      { suppressErrorNotification: true }
    );
  }
}
