import OrderSearchView from '@/components/orders/OrderSearchView.vue';
import { PERMISSIONS } from '@/constants/permissions';
import type { LookupService } from '@/services/LookupService';
import type { OrderService } from '@/services/OrderService';
import { useCommonStore, useSnackbarStore } from '@/stores';
import {
  OrderReviewStatus,
  type LookupCode,
  type UserInfo,
} from '@/types/common';
import type {
  OrderSearchJudgesResponse,
  OrderSearchResponse,
  OrderSearchRow,
} from '@/types/OrderSearch';
import { flushPromises, mount } from '@vue/test-utils';
import { createPinia } from 'pinia';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createMemoryHistory, createRouter, type Router } from 'vue-router';
import { createVuetify } from 'vuetify';
import {
  VAlert,
  VAutocomplete,
  VBtn,
  VCol,
  VContainer,
  VDataTableServer,
  VDefaultsProvider,
  VForm,
  VRow,
  VSelect,
  VTextField,
} from 'vuetify/components';

const service = {
  searchOrders: vi.fn<OrderService['searchOrders']>(),
  getOrderSearchJudges: vi.fn<OrderService['getOrderSearchJudges']>(),
  exportOrders: vi.fn<OrderService['exportOrders']>(),
};
const lookupService = {
  getOrderTypes: vi.fn<LookupService['getOrderTypes']>(),
  getOrderPriorities: vi.fn<LookupService['getOrderPriorities']>(),
  getOrderStatuses: vi.fn<LookupService['getOrderStatuses']>(),
  getOrderSubmitStatuses: vi.fn<LookupService['getOrderSubmitStatuses']>(),
};
const lookupCode = (code: string, description: string): LookupCode => ({
  codeType: 'Order',
  code,
  shortDesc: description,
  longDesc: description,
});
const firstId = '0123456789abcdef01234567';
const secondId = '0123456789abcdef01234568';
const defaultPage = {
  page: 1,
  pageSize: 50,
  sortField: 'Received',
  descending: true,
};
const exportPermissions = [PERMISSIONS.SEARCH_ORDERS, PERMISSIONS.EXPORT_ORDERS];
const emptyResponse = { records: [], totalCount: 0 };
const response = (orderId = firstId): OrderSearchResponse => ({
  records: [{ orderId, packageNumber: 0 }],
  totalCount: 128,
});

function mountView(
  permissions: string[] = [PERMISSIONS.SEARCH_ORDERS],
  router?: Router
) {
  const pinia = createPinia();
  const store = useCommonStore(pinia);
  store.userInfo = { judgeId: 777, permissions } as UserInfo;
  const vuetify = createVuetify({
    components: {
      VAlert,
      VAutocomplete,
      VBtn,
      VCol,
      VContainer,
      VDataTableServer,
      VDefaultsProvider,
      VForm,
      VRow,
      VSelect,
      VTextField,
    },
    aliases: { VBtnTertiary: VBtn, VBtnSecondary: VBtn },
    display: { mobileBreakpoint: 'xs' },
    defaults: { VSelect: { clearable: true } },
  });
  const wrapper = mount(OrderSearchView, {
    global: {
      plugins: router ? [pinia, vuetify, router] : [pinia, vuetify],
      provide: { orderService: service, lookupService },
      stubs: { Banner: true },
    },
  });
  mountedViews.add(wrapper);
  return { wrapper, store, snackbar: useSnackbarStore(pinia) };
}

type ViewWrapper = ReturnType<typeof mountView>['wrapper'];
const mountedViews = new Set<ViewWrapper>();
function unmountView(wrapper: ViewWrapper) {
  mountedViews.delete(wrapper);
  wrapper.unmount();
}

const submit = (wrapper: ViewWrapper) => wrapper.get('form').trigger('submit');
const button = (wrapper: ViewWrapper, name: string) =>
  wrapper.findAll('button').find((candidate) => candidate.text() === name);
const select = (wrapper: ViewWrapper, label: string) =>
  wrapper
    .findAllComponents(VSelect)
    .find((field) => field.props('label') === label)!;
const nextPage = (wrapper: ViewWrapper) =>
  wrapper
    .get('.v-data-table-footer button[aria-label="Next page"]')
    .trigger('click');
const sortBy = (wrapper: ViewWrapper, column: string) =>
  wrapper
    .findAll('th')
    .find((heading) => heading.text() === column)!
    .trigger('click');

