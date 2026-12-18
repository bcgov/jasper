import OrderAdminDetailsView from '@/components/orders/OrderAdminDetailsView.vue';
import { PERMISSIONS } from '@/constants/permissions';
import type { OrderService } from '@/services/OrderService';
import { useCommonStore } from '@/stores';
import { CustomAPIError } from '@/types/ApiResponse';
import type { UserInfo } from '@/types/common';
import type {
  OrderAdminDetailsResponse,
  OrderReassignmentJudge,
  OrderReassignmentResponse,
} from '@/types/OrderSearch';
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils';
import { AxiosError, AxiosHeaders } from 'axios';
import { createPinia } from 'pinia';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createVuetify } from 'vuetify';
import {
  VAlert, VAutocomplete, VBtn, VCard, VCardActions, VCardText, VCardTitle,
  VCol, VContainer, VDialog, VRow,
} from 'vuetify/components';

const orderId = '0123456789abcdef01234567';
const nextId = '0123456789abcdef01234568';
const getOrderAdminDetails = vi.fn<OrderService['getOrderAdminDetails']>();
const getOrderReassignmentJudges = vi.fn<OrderService['getOrderReassignmentJudges']>();
const reassignOrder = vi.fn<OrderService['reassignOrder']>();
const deleteAdminOrder = vi.fn<OrderService['deleteAdminOrder']>();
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
      plugins: [pinia, createVuetify({
        components: {
          VAlert, VAutocomplete, VBtn, VCard, VCardActions, VCardText, VCardTitle,
          VCol, VContainer, VDialog, VRow,
        },
      })],
      provide: {
        orderService: { getOrderAdminDetails, getOrderReassignmentJudges, reassignOrder, deleteAdminOrder },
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
      stubs: {
        Banner: true,
        VAutocomplete: true,
        VDialog: {
          props: ['modelValue'],
          emits: ['update:modelValue'],
          template: `
            <div>
              <slot name="activator" :props="{ onClick: () => $emit('update:modelValue', true) }" />
              <div v-if="modelValue" role="dialog"><slot /></div>
            </div>`,
        },
      },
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

const reassignmentPermissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS, PERMISSIONS.REASSIGN_ORDERS];
const pendingDetails: OrderAdminDetailsResponse = {
  ...details,
  status: 'Pending',
  submitStatus: 'Pending',
  automaticReassignmentDaysRemaining: null,
};
const judgeOptions = [
  { judgeId: 500, displayName: 'Assigned Judge' },
  { judgeId: 550, displayName: 'New Judge' },
];
const savedAssignment: OrderReassignmentResponse = {
  judgeId: 550,
  judgeName: 'New Judge',
};

function mountReassignment(order = pendingDetails) {
  getOrderAdminDetails.mockResolvedValue(order);
  getOrderReassignmentJudges.mockResolvedValue(judgeOptions);
  return mountDetails({ permissions: reassignmentPermissions });
}

function reassignButton(wrapper: ReturnType<typeof mountDetails>['wrapper']) {
  return wrapper.findAllComponents(VBtn).find((button) => button.text() === 'Reassign')!;
}

function confirmReassignmentButton(wrapper: ReturnType<typeof mountDetails>['wrapper']) {
  const buttons = wrapper.findAllComponents(VBtn).filter((button) => button.text() === 'Reassign');
  expect(buttons).toHaveLength(2);
  return buttons[1]!;
}

