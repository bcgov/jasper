import OrderAdminDetailsView from '@/components/orders/OrderAdminDetailsView.vue';
import { PERMISSIONS } from '@/constants/permissions';
import type { OrderService } from '@/services/OrderService';
import { useCommonStore } from '@/stores';
import { CustomAPIError } from '@/types/ApiResponse';
import type { UserInfo } from '@/types/common';
import type { OrderAdminDetailsResponse } from '@/types/OrderSearch';
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils';
import { AxiosError, AxiosHeaders } from 'axios';
import { createPinia } from 'pinia';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createVuetify } from 'vuetify';
import { VAlert, VContainer } from 'vuetify/components';

const orderId = '0123456789abcdef01234567';
const nextId = '0123456789abcdef01234568';
const getOrderAdminDetails = vi.fn<OrderService['getOrderAdminDetails']>();
const details: OrderAdminDetailsResponse = {
  orderId,
  packageNumber: 123,
  orderTypeCode: 'PFM',
  priorityCode: 'CRTD',
  status: 'AwaitingDocumentation',
  submitStatus: 'Pending',
  signed: false,
  receivedUtc: '2026-12-16T06:30:00Z',
  judgeId: 500,
  judgeName: 'Assigned Judge',
  updatedUtc: '2026-12-16T07:30:00Z',
  processedUtc: '2026-12-16T08:30:00Z',
  fileNumber: 'REG-001',
  styleOfCause: 'Smith v. Jones',
  location: 'Victoria',
};

function mountDetails({
  permissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS],
  failLookups = false,
}: { permissions?: string[]; failLookups?: boolean } = {}) {
  const pinia = createPinia();
  const store = useCommonStore(pinia);
  store.userInfo = {
    roles: ['test-role'],
    judgeId: 777,
    isActive: true,
    permissions,
  } as UserInfo;
  const lookup = (code: string, shortDesc: string) =>
    failLookups
      ? vi.fn().mockRejectedValue(new Error('Lookup failure'))
      : vi.fn().mockResolvedValue([{ code, shortDesc }]);
  const wrapper = mount(OrderAdminDetailsView, {
    props: { orderId },
    global: {
      plugins: [pinia, createVuetify({ components: { VAlert, VContainer } })],
      provide: {
        orderService: { getOrderAdminDetails },
        lookupService: {
          getOrderTypes: lookup('PFM', 'Family Desk Order'),
          getOrderPriorities: lookup('CRTD', 'Court Directed'),
          getOrderStatuses: lookup(
            'AwaitingDocumentation',
            'Awaiting Documentation'
          ),
          getOrderSubmitStatuses: lookup('Pending', 'Pending'),
        },
      },
      stubs: { Banner: true },
    },
  });
  return { wrapper, store };
}

function displayedFields(wrapper: ReturnType<typeof mountDetails>['wrapper']) {
  return Object.fromEntries(
    wrapper
      .findAll('dl > div')
      .map((row) => [row.get('dt').text(), row.get('dd').text()])
  );
}

enableAutoUnmount(afterEach);