function watchDownloads() {
  const csv = new Blob(['\ufeffID\r\n'], { type: 'text/csv;charset=utf-8' });
  const createUrl = vi
    .spyOn(URL, 'createObjectURL')
    .mockReturnValue('blob:orders');
  const revokeUrl = vi
    .spyOn(URL, 'revokeObjectURL')
    .mockImplementation(() => {});
  const clicked: HTMLAnchorElement[] = [];
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(
    function (this: HTMLAnchorElement) {
      clicked.push(this);
    }
  );
  return { csv, createUrl, revokeUrl, clicked };
}

beforeEach(() => {
  service.getOrderSearchJudges.mockResolvedValue({ assignedJudges: [] });
  service.searchOrders.mockResolvedValue(response());
  lookupService.getOrderTypes.mockResolvedValue([
    lookupCode('PFA', 'Family Order'),
    lookupCode('PFM', 'Family Desk Order'),
    lookupCode('PSC', 'Small Claims Order'),
    lookupCode('PSM', 'Small Claims Desk Order'),
  ]);
  lookupService.getOrderPriorities.mockResolvedValue([
    lookupCode('OTHR', 'Other'),
    lookupCode('CRTD', 'Court Directed'),
    lookupCode('PRO', 'Protection Orders'),
    lookupCode('NoPriority', 'No Priority'),
  ]);
  lookupService.getOrderStatuses.mockResolvedValue([
    lookupCode('Unapproved', 'Unapproved'),
    lookupCode('Pending', 'Pending'),
    lookupCode('Approved', 'Approved'),
    lookupCode('AwaitingDocumentation', 'Awaiting Documentation'),
    lookupCode('OrderMade', 'Order Made'),
  ]);
  lookupService.getOrderSubmitStatuses.mockResolvedValue([
    lookupCode('Pending', 'Pending'),
    lookupCode('Sending', 'Sending'),
    lookupCode('Submitted', 'Submitted'),
    lookupCode('Error', 'Error'),
  ]);
});

afterEach(() => {
  for (const wrapper of mountedViews) unmountView(wrapper);
  vi.restoreAllMocks();
});