describe('administrative order reassignment', () => {
  it('requires reassignment permission even when the details are visible', async () => {
    getOrderAdminDetails.mockResolvedValue(pendingDetails);
    const { wrapper } = mountDetails();
    await flushPromises();

    expect(displayedFields(wrapper)['Assigned To']).toBe('Assigned Judge');
    expect(wrapper.findComponent(VAutocomplete).exists()).toBe(false);
    expect(getOrderReassignmentJudges).not.toHaveBeenCalled();
  });

  it.each([
    ['Pending', 'Sending', ['Submit status must be Pending.']],
    ['Pending', 'Submitted', ['Submit status must be Pending.']],
    ['Pending', 'Error', ['Submit status must be Pending.']],
    ['Pending', null, ['Submit status must be Pending.']],
    ['OrderMade', 'Pending', ['Order status must be Pending.']],
    ['Approved', 'Pending', ['Order status must be Pending.']],
    ['Unapproved', 'Pending', ['Order status must be Pending.']],
    ['Approved', 'Submitted', ['Order status must be Pending.', 'Submit status must be Pending.']],
  ] satisfies [string, string | null, string[]][])('keeps reassignment visible but disabled for %s/%s', async (status, submitStatus, reasons) => {
    getOrderAdminDetails.mockResolvedValue({ ...pendingDetails, status, submitStatus });
    const { wrapper } = mountDetails({ permissions: reassignmentPermissions });
    await flushPromises();

    expect(displayedFields(wrapper)['Assigned To']).toBe('Assigned Judge');
    const selector = wrapper.getComponent(VAutocomplete);
    expect(selector.props('disabled')).toBe(true);
    expect(selector.props('errorMessages')).toBe(`Order cannot be reassigned. ${reasons.join(' ')}`);
    expect(reassignButton(wrapper).props('disabled')).toBe(true);
    expect(getOrderReassignmentJudges).not.toHaveBeenCalled();
    expect(reassignOrder).not.toHaveBeenCalled();
  });

  it.each([550, 551])('uses eligible duplicate labels and submits judge ID %i', async (judgeId) => {
    const { wrapper } = mountReassignment({ ...pendingDetails, automaticReassignmentDaysRemaining: 2 });
    getOrderReassignmentJudges.mockResolvedValueOnce([
      { judgeId: 500, displayName: 'Assigned Judge', email: 'assigned@example.com' },
      { judgeId: 549, displayName: 'Assigned Judge', email: 'other-assigned@example.com' },
      { judgeId: 550, displayName: 'Alex Smith', email: 'alex.smith@example.com' },
      { judgeId: 551, displayName: 'Alex Smith', email: 'alex.smith2@example.com' },
      { judgeId: 552, displayName: 'Alex Smith' },
      { judgeId: 553, displayName: 'Jordan Jones' },
    ]);
    reassignOrder.mockResolvedValueOnce({ judgeId, judgeName: 'Alex Smith' });
    await flushPromises();

    const selector = wrapper.getComponent(VAutocomplete);
    expect(selector.props('itemValue')).toBe('judgeId');
    expect(selector.props('items')).toEqual([
      { judgeId: 549, displayName: 'Assigned Judge' },
      { judgeId: 550, displayName: 'Alex Smith (alex.smith@example.com)' },
      { judgeId: 551, displayName: 'Alex Smith (alex.smith2@example.com)' },
      { judgeId: 552, displayName: 'Alex Smith' },
      { judgeId: 553, displayName: 'Jordan Jones' },
    ]);
    selector.vm.$emit('update:modelValue', judgeId);
    await flushPromises();
    await reassignButton(wrapper).trigger('click');
    const email = judgeId === 550 ? 'alex.smith@example.com' : 'alex.smith2@example.com';
    expect(wrapper.get('[role="dialog"]').text()).toContain(`Alex Smith (${email})?`);
    expect(reassignOrder).not.toHaveBeenCalled();

    await confirmReassignmentButton(wrapper).trigger('click');
    await flushPromises();

    expect(reassignOrder).toHaveBeenCalledExactlyOnceWith(orderId, { judgeId }, expect.any(AbortSignal));
  });

  it('excludes the current assignee and submits only once after explicit action', async () => {
    const mutation = Promise.withResolvers<OrderReassignmentResponse>();
    reassignOrder.mockReturnValueOnce(mutation.promise);
    getOrderAdminDetails.mockResolvedValueOnce(pendingDetails).mockResolvedValueOnce({
      ...pendingDetails,
      ...savedAssignment,
    });
    const { wrapper } = mountReassignment();
    await flushPromises();

    const selector = wrapper.getComponent(VAutocomplete);
    expect(selector.props('items')).toEqual([judgeOptions[1]]);
    expect(selector.props('modelValue')).toBeNull();
    expect(reassignButton(wrapper).props('disabled')).toBe(true);
    selector.vm.$emit('update:modelValue', 550);
    await flushPromises();
    expect(reassignOrder).not.toHaveBeenCalled();

    const action = reassignButton(wrapper);
    action.vm.$emit('click');
    action.vm.$emit('click');
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
    expect(reassignOrder).toHaveBeenCalledExactlyOnceWith(
      orderId,
      { judgeId: 550 },
      expect.any(AbortSignal)
    );
    expect(displayedFields(wrapper)['Assigned To']).toBe('Assigned Judge');

    mutation.resolve(savedAssignment);
    await flushPromises();
    expect(displayedFields(wrapper)['Assigned To']).toBe('New Judge');
    expect(selector.props('modelValue')).toBeNull();
    expect(wrapper.text()).toContain('Order reassigned.');
    expect(getOrderAdminDetails).toHaveBeenCalledTimes(2);
  });

  it('reassigns directly when an older details response omits the warning', async () => {
    const olderDetails = { ...pendingDetails };
    delete olderDetails.automaticReassignmentDaysRemaining;
    const { wrapper } = mountReassignment(olderDetails);
    reassignOrder.mockResolvedValueOnce(savedAssignment);
    await flushPromises();
    wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', 550);
    await flushPromises();
    await reassignButton(wrapper).trigger('click');

    expect(reassignOrder).toHaveBeenCalledExactlyOnceWith(orderId, { judgeId: 550 }, expect.any(AbortSignal));
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
  });

  it.each([
    [2, '2 days remaining before automatic reassignment'],
    [1, '1 day remaining before automatic reassignment'],
    [0, 'This order is already eligible for automatic reassignment.'],
  ] satisfies [number, string][])('warns before submitting with %i days remaining', async (daysRemaining, heading) => {
    const { wrapper } = mountReassignment({ ...pendingDetails, automaticReassignmentDaysRemaining: daysRemaining });
    await flushPromises();
    const selector = wrapper.getComponent(VAutocomplete);
    selector.vm.$emit('update:modelValue', 550);
    await flushPromises();
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);

    await reassignButton(wrapper).trigger('click');
    const text = wrapper.get('[role="dialog"]').text().replace(/\s+/g, ' ');
    expect(text).toContain('Confirm order reassignment');
    expect(text).toContain('Are you sure you want to reassign this order to New Judge?');
    expect(text).toContain(heading);
    expect(text).toContain(daysRemaining === 0
      ? 'during the next scheduled automatic reassignment.'
      : 'Manually reassigning this order will not reset the automatic reassignment period.');
    expect(reassignOrder).not.toHaveBeenCalled();

    const cancel = wrapper.findAllComponents(VBtn).find((button) => button.text() === 'Cancel')!;
    await cancel.trigger('click');
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
    expect(selector.props('modelValue')).toBe(550);
    expect(reassignOrder).not.toHaveBeenCalled();

    await reassignButton(wrapper).trigger('click');
    wrapper.getComponent(VDialog).vm.$emit('update:modelValue', false);
    await flushPromises();
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
    expect(selector.props('modelValue')).toBe(550);
    expect(reassignOrder).not.toHaveBeenCalled();
    expect(getOrderAdminDetails).toHaveBeenCalledOnce();
  });

  it('confirms exactly once and requires a new confirmation after failure', async () => {
    const warningDetails = { ...pendingDetails, automaticReassignmentDaysRemaining: 0 };
    const { wrapper } = mountReassignment(warningDetails);
    getOrderAdminDetails.mockResolvedValueOnce({ ...warningDetails, ...savedAssignment });
    reassignOrder.mockRejectedValueOnce(new Error('Mutation failed')).mockResolvedValueOnce(savedAssignment);
    await flushPromises();
    const selector = wrapper.getComponent(VAutocomplete);
    selector.vm.$emit('update:modelValue', 550);
    await flushPromises();

    await reassignButton(wrapper).trigger('click');
    const confirm = confirmReassignmentButton(wrapper);
    confirm.vm.$emit('click');
    confirm.vm.$emit('click');
    await flushPromises();
    expect(reassignOrder).toHaveBeenCalledExactlyOnceWith(orderId, { judgeId: 550 }, expect.any(AbortSignal));
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
    expect(wrapper.text()).toContain('Unable to reassign the order.');
    expect(selector.props('modelValue')).toBe(550);
    expect(displayedFields(wrapper)['Assigned To']).toBe('Assigned Judge');

    await reassignButton(wrapper).trigger('click');
    expect(wrapper.get('[role="dialog"]').text()).toContain('This order is already eligible');
    expect(reassignOrder).toHaveBeenCalledOnce();
    await confirmReassignmentButton(wrapper).trigger('click');
    await flushPromises();
    expect(reassignOrder).toHaveBeenCalledTimes(2);
    expect(reassignOrder).toHaveBeenLastCalledWith(orderId, { judgeId: 550 }, expect.any(AbortSignal));
    expect(getOrderAdminDetails).toHaveBeenCalledTimes(2);
    expect(displayedFields(wrapper)['Assigned To']).toBe('New Judge');
    expect(wrapper.text()).toContain('Order reassigned.');
    expect(selector.props('modelValue')).toBeNull();
  });

  it.each(['route', 'view permission', 'reassign permission', 'invalid target', 'different target', 'unmount'])(
    'invalidates an open reassignment confirmation after a change in %s',
    async (change) => {
      const warningDetails = { ...pendingDetails, automaticReassignmentDaysRemaining: 2 };
      getOrderAdminDetails.mockResolvedValueOnce(warningDetails).mockResolvedValueOnce({
        ...warningDetails, orderId: nextId,
      });
      const { wrapper, store } = mountReassignment(warningDetails);
      getOrderReassignmentJudges.mockResolvedValueOnce([
        ...judgeOptions,
        { judgeId: 551, displayName: 'Another Judge' },
      ]);
      await flushPromises();
      const selector = wrapper.getComponent(VAutocomplete);
      selector.vm.$emit('update:modelValue', 550);
      await flushPromises();
      await reassignButton(wrapper).trigger('click');
      const staleConfirm = confirmReassignmentButton(wrapper);

      if (change === 'route') {
        await wrapper.setProps({ orderId: nextId });
      } else if (change === 'view permission') {
        store.userInfo!.permissions = [PERMISSIONS.REASSIGN_ORDERS];
      } else if (change === 'reassign permission') {
        store.userInfo!.permissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS];
      } else if (change === 'unmount') {
        wrapper.unmount();
      } else {
        selector.vm.$emit('update:modelValue', change === 'invalid target' ? 500 : 551);
      }
      staleConfirm.vm.$emit('click');
      await flushPromises();

      expect(reassignOrder).not.toHaveBeenCalled();
      if (change !== 'unmount') {
        expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
      }
    }
  );

  it('keeps details visible and can retry a failed active judge listing', async () => {
    const { wrapper } = mountReassignment();
    getOrderReassignmentJudges.mockRejectedValueOnce(new Error('Unavailable'));
    await flushPromises();

    expect(displayedFields(wrapper)['Assigned To']).toBe('Assigned Judge');
    expect(wrapper.text()).toContain('Unable to load active judges.');
    const retry = wrapper.findAllComponents(VBtn).find((button) => button.text() === 'Retry');
    await retry!.trigger('click');
    await flushPromises();

    expect(wrapper.getComponent(VAutocomplete).props('items')).toEqual([judgeOptions[1]]);
    expect(wrapper.text()).not.toContain('Unable to load active judges.');
  });

  it('retains the previous assignee and allows another attempt when the mutation fails', async () => {
    const { wrapper } = mountReassignment();
    reassignOrder.mockRejectedValueOnce(new Error('Mutation failed'));
    await flushPromises();
    wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', 550);
    await flushPromises();
    await reassignButton(wrapper).trigger('click');
    await flushPromises();

    expect(displayedFields(wrapper)['Assigned To']).toBe('Assigned Judge');
    expect(wrapper.text()).toContain('Unable to reassign the order.');
    expect(reassignButton(wrapper).props('disabled')).toBe(false);
  });

  it('keeps the saved assignment when the details refresh fails and retries only the read', async () => {
    getOrderAdminDetails
      .mockResolvedValueOnce(pendingDetails)
      .mockRejectedValueOnce(new Error('Refresh failed'))
      .mockResolvedValueOnce({ ...pendingDetails, ...savedAssignment });
    reassignOrder.mockResolvedValueOnce(savedAssignment);
    const { wrapper } = mountReassignment();
    await flushPromises();

    wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', 550);
    await flushPromises();
    await reassignButton(wrapper).trigger('click');
    await flushPromises();

    expect(displayedFields(wrapper)['Assigned To']).toBe('New Judge');
    expect(wrapper.text()).toContain('Order reassigned. Unable to refresh the order details.');
    expect(reassignButton(wrapper).props('disabled')).toBe(true);
    const retry = wrapper.findAllComponents(VBtn).find((button) => button.text() === 'Retry details');
    await retry!.trigger('click');
    await flushPromises();

    expect(wrapper.text()).toContain('Order reassigned.');
    expect(wrapper.text()).not.toContain('Unable to refresh');
    expect(reassignOrder).toHaveBeenCalledOnce();
  });

  it.each(['route', 'permission', 'unmount'])('ignores an earlier mutation after a %s change', async (change) => {
    const mutation = Promise.withResolvers<OrderReassignmentResponse>();
    getOrderAdminDetails.mockResolvedValueOnce(pendingDetails).mockResolvedValueOnce({
      ...pendingDetails, orderId: nextId, judgeName: 'Other Order Judge',
    });
    reassignOrder.mockReturnValueOnce(mutation.promise);
    const { wrapper, store } = mountReassignment();
    await flushPromises();

    wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', 550);
    await flushPromises();
    await reassignButton(wrapper).trigger('click');
    const signal = reassignOrder.mock.calls[0][2];
    if (change === 'route') {
      await wrapper.setProps({ orderId: nextId });
    } else if (change === 'permission') {
      store.userInfo!.permissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS];
    } else {
      wrapper.unmount();
    }
    mutation.resolve(savedAssignment);
    await flushPromises();

    expect(signal?.aborted).toBe(true);
    expect(getOrderAdminDetails).toHaveBeenCalledTimes(change === 'route' ? 2 : 1);
    if (change === 'route') {
      expect(displayedFields(wrapper)['Assigned To']).toBe('Other Order Judge');
      expect(wrapper.getComponent(VAutocomplete).props('modelValue')).toBeNull();
    } else if (change === 'permission') {
      expect(displayedFields(wrapper)['Assigned To']).toBe('Assigned Judge');
      expect(wrapper.findComponent(VAutocomplete).exists()).toBe(false);
    }
  });

  it('discards a judge list returned after reassignment access is revoked', async () => {
    const listing = Promise.withResolvers<OrderReassignmentJudge[]>();
    const { wrapper, store } = mountReassignment();
    getOrderReassignmentJudges.mockReturnValueOnce(listing.promise);
    await flushPromises();

    const signal = getOrderReassignmentJudges.mock.calls[0][0];
    store.userInfo!.permissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS];
    listing.resolve(judgeOptions);
    await flushPromises();

    expect(signal?.aborted).toBe(true);
    expect(wrapper.findComponent(VAutocomplete).exists()).toBe(false);
    expect(displayedFields(wrapper)['Assigned To']).toBe('Assigned Judge');
  });
});

