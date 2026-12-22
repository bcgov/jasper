import type { HttpService } from '@/services/HttpService';
import { LookupService } from '@/services/LookupService';
import type { LookupCode } from '@/types/common';
import { describe, expect, it, vi } from 'vitest';

describe('LookupService order codes', () => {
  it.each([
    ['getOrderTypes', 'types'],
    ['getOrderPriorities', 'priorities'],
    ['getOrderStatuses', 'statuses'],
    ['getOrderSubmitStatuses', 'submit-statuses'],
  ] as const)(
    'loads %s from the corresponding code endpoint',
    async (method, route) => {
      const codes: LookupCode[] = [
        {
          codeType: 'Order',
          code: 'Example',
          shortDesc: 'Example',
          longDesc: 'Example',
        },
      ];
      const get = vi.fn().mockResolvedValue(codes);
      const service = new LookupService({ get } as unknown as HttpService);
      const { signal } = new AbortController();

      await expect(service[method](signal)).resolves.toBe(codes);
      expect(get).toHaveBeenCalledExactlyOnceWith(
        `api/codes/orders/${route}`,
        {},
        { signal, suppressErrorNotification: true }
      );
    }
  );
});
