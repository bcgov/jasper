import { OrderService } from '@/services';
import { Order } from '@/types';
import { defineStore } from 'pinia';
import { ref, Ref, watch } from 'vue';

interface FetchOrdersOptions {
  judgeIdOverride?: number | null;
  queueIfLoading?: boolean;
}

export const useOrdersStore = defineStore('orders', () => {
  const orders = ref<Order[]>([]);
  const isLoading = ref(false);
  const lastFetched = ref<Date | null>(null);
  const isInitialized = ref(false);
  const currentJudgeId = ref<number | null>(null);
  let activeFetch: Promise<Order[] | null | undefined> | null = null;
  let queuedFetches = Promise.resolve();

  const setOrders = (newOrders: Order[]) => {
    orders.value = newOrders;
    lastFetched.value = new Date();
  };

  const runFetch = (
    orderService: OrderService,
    judgeIdOverride?: number | null
  ) => {
    isLoading.value = true;

    // Start a new fetch operation and track it as the active fetch.
    const fetchPromise = (async () => {
      try {
        const judgeId = judgeIdOverride ?? currentJudgeId.value;
        const ordersData = await orderService.getOrders(judgeId ?? null);

        setOrders(ordersData ?? []);
        return ordersData;
      } catch (error) {
        console.error('Failed to fetch orders', error);
        setOrders([]);
        return [];
      } finally {
        isLoading.value = false;
      }
    })();

    activeFetch = fetchPromise;

    // Clear the active fetch reference if this fetch is the current active one.
    const clearActiveFetch = () => {
      if (activeFetch === fetchPromise) {
        activeFetch = null;
      }
    };

    // Clear the active request reference whether the fetch succeeds or fails.
    void fetchPromise.then(clearActiveFetch, clearActiveFetch);

    return fetchPromise;
  };

  const fetchOrders = (
    orderService: OrderService,
    { judgeIdOverride, queueIfLoading = false }: FetchOrdersOptions = {}
  ): Promise<Order[] | null | undefined> => {
    if (queueIfLoading) {
      const queuedFetch = queuedFetches.then(async () => {
        if (activeFetch) {
          await activeFetch;
        }
        return runFetch(orderService, judgeIdOverride);
      });

      queuedFetches = queuedFetch.then(
        () => undefined,
        () => undefined
      );
      return queuedFetch;
    }

    if (activeFetch) {
      return Promise.resolve(undefined);
    }

    return runFetch(orderService, judgeIdOverride);
  };

  const initialize = (
    orderService: OrderService,
    judgeIdSource: Ref<number | null | undefined>
  ) => {
    if (isInitialized.value) {
      return;
    }

    watch(
      judgeIdSource,
      async (newJudgeId) => {
        currentJudgeId.value = newJudgeId ?? null;
        await fetchOrders(orderService, {
          judgeIdOverride: currentJudgeId.value,
        });
      },
      { immediate: true }
    );

    isInitialized.value = true;
  };

  const reset = () => {
    orders.value = [];
    lastFetched.value = null;
    isLoading.value = false;
    isInitialized.value = false;
    currentJudgeId.value = null;
  };

  return {
    orders,
    isLoading,
    lastFetched,
    currentJudgeId,
    fetchOrders,
    setOrders,
    initialize,
    reset,
  };
});