describe('OrderAdminDetailsView', () => {
  it('loads independently by order ID and displays the administrative details', async () => {
    const request = Promise.withResolvers<OrderAdminDetailsResponse>();
    getOrderAdminDetails.mockReturnValue(request.promise);
    const { wrapper } = mountDetails();

    expect(getOrderAdminDetails).toHaveBeenCalledExactlyOnceWith(
      orderId,
      expect.any(AbortSignal)
    );
    expect(wrapper.get('output').text()).toBe('Loading order details.');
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

  it('displays a blank Signed field when signed is null', async () => {
    getOrderAdminDetails.mockResolvedValue({ ...details, signed: null });
    const { wrapper } = mountDetails();
    await flushPromises();

    expect(displayedFields(wrapper).Signed).toBe('');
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
    expect(wrapper.get('output').text()).toBe('Loading order details.');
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

const deletionPermissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS, PERMISSIONS.DELETE_ORDERS];
const mutationPermissions = [...deletionPermissions, PERMISSIONS.REASSIGN_ORDERS];

function deletionButtons(wrapper: ReturnType<typeof mountDetails>['wrapper']) {
  return wrapper.findAllComponents(VBtn).filter((button) => button.text() === 'Delete Order');
}

async function openDeletionConfirmation(wrapper: ReturnType<typeof mountDetails>['wrapper']) {
  await deletionButtons(wrapper)[0].trigger('click');
  return deletionButtons(wrapper)[1];
}

describe('administrative order deletion', () => {
  it.each([
    [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS],
    reassignmentPermissions,
    [PERMISSIONS.DELETE_ORDERS, PERMISSIONS.REASSIGN_ORDERS],
  ].map((permissions) => ({ permissions })))('does not offer deletion with $permissions', async ({ permissions }) => {
    getOrderAdminDetails.mockResolvedValue(pendingDetails);
    getOrderReassignmentJudges.mockResolvedValue(judgeOptions);
    const { wrapper } = mountDetails({ permissions });
    await flushPromises();

    expect(deletionButtons(wrapper)).toHaveLength(0);
    expect(deleteAdminOrder).not.toHaveBeenCalled();
  });

  it('offers deletion for a processed order but requires explicit confirmation', async () => {
    getOrderAdminDetails.mockResolvedValue(details);
    const { wrapper } = mountDetails({ permissions: mutationPermissions });
    expect(deletionButtons(wrapper)).toHaveLength(0);
    await flushPromises();
    expect(reassignButton(wrapper).props('disabled')).toBe(true);

    await openDeletionConfirmation(wrapper);
    expect(wrapper.get('[role="dialog"]').text()).toContain(`permanently delete order ${orderId}`);
    expect(wrapper.get('[role="dialog"]').text()).toContain('cannot be undone');
    expect(deleteAdminOrder).not.toHaveBeenCalled();
    const cancel = wrapper.findAllComponents(VBtn).find((button) => button.text() === 'Cancel')!;
    await cancel.trigger('click');
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);

    await openDeletionConfirmation(wrapper);
    wrapper.getComponent(VDialog).vm.$emit('update:modelValue', false);
    await flushPromises();
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
    expect(deleteAdminOrder).not.toHaveBeenCalled();
  });

  it('makes one request, blocks reassignment, and retains subdued details even if closing is blocked', async () => {
    const deletion = Promise.withResolvers<void>();
    deleteAdminOrder.mockReturnValueOnce(deletion.promise);
    getOrderAdminDetails.mockResolvedValue(pendingDetails);
    getOrderReassignmentJudges.mockResolvedValue(judgeOptions);
    const { wrapper, store } = mountDetails({ permissions: mutationPermissions });
    await flushPromises();
    wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', 550);
    await flushPromises();
    const reassign = reassignButton(wrapper);

    const confirm = await openDeletionConfirmation(wrapper);
    confirm.vm.$emit('click');
    confirm.vm.$emit('click');
    reassign.vm.$emit('click');
    await flushPromises();
    expect(deleteAdminOrder).toHaveBeenCalledExactlyOnceWith(orderId, expect.any(AbortSignal));
    expect(reassignOrder).not.toHaveBeenCalled();
    expect(reassign.props('disabled')).toBe(true);
    expect(deletionButtons(wrapper)[0].props('loading')).toBe(true);
    expect(displayedFields(wrapper).ID).toBe(orderId);
    expect(wrapper.text()).not.toContain('Order deleted');

    const close = vi.spyOn(window, 'close').mockImplementation(() => {});
    try {
      deletion.resolve();
      await flushPromises();
      expect(close).not.toHaveBeenCalled();
      expect(wrapper.text()).toContain('Order deleted');
      expect(displayedFields(wrapper).ID).toBe(orderId);
      expect(wrapper.get('dl').classes()).toContain('text-medium-emphasis');
      expect(deletionButtons(wrapper)).toHaveLength(0);
      expect(wrapper.findComponent(VAutocomplete).exists()).toBe(false);
      expect(getOrderAdminDetails).toHaveBeenCalledOnce();

      expect(wrapper.get('a').text()).toBe('Close tab');
      await wrapper.get('a').trigger('click');
      expect(close).toHaveBeenCalledOnce();
      expect(wrapper.text()).toContain('If this tab stays open, close it manually.');
      expect(wrapper.text()).toContain('Order deleted');
      expect(deleteAdminOrder).toHaveBeenCalledOnce();

      store.userInfo!.permissions = [PERMISSIONS.DELETE_ORDERS];
      await flushPromises();
      expect(wrapper.find('dl').exists()).toBe(false);
      expect(wrapper.text()).not.toContain('Order deleted');
    } finally {
      close.mockRestore();
    }
  });

  it('does not let a late judge listing restore controls after deletion and resets when viewing another order', async () => {
    const judges = Promise.withResolvers<OrderReassignmentJudge[]>();
    deleteAdminOrder.mockResolvedValueOnce();
    getOrderAdminDetails.mockResolvedValueOnce(pendingDetails).mockResolvedValueOnce({ ...details, orderId: nextId });
    getOrderReassignmentJudges.mockReturnValueOnce(judges.promise);
    const { wrapper } = mountDetails({ permissions: mutationPermissions });
    await flushPromises();
    const judgeSignal = getOrderReassignmentJudges.mock.calls[0][0];
    await (await openDeletionConfirmation(wrapper)).trigger('click');
    await flushPromises();
    expect(judgeSignal?.aborted).toBe(true);
    judges.resolve(judgeOptions);
    await flushPromises();

    expect(wrapper.text()).toContain('Order deleted');
    expect(wrapper.findComponent(VAutocomplete).exists()).toBe(false);
    expect(getOrderAdminDetails).toHaveBeenCalledOnce();

    await wrapper.setProps({ orderId: nextId });
    await flushPromises();
    expect(displayedFields(wrapper).ID).toBe(nextId);
    expect(wrapper.text()).not.toContain('Order deleted');
    expect(deletionButtons(wrapper)).toHaveLength(1);
  });

  it('offers deletion when the active judge listing fails', async () => {
    getOrderAdminDetails.mockResolvedValue(pendingDetails);
    getOrderReassignmentJudges.mockRejectedValueOnce(new Error('Listing unavailable'));
    const { wrapper } = mountDetails({ permissions: mutationPermissions });
    await flushPromises();

    expect(wrapper.text()).toContain('Unable to load active judges.');
    expect(deletionButtons(wrapper)[0].props('disabled')).toBe(false);
  });

  it('keeps the two confirmations mutually exclusive and removes them after deletion', async () => {
    getOrderAdminDetails.mockResolvedValueOnce({ ...pendingDetails, automaticReassignmentDaysRemaining: 1 });
    getOrderReassignmentJudges.mockResolvedValueOnce(judgeOptions);
    deleteAdminOrder.mockResolvedValueOnce();
    const { wrapper } = mountDetails({ permissions: mutationPermissions });
    await flushPromises();
    wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', 550);
    await flushPromises();

    await reassignButton(wrapper).trigger('click');
    expect(deletionButtons(wrapper)[0].props('disabled')).toBe(true);
    wrapper.getComponent(VDialog).vm.$emit('update:modelValue', true);
    await flushPromises();
    expect(wrapper.findAll('[role="dialog"]')).toHaveLength(1);
    expect(wrapper.get('[role="dialog"]').text()).toContain('Confirm order reassignment');
    expect(deleteAdminOrder).not.toHaveBeenCalled();
    expect(reassignOrder).not.toHaveBeenCalled();

    const cancel = wrapper.findAllComponents(VBtn).find((button) => button.text() === 'Cancel')!;
    await cancel.trigger('click');
    const confirmDeletion = await openDeletionConfirmation(wrapper);
    expect(reassignButton(wrapper).props('disabled')).toBe(true);
    reassignButton(wrapper).vm.$emit('click');
    await flushPromises();
    expect(wrapper.findAll('[role="dialog"]')).toHaveLength(1);
    expect(wrapper.get('[role="dialog"]').text()).toContain('Delete order?');

    await confirmDeletion.trigger('click');
    await flushPromises();
    expect(deleteAdminOrder).toHaveBeenCalledExactlyOnceWith(orderId, expect.any(AbortSignal));
    expect(wrapper.text()).toContain('Order deleted');
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
    expect(wrapper.findComponent(VAutocomplete).exists()).toBe(false);
    expect(reassignOrder).not.toHaveBeenCalled();
  });

  it('blocks deletion through a reassignment and its details refresh', async () => {
    const assignment = Promise.withResolvers<OrderReassignmentResponse>();
    const refresh = Promise.withResolvers<OrderAdminDetailsResponse>();
    reassignOrder.mockReturnValueOnce(assignment.promise);
    getOrderAdminDetails.mockResolvedValueOnce(pendingDetails).mockReturnValueOnce(refresh.promise);
    getOrderReassignmentJudges.mockResolvedValue(judgeOptions);
    const { wrapper } = mountDetails({ permissions: mutationPermissions });
    await flushPromises();
    wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', 550);
    await flushPromises();
    await reassignButton(wrapper).trigger('click');

    const action = deletionButtons(wrapper)[0];
    expect(action.props('disabled')).toBe(true);
    await action.trigger('click');
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
    assignment.resolve(savedAssignment);
    await flushPromises();
    expect(action.props('disabled')).toBe(true);

    refresh.resolve({ ...pendingDetails, ...savedAssignment });
    await flushPromises();
    expect(action.props('disabled')).toBe(false);
    expect(deleteAdminOrder).not.toHaveBeenCalled();
  });

  it.each([
    [undefined, 'Could not confirm deletion. Check the order before trying again.'],
    [500, 'Could not confirm deletion. Check the order before trying again.'],
    [401, 'You are not authorized to delete this order.'],
    [403, 'You are not authorized to delete this order.'],
    [404, 'Order not found.'],
  ])('handles deletion failure %s without claiming success', async (status, message) => {
    const error = new AxiosError('Deletion failed', undefined, undefined, undefined,
      status === undefined ? undefined : {
        status, statusText: '', headers: {}, config: { headers: new AxiosHeaders() }, data: null,
      }
    );
    deleteAdminOrder.mockRejectedValueOnce(new CustomAPIError(error.message, error));
    getOrderAdminDetails.mockResolvedValue(details);
    const { wrapper } = mountDetails({ permissions: deletionPermissions });
    await flushPromises();

    await (await openDeletionConfirmation(wrapper)).trigger('click');
    await flushPromises();

    expect(wrapper.text()).toContain(message);
    expect(wrapper.text()).not.toContain('Order deleted');
    expect(deleteAdminOrder).toHaveBeenCalledOnce();
    if (status === 404) {
      expect(wrapper.find('dl').exists()).toBe(false);
      expect(deletionButtons(wrapper)).toHaveLength(0);
    } else {
      expect(displayedFields(wrapper).ID).toBe(orderId);
      expect(wrapper.get('dl').classes()).not.toContain('text-medium-emphasis');
      expect(deletionButtons(wrapper)[0].props('disabled')).toBe(false);
    }
  });

  it.each(['route', 'permission'])('clears an open confirmation on a %s change', async (change) => {
    getOrderAdminDetails.mockResolvedValueOnce(details).mockResolvedValueOnce({ ...details, orderId: nextId });
    const { wrapper, store } = mountDetails({ permissions: deletionPermissions });
    await flushPromises();
    const staleConfirm = await openDeletionConfirmation(wrapper);

    if (change === 'route') {
      await wrapper.setProps({ orderId: nextId });
    } else {
      store.userInfo!.permissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS];
    }
    await flushPromises();
    staleConfirm.vm.$emit('click');

    expect(wrapper.find('[role="dialog"]').exists()).toBe(false);
    expect(deleteAdminOrder).not.toHaveBeenCalled();
  });

  it.each(['route', 'delete permission', 'details permission', 'unmount'])(
    'aborts deletion and ignores a late success after a %s change', async (change) => {
      const deletion = Promise.withResolvers<void>();
      deleteAdminOrder.mockReturnValueOnce(deletion.promise);
      getOrderAdminDetails.mockResolvedValueOnce(details).mockResolvedValueOnce({ ...details, orderId: nextId });
      const { wrapper, store } = mountDetails({ permissions: deletionPermissions });
      await flushPromises();
      await (await openDeletionConfirmation(wrapper)).trigger('click');
      const signal = deleteAdminOrder.mock.calls[0][1];

      if (change === 'route') {
        await wrapper.setProps({ orderId: nextId });
      } else if (change === 'delete permission') {
        store.userInfo!.permissions = [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS];
      } else if (change === 'details permission') {
        store.userInfo!.permissions = [PERMISSIONS.DELETE_ORDERS];
      } else {
        wrapper.unmount();
      }
      deletion.resolve();
      await flushPromises();

      expect(signal?.aborted).toBe(true);
      expect(getOrderAdminDetails).toHaveBeenCalledTimes(change === 'route' ? 2 : 1);
      if (change !== 'unmount') expect(wrapper.text()).not.toContain('Order deleted');
      if (change === 'route') expect(displayedFields(wrapper).ID).toBe(nextId);
      if (change === 'delete permission') expect(displayedFields(wrapper).ID).toBe(orderId);
      if (change === 'details permission') expect(wrapper.find('dl').exists()).toBe(false);
    }
  );
});
