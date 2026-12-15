import type { OrderService } from '@/services';
import { useOrdersStore } from '@/stores/OrdersStore';
import { useSnackbarStore } from '@/stores/SnackbarStore';
import type { Order } from '@/types';
import { NotificationType } from '@/types/common';
import { getCourtClassLabel } from '@/utils/utils';
import { mdiFileSign } from '@mdi/js';
import type { NotificationHandler } from '../notifications';
import { type OrderReceivedNotificationPayload } from '../payloads';

export const priorityText = (order: Order) =>
  order.priorityTypeDesc
    ? ` with priority class: ${order.priorityTypeDesc}`
    : ``;

export const buildOrderReceivedMessage = (order: Order) =>
  `Received order for file ${getCourtClassLabel(order.courtClass)} - ${order.courtFileNumber}${priorityText(order)}`;

export const createOrderReceivedHandler = ({
  orderService,
  ordersStore,
  snackbarStore,
  viewOrderDetails,
  viewOrders,
}: {
  orderService: OrderService;
  ordersStore: ReturnType<typeof useOrdersStore>;
  snackbarStore: ReturnType<typeof useSnackbarStore>;
  viewOrderDetails: (order: Order) => void;
  viewOrders: () => void;
}): NotificationHandler<OrderReceivedNotificationPayload> => {
  return async (notification) => {
    if (notification.type !== NotificationType.ORDER_RECEIVED) {
      return;
    }

    const fetchedOrders = await ordersStore.fetchOrders(orderService, {
      queueIfLoading: true,
    });
    const candidateOrders = fetchedOrders ?? ordersStore.orders ?? [];
    const order = candidateOrders.find(
      (o) => o.id === notification.payload?.orderId
    );

    if (!order) {
      // display fallback message if new order matching notification can not be retrieved.
      snackbarStore.showSnackbar(
        'Package received requiring signature/action',
        'light',
        'Notification received!',
        15000,
        {
          label: `View orders/applications`,
          onClick: () => viewOrders(),
        }
      );
      return;
    }

    snackbarStore.showSnackbar(
      buildOrderReceivedMessage(order),
      'success',
      `Heads-up!`,
      15000,
      {
        label: `View package #${order.packageId}`,
        onClick: () => viewOrderDetails(order),
      },
      0.7,
      mdiFileSign
    );
  };
};