describe('OrderAdminDetailsView', () => {
  it('loads independently by order ID and displays the administrative details', async () => {
    const request = Promise.withResolvers<OrderAdminDetailsResponse>();
    getOrderAdminDetails.mockReturnValue(request.promise);
    const { wrapper } = mountDetails();

    expect(getOrderAdminDetails).toHaveBeenCalledExactlyOnceWith(
      orderId,
      expect.any(AbortSignal)
    );
    expect(wrapper.get('[role="status"]').text()).toBe('Loading order details.');
    expect(wrapper.find('dl').exists()).toBe(false);
    request.resolve(details);
    await flushPromises();

    const fields = {
      ID: orderId,
      'Package ID': '123',
      Type: 'Family Desk Order',
      Priority: 'Court Directed',
      Status: 'Awaiting Documentation',
      'Submit Status': 'Pending',
      Signed: 'No',
      'Received Date/Time': '15-Dec-2026 11:30 PM',
      'Updated Date/Time': '16-Dec-2026 12:30 AM',
      'Processed Date/Time': '16-Dec-2026 1:30 AM',
      'Assigned To': 'Assigned Judge',
      'File Number': 'REG-001',
      'Style of Cause': 'Smith v. Jones',
      Location: 'Victoria',
    };
    const displayed = displayedFields(wrapper);
    expect(displayed).toEqual(fields);
    expect(Object.keys(displayed)).toEqual(Object.keys(fields));
    expect(wrapper.find('button, input').exists()).toBe(false);
  });

  it('leaves missing values blank and preserves a zero package ID', async () => {
    getOrderAdminDetails.mockResolvedValue({ orderId, packageNumber: 0 });
    const { wrapper } = mountDetails();
    await flushPromises();

    const {
      ID: id,
      'Package ID': packageId,
      ...missing
    } = displayedFields(wrapper);
    expect(id).toBe(orderId);
    expect(packageId).toBe('0');
    expect(Object.values(missing)).toEqual(Array(12).fill(''));
  });

  it('displays raw and historical values when code lookups fail', async () => {
    getOrderAdminDetails.mockResolvedValue({
      ...details,
      priorityCode: 'Historical priority',
      status: 99,
      submitStatus: 0,
      signed: true,
    });
    const { wrapper } = mountDetails({ failLookups: true });
    await flushPromises();

    expect(displayedFields(wrapper)).toMatchObject({
      ID: orderId,
      Type: 'PFM',
      Priority: 'Historical priority',
      Status: '99',
      'Submit Status': '0',
      Signed: 'Yes',
    });
  });

  it.each([
    [404, 'Order not found.'],
    [403, 'Unable to retrieve order details.'],
    [500, 'Unable to retrieve order details.'],
  ])('handles a %i retrieval response', async (status, message) => {
    const error = new AxiosError(
      'Retrieval failed',
      undefined,
      undefined,
      undefined,
      {
        status,
        statusText: message,
        headers: {},
        config: { headers: new AxiosHeaders() },
        data: null,
      }
    );
    getOrderAdminDetails.mockRejectedValue(
      new CustomAPIError(error.message, error)
    );
    const { wrapper } = mountDetails();
    await flushPromises();

    expect(wrapper.get('.v-alert').text()).toBe(message);
    expect(wrapper.find('dl').exists()).toBe(false);
  });

  it('cancels the previous route ID request and ignores a late response', async () => {
    const previous = Promise.withResolvers<OrderAdminDetailsResponse>();
    getOrderAdminDetails
      .mockReturnValueOnce(previous.promise)
      .mockResolvedValueOnce({ orderId: nextId, signed: true });
    const { wrapper } = mountDetails();
    const previousSignal = getOrderAdminDetails.mock.calls[0][1];

    await wrapper.setProps({ orderId: nextId });
    await flushPromises();
    expect(previousSignal?.aborted).toBe(true);
    expect(getOrderAdminDetails).toHaveBeenLastCalledWith(
      nextId,
      expect.any(AbortSignal)
    );

    previous.resolve(details);
    await flushPromises();
    expect(displayedFields(wrapper)).toMatchObject({
      ID: nextId,
      Signed: 'Yes',
    });
  });

  it('clears displayed details on navigation and cancels pending requests on unmount', async () => {
    const next = Promise.withResolvers<OrderAdminDetailsResponse>();
    getOrderAdminDetails
      .mockResolvedValueOnce(details)
      .mockReturnValueOnce(next.promise);
    const { wrapper } = mountDetails();
    await flushPromises();
    expect(displayedFields(wrapper).ID).toBe(orderId);

    await wrapper.setProps({ orderId: nextId });
    expect(wrapper.find('dl').exists()).toBe(false);
    expect(wrapper.get('[role="status"]').text()).toBe('Loading order details.');
    const signal = getOrderAdminDetails.mock.calls[1][1];
    wrapper.unmount();

    expect(signal?.aborted).toBe(true);
    next.resolve({ orderId: nextId });
    await flushPromises();
  });

  it('withholds details before access is granted and clears them when it is revoked', async () => {
    getOrderAdminDetails.mockResolvedValue(details);
    const { wrapper, store } = mountDetails({
      permissions: [PERMISSIONS.SEARCH_ORDERS],
    });
    expect(getOrderAdminDetails).not.toHaveBeenCalled();
    expect(wrapper.find('dl').exists()).toBe(false);

    store.userInfo!.permissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS];
    await flushPromises();
    expect(displayedFields(wrapper).ID).toBe(orderId);

    store.userInfo!.permissions = [PERMISSIONS.SEARCH_ORDERS];
    await wrapper.setProps({ orderId: nextId });
    expect(wrapper.find('dl').exists()).toBe(false);
    expect(getOrderAdminDetails).toHaveBeenCalledOnce();
  });

  it('discards a pending response when permission is revoked', async () => {
    const request = Promise.withResolvers<OrderAdminDetailsResponse>();
    getOrderAdminDetails.mockReturnValueOnce(request.promise);
    const { wrapper, store } = mountDetails();
    const signal = getOrderAdminDetails.mock.calls[0][1];

    store.userInfo!.permissions = [];
    request.resolve(details);
    await flushPromises();

    expect(signal?.aborted).toBe(true);
    expect(wrapper.find('dl').exists()).toBe(false);
  });
});