describe('OrderSearchView', () => {
  it('links order IDs in a new tab only while the user has details permission', async () => {
    const router = createRouter({
      history: createMemoryHistory('/jasper/'),
      routes: [
        { path: '/order-search', name: 'OrderSearch', component: {} },
        {
          path: '/order-search/:orderId',
          name: 'OrderAdminDetails',
          component: {},
        },
      ],
    });
    await router.push({ name: 'OrderSearch' });
    const { wrapper, store } = mountView(
      [PERMISSIONS.SEARCH_ORDERS, PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS],
      router
    );
    await wrapper.get('input[type="text"]').setValue(firstId);
    await submit(wrapper);
    await flushPromises();

    const link = wrapper.get('tbody a.order-search-wrap');
    expect(link.text()).toBe(firstId);
    expect(link.attributes()).toMatchObject({
      href: `/jasper/order-search/${firstId}`,
      target: '_blank',
      rel: 'noopener',
    });
    wrapper.element.addEventListener('click', (event) => event.preventDefault(), {
      once: true,
    });
    await link.trigger('click');
    expect(router.currentRoute.value.name).toBe('OrderSearch');
    expect(service.searchOrders).toHaveBeenCalledOnce();

    store.userInfo!.permissions = [PERMISSIONS.SEARCH_ORDERS];
    await flushPromises();
    expect(wrapper.find('tbody a').exists()).toBe(false);
    expect(wrapper.get('tbody span.order-search-wrap').text()).toBe(firstId);
    expect(service.searchOrders).toHaveBeenCalledOnce();
  });

  it('loads judge options independently of an unrestricted search', async () => {
    const judges = Promise.withResolvers<OrderSearchJudgesResponse>();
    service.getOrderSearchJudges.mockReturnValueOnce(judges.promise);
    const { wrapper, store } = mountView();
    expect(service.getOrderSearchJudges).toHaveBeenCalledOnce();
    for (const getCodes of Object.values(lookupService)) {
      expect(getCodes).toHaveBeenCalledOnce();
    }
    expect(service.searchOrders).not.toHaveBeenCalled();
    expect(wrapper.find('table').exists()).toBe(false);
    expect(wrapper.text()).not.toContain('matching orders');
    expect(button(wrapper, 'Export to CSV')).toBeUndefined();

    store.userInfo!.judgeId = 888;
    await submit(wrapper);
    expect(service.searchOrders).toHaveBeenCalledExactlyOnceWith(
      {
        orderId: undefined,
        packageNumber: undefined,
        receivedFrom: undefined,
        receivedTo: undefined,
      },
      defaultPage,
      expect.any(AbortSignal)
    );

    judges.resolve({
      assignedJudges: [
        { judgeId: 51, displayName: 'Historical Judge' },
        { judgeId: 52, displayName: 'Historical Judge' },
        { judgeId: 0 },
        { judgeId: 53, displayName: null },
      ],
    });
    await flushPromises();
    expect(wrapper.getComponent(VAutocomplete).props('items')).toEqual([
      { title: 'Historical Judge', value: 51 },
      { title: 'Historical Judge', value: 52 },
      { title: '0', value: 0 },
      { title: '53', value: 53 },
    ]);
    expect(wrapper.text()).toContain('128 matching orders');
    expect(button(wrapper, 'Export to CSV')).toBeUndefined();
  });

  it('allows other filters when judge options fail', async () => {
    service.getOrderSearchJudges.mockRejectedValueOnce(
      new Error('Judges failed')
    );
    const { wrapper } = mountView();
    await flushPromises();

    expect(wrapper.text()).toContain(
      'Assigned judge options could not be loaded'
    );
    expect(wrapper.getComponent(VAutocomplete).props('disabled')).toBe(true);
    for (const label of ['Type', 'Priority', 'Status', 'Submit Status']) {
      expect(select(wrapper, label).props('disabled')).toBe(false);
      expect(select(wrapper, label).props('items')).not.toHaveLength(0);
    }
    await submit(wrapper);
    expect(service.searchOrders).toHaveBeenCalledOnce();
  });

  it('uses new backend codes and labels for selections and search results', async () => {
    const options = [
      { label: 'Type', code: lookupCode('NewType', 'New Type') },
      { label: 'Priority', code: lookupCode('NewPriority', 'New Priority') },
      { label: 'Status', code: lookupCode('NewStatus', 'New Status') },
      {
        label: 'Submit Status',
        code: lookupCode('NewSubmitStatus', 'New Submit Status'),
      },
    ] as const;
    lookupService.getOrderTypes.mockResolvedValueOnce([options[0].code]);
    lookupService.getOrderPriorities.mockResolvedValueOnce([options[1].code]);
    lookupService.getOrderStatuses.mockResolvedValueOnce([options[2].code]);
    lookupService.getOrderSubmitStatuses.mockResolvedValueOnce([options[3].code]);
    const criteria = {
      orderTypeCode: 'NewType',
      priorityCode: 'NewPriority',
      status: 'NewStatus',
      submitStatus: 'NewSubmitStatus',
    };
    service.searchOrders.mockResolvedValueOnce({
      records: [{ orderId: firstId, ...criteria }],
      totalCount: 1,
    });

    const { wrapper } = mountView();
    await flushPromises();
    for (const { label, code } of options) {
      const control = select(wrapper, label);
      expect(control.props('items')).toEqual([code]);
      expect(control.props('itemTitle')).toBe('shortDesc');
      expect(control.props('itemValue')).toBe('code');
      control.vm.$emit('update:modelValue', code.code);
    }
    await flushPromises();
    for (const { label, code } of options) {
      expect(select(wrapper, label).text()).toContain(code.shortDesc);
    }
    expect(service.searchOrders).not.toHaveBeenCalled();
    await submit(wrapper);
    await flushPromises();

    expect(service.searchOrders).toHaveBeenCalledExactlyOnceWith(
      expect.objectContaining(criteria),
      defaultPage,
      expect.any(AbortSignal)
    );
    expect(wrapper.findAll('tbody td').slice(3, 7).map((cell) => cell.text())).toEqual(
      options.map(({ code }) => code.shortDesc)
    );
  });

  it('keeps independent lookups, unfiltered results and CSV available after a code lookup fails', async () => {
    const types = Promise.withResolvers<LookupCode[]>();
    lookupService.getOrderTypes.mockReturnValueOnce(types.promise);
    lookupService.getOrderStatuses.mockResolvedValueOnce([]);
    service.searchOrders.mockResolvedValueOnce({
      records: [{ orderId: firstId, orderTypeCode: 'PFA', priorityCode: 'OTHR' }],
      totalCount: 1,
    });
    const { wrapper } = mountView(exportPermissions);
    const { csv, createUrl } = watchDownloads();
    service.exportOrders.mockResolvedValueOnce(csv);
    await flushPromises();

    expect(select(wrapper, 'Type').props('loading')).toBe(true);
    expect(select(wrapper, 'Priority').props('items')).toContainEqual(
      lookupCode('NoPriority', 'No Priority')
    );
    expect(select(wrapper, 'Priority').props('disabled')).toBe(false);
    expect(select(wrapper, 'Status').props('items')).toEqual([]);
    expect(select(wrapper, 'Status').props('disabled')).toBe(false);
    expect(wrapper.text()).not.toContain(
      'Some order filter options could not be loaded'
    );
    types.reject(new Error('Type options unavailable'));
    await flushPromises();

    expect(select(wrapper, 'Type').props('loading')).toBe(false);
    expect(select(wrapper, 'Type').props('disabled')).toBe(true);
    expect(wrapper.text()).toContain(
      'Some order filter options could not be loaded'
    );
    expect(select(wrapper, 'Submit Status').props('items')).not.toHaveLength(0);
    expect(wrapper.getComponent(VAutocomplete).props('disabled')).toBe(false);
    expect(service.searchOrders).not.toHaveBeenCalled();
    await submit(wrapper);
    await flushPromises();
    expect(service.searchOrders).toHaveBeenCalledExactlyOnceWith(
      {
        orderId: undefined,
        packageNumber: undefined,
        receivedFrom: undefined,
        receivedTo: undefined,
      },
      defaultPage,
      expect.any(AbortSignal)
    );
    expect(wrapper.findAll('tbody td').slice(3, 5).map((cell) => cell.text())).toEqual(
      ['PFA', 'Other']
    );
    await button(wrapper, 'Export to CSV')!.trigger('click');
    await flushPromises();
    expect(createUrl).toHaveBeenCalledExactlyOnceWith(csv);
  });

  it('uses submitted criteria across pagination and sorting', async () => {
    const { wrapper } = mountView();
    await wrapper.get('input[type="text"]').setValue(` ${firstId} `);
    await wrapper.get('#order-search-package').setValue('0');
    await wrapper.get('#order-search-from').setValue('2026-01-05');
    await wrapper.get('#order-search-to').setValue('2026-07-06');
    wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', 0);
    select(wrapper, 'Type').vm.$emit('update:modelValue', 'PSC');
    select(wrapper, 'Priority').vm.$emit('update:modelValue', 'NoPriority');
    select(wrapper, 'Status').vm.$emit(
      'update:modelValue',
      OrderReviewStatus.AwaitingDocumentation
    );
    select(wrapper, 'Submit Status').vm.$emit('update:modelValue', 'Sending');
    select(wrapper, 'Signed').vm.$emit('update:modelValue', false);

    await submit(wrapper);
    await flushPromises();
    const submitted = {
      orderId: firstId,
      packageNumber: 0,
      judgeId: 0,
      orderTypeCode: 'PSC',
      priorityCode: 'NoPriority',
      status: 'AwaitingDocumentation',
      submitStatus: 'Sending',
      signed: false,
      receivedFrom: '2026-01-05',
      receivedTo: '2026-07-06',
    };
    expect(service.searchOrders).toHaveBeenNthCalledWith(
      1,
      submitted,
      defaultPage,
      expect.any(AbortSignal)
    );
    await wrapper.get('input[type="text"]').setValue(secondId);
    select(wrapper, 'Signed').vm.$emit('update:modelValue', true);
    expect(service.searchOrders).toHaveBeenCalledOnce();

    await nextPage(wrapper);
    await flushPromises();
    expect(service.searchOrders).toHaveBeenNthCalledWith(
      2,
      submitted,
      { ...defaultPage, page: 2 },
      expect.any(AbortSignal)
    );
    await sortBy(wrapper, 'Package #');
    await flushPromises();
    const sorted = {
      ...defaultPage,
      sortField: 'PackageNumber',
      descending: false,
    };
    expect(service.searchOrders).toHaveBeenNthCalledWith(
      3,
      submitted,
      sorted,
      expect.any(AbortSignal)
    );

    await nextPage(wrapper);
    await flushPromises();
    wrapper
      .getComponent(VDataTableServer)
      .getComponent(VSelect)
      .vm.$emit('update:modelValue', 25);
    await flushPromises();
    expect(service.searchOrders).toHaveBeenNthCalledWith(
      5,
      submitted,
      { ...sorted, pageSize: 25 },
      expect.any(AbortSignal)
    );
    expect(service.searchOrders).toHaveBeenCalledTimes(5);

    await button(wrapper, 'Reset')!.trigger('click');
    expect(wrapper.find('table').exists()).toBe(false);
    expect(wrapper.get('input').element.value).toBe('');
    expect(select(wrapper, 'Signed').props('modelValue')).toBeNull();
    expect(service.getOrderSearchJudges).toHaveBeenCalledOnce();
    for (const getCodes of Object.values(lookupService)) {
      expect(getCodes).toHaveBeenCalledOnce();
    }
    expect(service.searchOrders).toHaveBeenCalledTimes(5);
    await submit(wrapper);
    expect(service.searchOrders).toHaveBeenLastCalledWith(
      expect.objectContaining({ orderId: undefined, receivedFrom: undefined }),
      defaultPage,
      expect.any(AbortSignal)
    );
  });

  it('validates malformed filters and preserves a From-only BC date', async () => {
    const { wrapper } = mountView();
    const id = wrapper.get('input[type="text"]');
    await id.setValue('bad-id');
    await wrapper.get('#order-search-package').setValue('1.5');
    await wrapper.get('#order-search-from').setValue('2026-07-01');
    await wrapper.get('#order-search-to').setValue('2026-06-30');
    await submit(wrapper);
    expect(wrapper.text()).toContain('24-character hexadecimal order ID');
    expect(wrapper.text()).toContain('Enter a whole number');
    expect(wrapper.text()).toContain(
      'Received To must be on or after Received From.'
    );
    expect(service.searchOrders).not.toHaveBeenCalled();

    await button(wrapper, 'Reset')!.trigger('click');
    expect(wrapper.text()).not.toContain(
      'Received To must be on or after Received From.'
    );
    await wrapper.get('#order-search-from').setValue('2026-07-01');
    await submit(wrapper);
    expect(service.searchOrders).toHaveBeenCalledWith(
      expect.objectContaining({
        receivedFrom: '2026-07-01',
        receivedTo: undefined,
      }),
      defaultPage,
      expect.any(AbortSignal)
    );
  });

  it('distinguishes initial, empty and failed searches', async () => {
    const { wrapper } = mountView(exportPermissions);
    expect(button(wrapper, 'Export to CSV')).toBeUndefined();
    await submit(wrapper);
    await flushPromises();
    expect(button(wrapper, 'Export to CSV')).toBeDefined();

    service.searchOrders.mockRejectedValueOnce(new Error('Search failed'));
    await submit(wrapper);
    await flushPromises();
    expect(wrapper.text()).toContain('Orders could not be loaded');
    expect(wrapper.text()).not.toContain(firstId);
    expect(wrapper.text()).not.toContain('No matching orders.');
    expect(button(wrapper, 'Export to CSV')).toBeUndefined();

    service.searchOrders.mockResolvedValueOnce(emptyResponse);
    await submit(wrapper);
    await flushPromises();
    expect(wrapper.text()).toContain('No matching orders.');
    expect(wrapper.text()).toContain('0 matching orders');
    expect(wrapper.text()).not.toContain('Orders could not be loaded');
    expect(button(wrapper, 'Export to CSV')).toBeUndefined();
  });

  it('ignores superseded responses and invalidates requests on Reset', async () => {
    const older = Promise.withResolvers<OrderSearchResponse>();
    const newer = Promise.withResolvers<OrderSearchResponse>();
    service.searchOrders
      .mockReturnValueOnce(older.promise)
      .mockReturnValueOnce(newer.promise);
    const { wrapper } = mountView();
    await submit(wrapper);
    await wrapper.get('input[type="text"]').setValue(secondId);
    await submit(wrapper);
    expect(service.searchOrders.mock.calls[0][2]?.aborted).toBe(true);
    older.resolve(response());
    await flushPromises();
    expect(wrapper.getComponent(VDataTableServer).props('loading')).toBe(true);
    expect(wrapper.text()).not.toContain(firstId);

    newer.resolve(response(secondId));
    await flushPromises();
    expect(wrapper.text()).toContain(secondId);
    expect(wrapper.getComponent(VDataTableServer).props('loading')).toBe(false);

    const outstanding = Promise.withResolvers<OrderSearchResponse>();
    service.searchOrders.mockReturnValueOnce(outstanding.promise);
    await nextPage(wrapper);
    await button(wrapper, 'Reset')!.trigger('click');
    expect(service.searchOrders.mock.calls[2][2]?.aborted).toBe(true);
    outstanding.resolve(response());
    await flushPromises();
    expect(wrapper.find('table').exists()).toBe(false);
    expect(service.searchOrders).toHaveBeenCalledTimes(3);
  });

  it('keeps the latest successful search when an older search rejects', async () => {
    const older = Promise.withResolvers<OrderSearchResponse>();
    const newer = Promise.withResolvers<OrderSearchResponse>();
    service.searchOrders
      .mockReturnValueOnce(older.promise)
      .mockReturnValueOnce(newer.promise);
    const { wrapper } = mountView(exportPermissions);
    const id = wrapper.get('input[type="text"]');
    await id.setValue(firstId);
    await submit(wrapper);
    await id.setValue(secondId);
    await submit(wrapper);

    newer.resolve({ ...response(secondId), totalCount: 67 });
    await flushPromises();
    expect(wrapper.getComponent(VDataTableServer).props('loading')).toBe(false);

    older.reject(new Error('Older search failed'));
    await flushPromises();

    expect(wrapper.get('tbody').text()).toContain(secondId);
    expect(wrapper.get('tbody').text()).not.toContain(firstId);
    expect(wrapper.get('section output').text()).toBe('67 matching orders');
    expect(wrapper.text()).not.toContain('Orders could not be loaded');
    expect(wrapper.getComponent(VDataTableServer).props('loading')).toBe(false);
    const exportButton = button(wrapper, 'Export to CSV');
    expect(exportButton).toBeDefined();
    expect(exportButton?.attributes('disabled')).toBeUndefined();

    await nextPage(wrapper);
    await flushPromises();
    expect(service.searchOrders).toHaveBeenNthCalledWith(
      3,
      expect.objectContaining({ orderId: secondId }),
      { ...defaultPage, page: 2 },
      expect.any(AbortSignal)
    );
  });

  it('supersedes pending pagination with a sort change', async () => {
    const { wrapper } = mountView();
    await submit(wrapper);
    await flushPromises();
    const page = Promise.withResolvers<OrderSearchResponse>();
    service.searchOrders
      .mockReturnValueOnce(page.promise)
      .mockResolvedValueOnce(response(secondId));
    await nextPage(wrapper);
    await sortBy(wrapper, 'Status');
    await flushPromises();
    expect(service.searchOrders).toHaveBeenCalledTimes(3);
    expect(service.searchOrders.mock.calls[1][2]?.aborted).toBe(true);
    expect(wrapper.text()).toContain(secondId);

    page.resolve(response(firstId));
    await flushPromises();
    expect(wrapper.text()).toContain(secondId);
    expect(wrapper.text()).not.toContain(firstId);
    expect(wrapper.getComponent(VDataTableServer).props('loading')).toBe(false);
  });

  it('reloads the last valid page when the matching count shrinks', async () => {
    const { wrapper } = mountView();
    await submit(wrapper);
    await flushPromises();
    service.searchOrders
      .mockResolvedValueOnce({ records: [], totalCount: 1 })
      .mockResolvedValueOnce({
        records: [{ orderId: secondId }],
        totalCount: 1,
      });

    await nextPage(wrapper);
    await flushPromises();
    expect(service.searchOrders).toHaveBeenCalledTimes(3);
    expect(service.searchOrders.mock.calls[2][1]).toEqual(defaultPage);
    expect(wrapper.text()).toContain(secondId);
    expect(wrapper.text()).not.toContain('No matching orders.');
  });

  it.each([
    { column: 'Type', sortField: 'OrderType' },
    { column: 'Priority', sortField: 'Priority' },
  ])(
    'sorts by $column with applied criteria and restores the default when cleared',
    async ({ column, sortField }) => {
      const { wrapper } = mountView();
      const orderId = wrapper.get('input[type="text"]');
      await orderId.setValue(firstId);
      await submit(wrapper);
      await flushPromises();
      await orderId.setValue(secondId);
      const applied = expect.objectContaining({ orderId: firstId });

      await nextPage(wrapper);
      await flushPromises();
      await sortBy(wrapper, column);
      await flushPromises();
      const ascending = { ...defaultPage, sortField, descending: false };
      expect(service.searchOrders).toHaveBeenNthCalledWith(
        3,
        applied,
        ascending,
        expect.any(AbortSignal)
      );

      await nextPage(wrapper);
      await flushPromises();
      await sortBy(wrapper, column);
      await flushPromises();
      expect(service.searchOrders).toHaveBeenNthCalledWith(
        5,
        applied,
        { ...ascending, descending: true },
        expect.any(AbortSignal)
      );

      const table = wrapper.getComponent(VDataTableServer);
      table.vm.$emit('update:options', {
        page: 1,
        itemsPerPage: 50,
        sortBy: [],
        groupBy: [],
        search: undefined,
      });
      await flushPromises();

      expect(service.searchOrders).toHaveBeenCalledTimes(6);
      expect(service.searchOrders).toHaveBeenLastCalledWith(
        applied,
        defaultPage,
        expect.any(AbortSignal)
      );
      expect(table.props('sortBy')).toEqual([
        { key: 'receivedUtc', order: 'desc' },
      ]);
    }
  );

  it('renders reporting columns, stored values and UTC−7 timestamps', async () => {
    const records: OrderSearchRow[] = [
      {
        orderId: firstId,
        packageNumber: 0,
        judgeName: 'Historical Judge',
        orderTypeCode: 'PFA',
        priorityCode: 'OTHR',
        status: 'Unapproved',
        submitStatus: 'Pending',
        signed: false,
        receivedUtc: '2026-01-10T04:30:00Z',
      },
      {
        orderId: secondId,
        packageNumber: 0,
        orderTypeCode: 'PFM',
        priorityCode: 'CRTD',
        status: 'Pending',
        submitStatus: 'Sending',
        signed: true,
        receivedUtc: '2026-07-10T04:30:00+00:00',
      },
      {
        orderId: 'order3',
        orderTypeCode: 'PSC',
        priorityCode: 'PRO',
        status: 'Approved',
        submitStatus: 'Submitted',
        signed: null,
      },
      {
        orderId: 'order4',
        packageNumber: null,
        judgeId: null,
        judgeName: null,
        orderTypeCode: 'PSM',
        priorityCode: null,
        status: 'AwaitingDocumentation',
        submitStatus: 'Error',
        receivedUtc: null,
      },
      {
        orderId: 'order5',
        orderTypeCode: 'Legacy Type',
        priorityCode: 'Legacy Priority',
        status: 'OrderMade',
        submitStatus: 19,
      },
      { orderId: 'order6', orderTypeCode: null, status: 99, submitStatus: null },
    ];
    service.searchOrders.mockResolvedValueOnce({ records, totalCount: 128 });
    const { wrapper } = mountView();
    await submit(wrapper);
    await flushPromises();
    const headings = wrapper.findAll('thead th');
    expect(headings.map((heading) => heading.text())).toEqual([
      'ID',
      'Package #',
      'Judge Assigned To',
      'Type',
      'Priority',
      'Status',
      'Submit Status',
      'Signed',
      'Received Date/Time',
    ]);
    expect(
      headings
        .filter((heading) => !heading.classes('v-data-table__th--sortable'))
        .map((heading) => heading.text())
    ).toEqual(['Judge Assigned To']);
    const rows = wrapper.findAll('tbody tr');
    const cells = rows.map((row) => row.findAll('td').map((cell) => cell.text()));
    expect(cells).toEqual([
      [
        firstId,
        '0',
        'Historical Judge',
        'Family Order',
        'Other',
        'Unapproved',
        'Pending',
        '',
        '09-Jan-2026 9:30 PM',
      ],
      [
        secondId,
        '0',
        '',
        'Family Desk Order',
        'Court Directed',
        'Pending',
        'Sending',
        '',
        '09-Jul-2026 9:30 PM',
      ],
      [
        'order3',
        '',
        '',
        'Small Claims Order',
        'Protection Orders',
        'Approved',
        'Submitted',
        '',
        '',
      ],
      [
        'order4',
        '',
        '',
        'Small Claims Desk Order',
        '',
        'Awaiting Documentation',
        'Error',
        '',
        '',
      ],
      [
        'order5',
        '',
        '',
        'Legacy Type',
        'Legacy Priority',
        'Order Made',
        '19',
        '',
        '',
      ],
      ['order6', '', '', '', '', '99', '', '', ''],
    ]);
    const checkboxes = wrapper.findAll<HTMLInputElement>(
      'tbody input[type="checkbox"]'
    );
    expect(
      checkboxes.map(({ element }) => [element.checked, element.disabled])
    ).toEqual([
      [false, true],
      [true, true],
    ]);
    expect(wrapper.find('tbody a').exists()).toBe(false);
    expect(wrapper.getComponent(VDataTableServer).props('itemValue')).toBe(
      'orderId'
    );
  });

  it('does not initialize reporting for an export-only user', () => {
    const { wrapper } = mountView([PERMISSIONS.EXPORT_ORDERS]);
    expect(wrapper.find('form').exists()).toBe(false);
    expect(button(wrapper, 'Export to CSV')).toBeUndefined();
    expect(service.getOrderSearchJudges).not.toHaveBeenCalled();
    for (const getCodes of Object.values(lookupService)) {
      expect(getCodes).not.toHaveBeenCalled();
    }
    expect(service.searchOrders).not.toHaveBeenCalled();
  });

  it('downloads the applied search CSV once and cleans up the link and URL', async () => {
    const { wrapper } = mountView(exportPermissions);
    const { csv, createUrl, revokeUrl, clicked } = watchDownloads();
    const pending = Promise.withResolvers<Blob>();
    service.exportOrders.mockReturnValueOnce(pending.promise);
    await wrapper.get('input[type="text"]').setValue(firstId);
    await submit(wrapper);
    await flushPromises();
    await sortBy(wrapper, 'Priority');
    await flushPromises();
    await nextPage(wrapper);
    await flushPromises();
    await wrapper.get('input[type="text"]').setValue(secondId);

    const exportButton = button(wrapper, 'Export to CSV')!;
    await Promise.all([
      exportButton.trigger('click'),
      exportButton.trigger('click'),
    ]);
    expect(service.exportOrders).toHaveBeenCalledExactlyOnceWith(
      {
        orderId: firstId,
        packageNumber: undefined,
        receivedFrom: undefined,
        receivedTo: undefined,
      },
      expect.any(AbortSignal)
    );
    expect(exportButton.attributes('disabled')).toBeDefined();
    pending.resolve(csv);
    await flushPromises();
    expect(service.searchOrders).toHaveBeenCalledTimes(3);
    expect(createUrl).toHaveBeenCalledExactlyOnceWith(csv);
    expect(clicked).toHaveLength(1);
    expect(clicked[0].download).toMatch(
      /^jasper_eorders_export-\d{2}-\d{2}-\d{4}\.csv$/
    );
    expect(clicked[0].isConnected).toBe(false);
    await vi.waitFor(() =>
      expect(revokeUrl).toHaveBeenCalledExactlyOnceWith('blob:orders')
    );
    expect(exportButton.attributes('disabled')).toBeUndefined();
  });

  it.each(['request failure', 'JSON response'])(
    'reports an export %s without a download',
    async (failure) => {
      const { wrapper, snackbar } = mountView(exportPermissions);
      const { createUrl } = watchDownloads();
      if (failure === 'request failure') {
        service.exportOrders.mockRejectedValueOnce(new Error('Export failed'));
      } else {
        service.exportOrders.mockResolvedValueOnce(
          new Blob(['{}'], { type: 'application/problem+json' })
        );
      }
      await submit(wrapper);
      await flushPromises();
      await button(wrapper, 'Export to CSV')!.trigger('click');
      await flushPromises();
      expect(createUrl).not.toHaveBeenCalled();
      expect(snackbar.message).toContain('Orders could not be exported');
      expect(
        button(wrapper, 'Export to CSV')?.attributes('disabled')
      ).toBeUndefined();
    }
  );

  it.each(['Reset', 'new Search', 'permission loss', 'unmount'])(
    'invalidates pending export on %s',
    async (transition) => {
      const { wrapper, store } = mountView(exportPermissions);
      const { csv, createUrl } = watchDownloads();
      const pending = Promise.withResolvers<Blob>();
      service.exportOrders.mockReturnValueOnce(pending.promise);
      await submit(wrapper);
      await flushPromises();
      await button(wrapper, 'Export to CSV')!.trigger('click');

      if (transition === 'Reset') {
        await button(wrapper, 'Reset')!.trigger('click');
      } else if (transition === 'new Search') {
        await submit(wrapper);
      } else if (transition === 'permission loss') {
        store.userInfo!.permissions = [PERMISSIONS.SEARCH_ORDERS];
      } else {
        unmountView(wrapper);
      }

      expect(service.exportOrders.mock.calls[0][1]?.aborted).toBe(true);
      pending.resolve(csv);
      await flushPromises();
      expect(createUrl).not.toHaveBeenCalled();
    }
  );

  it.each(['permission loss', 'unmount'])(
    'aborts outstanding search and option requests on %s',
    async (transition) => {
      const pending = Promise.withResolvers<OrderSearchResponse>();
      const judges = Promise.withResolvers<OrderSearchJudgesResponse>();
      const types = Promise.withResolvers<LookupCode[]>();
      service.searchOrders.mockReturnValueOnce(pending.promise);
      service.getOrderSearchJudges.mockReturnValueOnce(judges.promise);
      lookupService.getOrderTypes.mockReturnValueOnce(types.promise);
      const { wrapper, store } = mountView();
      await submit(wrapper);
      if (transition === 'unmount') {
        unmountView(wrapper);
      } else {
        store.userInfo!.permissions = [];
      }

      expect(service.searchOrders.mock.calls[0][2]?.aborted).toBe(true);
      expect(service.getOrderSearchJudges.mock.calls[0][0]?.aborted).toBe(true);
      expect(lookupService.getOrderTypes.mock.calls[0][0]?.aborted).toBe(true);
      if (transition === 'permission loss') {
        await flushPromises();
        expect(wrapper.find('table').exists()).toBe(false);
        store.userInfo!.permissions = [PERMISSIONS.SEARCH_ORDERS];
        await flushPromises();
      }
      pending.resolve(response());
      judges.resolve({ assignedJudges: [{ judgeId: 1 }] });
      types.resolve([lookupCode('OldType', 'Old Type')]);
      await flushPromises();
      expect(service.searchOrders).toHaveBeenCalledOnce();
      if (transition === 'permission loss') {
        expect(wrapper.find('table').exists()).toBe(false);
        expect(select(wrapper, 'Type').props('items')).toContainEqual(
          lookupCode('PFA', 'Family Order')
        );
        expect(select(wrapper, 'Type').props('items')).not.toContainEqual(
          lookupCode('OldType', 'Old Type')
        );
      }
    }
  );
});
