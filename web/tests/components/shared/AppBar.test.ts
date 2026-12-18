import { PERMISSIONS } from '@/constants/permissions';
import { useCommonStore, useDarsStore, useOrdersStore } from '@/stores';
import { ApplicationConfigurationKey } from '@/stores/CommonStore';
import { PersonSearchItem } from '@/types';
import {
  ApplicationInfo,
  OrderCourtLisTypeEnum,
  OrderPriorityEnum,
  OrderReviewStatus,
  RolesEnum,
  UserInfo,
} from '@/types/common';
import { faker } from '@faker-js/faker';
import { flushPromises, mount } from '@vue/test-utils';
import AppBar from 'CMP/shared/AppBar.vue';
import { createPinia, setActivePinia } from 'pinia';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createRouter, createWebHistory } from 'vue-router';

// Mock the JudgeSelector component
vi.mock('CMP/shared/JudgeSelector.vue', () => ({
  default: {
    name: 'JudgeSelector',
    props: ['judges'],
    template: '<div class="judge-selector"></div>',
  },
}));

// Mock services
const mockJudgeService = {
  getJudges: vi.fn(),
};

const mockOrderService = {
  getOrders: vi.fn(),
};

const mockNotificationsService = {
  setHandlerProvider: vi.fn(),
  start: vi.fn().mockResolvedValue(undefined),
  stop: vi.fn().mockResolvedValue(undefined),
};

// Helper functions to generate test data with faker
const generateJudge = (): PersonSearchItem => ({
  personId: faker.number.int(),
  fullName: faker.person.fullName(),
  rotaInitials: faker.string.alpha({ length: 3 }).toUpperCase(),
  homeLocationId: faker.number.int(),
});

const generateUserInfo = (overrides: Partial<UserInfo> = {}): UserInfo => ({
  userType: faker.helpers.arrayElement(['Judge', 'Staff', 'Admin']),
  enableArchive: faker.datatype.boolean(),
  roles: [RolesEnum.Admin],
  subRole: faker.person.jobTitle(),
  isSupremeUser: faker.helpers.arrayElement(['true', 'false']),
  isActive: true,
  agencyCode: faker.string.alpha({ length: 5 }).toUpperCase(),
  userId: faker.string.uuid(),
  judgeId: faker.number.int({ min: 1, max: 10000 }),
  judgeHomeLocationId: faker.number.int({ min: 1, max: 100 }),
  email: faker.internet.email(),
  userTitle: `Judge ${faker.person.fullName()}`,
  hasSignature: false,
  hasInitials: false,
  ...overrides,
});

const generateOrder = (
  status: OrderReviewStatus,
  priorityType: string = 'NONPRIORITY',
  courtListType: string = ''
) => ({
  id: faker.string.uuid(),
  status,
  priorityType,
  packageId: faker.number.int({ min: 1000, max: 99999 }),
  packageDocumentId: faker.string.uuid(),
  packageName: faker.lorem.word(),
  receivedDate: faker.date.past().toISOString().split('T')[0],
  processedDate: faker.date.past().toISOString().split('T')[0],
  courtClass: faker.helpers.arrayElement(['CC', 'CV']),
  courtListType,
  courtFileNumber: faker.string.alphanumeric({ length: 10 }).toUpperCase(),
  styleOfCause: `${faker.person.lastName()} v ${faker.person.lastName()}`,
  physicalFileId: faker.number.int().toString(),
  packageDocuments: [],
  relevantCeisDocuments: [],
  hasSupportingDocs: false,
});

const generateDeskOrder = (
  status: OrderReviewStatus,
  priorityType: string = 'NONPRIORITY',
  courtListType: string = OrderCourtLisTypeEnum.PSM
) => generateOrder(status, priorityType, courtListType);

const generateAppInfo = (overrides: Partial<ApplicationInfo> = {}) => ({
  version: '1.0.0',
  nutrientFeLicenseKey: '',
  environment: 'test',
  configuration: [
    {
      id: faker.string.uuid(),
      key: ApplicationConfigurationKey.ReleaseNotesUrl,
      values: ['https://example.com/release-notes'],
    },
  ],
  ...overrides,
});

describe('AppBar.vue', () => {
  let router: any;

  beforeEach(() => {
    setActivePinia(createPinia());

    // Setup basic router with routes
    router = createRouter({
      history: createWebHistory(),
      routes: [
        { path: '/', component: { template: '<div>Home</div>' } },
        { path: '/dashboard', component: { template: '<div>Dashboard</div>' } },
        {
          path: '/court-list',
          component: { template: '<div>Court List</div>' },
        },
        {
          path: '/court-file-search',
          component: { template: '<div>Court File Search</div>' },
        },
        { path: '/orders', component: { template: '<div>Orders</div>' } },
        {
          path: '/civil-file/:id',
          component: { template: '<div>Civil File</div>' },
        },
        {
          path: '/criminal-file/:id',
          component: { template: '<div>Criminal File</div>' },
        },
      ],
    });

    vi.clearAllMocks();
    mockJudgeService.getJudges.mockResolvedValue([]);
  });

  afterEach(() => {
    vi.clearAllMocks();
  });

  const createWrapper = (props = {}, options = {}) => {
    return mount(AppBar, {
      props,
      global: {
        plugins: [router],
        provide: {
          orderService: mockOrderService,
          judgeService: mockJudgeService,
          notificationsService: mockNotificationsService,
        },
      },
      ...options,
    });
  };

  describe('rendering', () => {
    it('should render the component', () => {
      const wrapper = createWrapper();
      expect(wrapper.exists()).toBe(true);
    });

    it('should render the logo image', () => {
      const wrapper = createWrapper();
      const logo = wrapper.find('[data-testid="logo"]');

      expect(logo.exists()).toBe(true);
      expect(logo.attributes('alt')).toBe('logo');
      expect(logo.attributes('width')).toBe('63');
    });

    it('should render logo as a link to home', () => {
      const wrapper = createWrapper();
      const link = wrapper.find('[data-testid="router-link"]');

      expect(link.exists()).toBe(true);
      expect(link.attributes('href')).toBe('/');
    });

    it('should render navigation tabs', () => {
      const wrapper = createWrapper();
      const tabs = wrapper.findAll(
        '[value="dashboard"], [value="court-list"], [value="court-file-search"]'
      );
      expect(tabs.length).toBeGreaterThan(0);
    });
  });

  describe('tab navigation', () => {
    it('should render Dashboard tab', () => {
      const wrapper = createWrapper();
      expect(wrapper.text()).toContain('Dashboard');
    });

    it('should render Court list tab', () => {
      const wrapper = createWrapper();
      expect(wrapper.text()).toContain('Court list');
    });

    it('should render Court file search tab', () => {
      const wrapper = createWrapper();
      expect(wrapper.text()).toContain('Court file search');
    });

    it('should render DARS button', () => {
      const wrapper = createWrapper();
      expect(wrapper.text()).toContain('DARS');
    });

    it('should update selectedTab when route changes to dashboard', async () => {
      const wrapper = createWrapper();
      await router.push('/dashboard');
      await wrapper.vm.$nextTick();

      expect((wrapper.vm as any).selectedTab).toBe('/dashboard');
    });

    it('should update selectedTab when route changes to court-list', async () => {
      const wrapper = createWrapper();
      await router.push('/court-list');
      await wrapper.vm.$nextTick();

      expect((wrapper.vm as any).selectedTab).toBe('/court-list');
    });

    it('should update selectedTab to court-file-search when navigating to civil-file', async () => {
      const wrapper = createWrapper();
      await router.push('/civil-file/123');
      await wrapper.vm.$nextTick();

      expect((wrapper.vm as any).selectedTab).toBe('court-file-search');
    });

    it('should update selectedTab to court-file-search when navigating to criminal-file', async () => {
      const wrapper = createWrapper();
      await router.push('/criminal-file/456');
      await wrapper.vm.$nextTick();

      expect((wrapper.vm as any).selectedTab).toBe('court-file-search');
    });

    it('should not show Orders/Applications tab when user does not have permission', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        permissions: [PERMISSIONS.LIST_TRANSITORY_DOCUMENTS],
      });

      const mockOrders = [generateDeskOrder(OrderReviewStatus.Approved)];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);
      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      expect((wrapper.vm as any).showOrders).toBeFalsy();
    });
  });

  describe('Search Orders tab', () => {
    it.each([
      { additionalPermissions: [], visible: false },
      { additionalPermissions: [PERMISSIONS.EXPORT_ORDERS], visible: false },
      { additionalPermissions: [PERMISSIONS.SEARCH_ORDERS], visible: true },
    ])(
      'checks search permission alongside dashboard access ($additionalPermissions)',
      ({ additionalPermissions, visible }) => {
        useCommonStore().userInfo = generateUserInfo({
          permissions: [
            PERMISSIONS.VIEW_ORDERS_DASHBOARD,
            ...additionalPermissions,
          ],
        });
        const wrapper = createWrapper();

        expect(wrapper.find('[data-testid="order-search-tab"]').exists()).toBe(
          visible
        );
        expect(wrapper.find('[data-testid="orders-tab"]').exists()).toBe(true);
        expect(wrapper.find('[data-testid="desk-orders-tab"]').exists()).toBe(
          true
        );
        wrapper.unmount();
      }
    );

    it('shows search without initializing the orders dashboard', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        permissions: [PERMISSIONS.SEARCH_ORDERS],
      });
      commonStore.isInitialized = true;
      const initialize = vi.spyOn(useOrdersStore(), 'initialize');
      const wrapper = createWrapper();
      await flushPromises();

      expect(wrapper.find('[data-testid="order-search-tab"]').exists()).toBe(
        true
      );
      expect(wrapper.find('[data-testid="orders-tab"]').exists()).toBe(false);
      expect(wrapper.find('[data-testid="desk-orders-tab"]').exists()).toBe(
        false
      );
      expect(initialize).not.toHaveBeenCalled();
      expect(mockOrderService.getOrders).not.toHaveBeenCalled();
      wrapper.unmount();
    });

    it('places Search Orders immediately after Applications', () => {
      useCommonStore().userInfo = generateUserInfo({
        permissions: [PERMISSIONS.SEARCH_ORDERS, PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });
      const wrapper = createWrapper();
      const applications = wrapper.get('[data-testid="desk-orders-tab"]');
      const search = wrapper.get('[data-testid="order-search-tab"]');

      expect(applications.element.nextElementSibling).toBe(search.element);
      wrapper.unmount();
    });

    it('hides the judge selector when Search Orders is selected', async () => {
      useCommonStore().userInfo = generateUserInfo({
        permissions: [PERMISSIONS.SEARCH_ORDERS, PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });
      mockJudgeService.getJudges.mockResolvedValue([generateJudge()]);
      const wrapper = createWrapper();
      await flushPromises();

      (wrapper.vm as any).selectedTab = 'orders';
      await wrapper.vm.$nextTick();
      expect(wrapper.find('[data-testid="judge-selector"]').exists()).toBe(true);

      (wrapper.vm as any).selectedTab = 'order-search';
      await wrapper.vm.$nextTick();
      expect(wrapper.find('[data-testid="judge-selector"]').exists()).toBe(false);
      wrapper.unmount();
    });
  });

  describe('profile button', () => {
    it('should render profile button with user name', async () => {
      const commonStore = useCommonStore();
      const userInfo = generateUserInfo();
      commonStore.userInfo = userInfo;

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      expect(wrapper.text()).toContain(userInfo.userTitle);
    });

    it('should emit open-profile event when profile button is clicked', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo();

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      const profileBtn = wrapper.find('v-btn-stub');
      if (profileBtn.exists()) {
        await profileBtn.trigger('click');
        expect(wrapper.emitted('open-profile')).toBeTruthy();
      }
    });
  });

  describe('DARS button', () => {
    it('should open DARS modal when clicked', async () => {
      const darsStore = useDarsStore();
      const openModalSpy = vi.spyOn(darsStore, 'openModal');

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      // Find the DARS button and click it
      const buttons = wrapper.findAll('v-btn-stub');
      const darsBtn = buttons.find((btn) => btn.text().includes('DARS'));

      if (darsBtn) {
        await darsBtn.trigger('click');
        expect(openModalSpy).toHaveBeenCalled();
      }
    });
  });

  describe('Orders tab', () => {
    it('should not show Orders tab for non-admin users', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({ roles: [RolesEnum.Judge] });

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      expect((wrapper.vm as any).showOrders).toBe(false);
      expect(wrapper.text()).not.toContain('For Signing');
      expect(wrapper.text()).not.toContain('Applications');
    });

    it('should show Orders tab for users with the dashboard permission', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        roles: [RolesEnum.Admin],
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      expect((wrapper.vm as any).showOrders).toBe(true);
      expect(wrapper.text()).toContain('For Signing');
      expect(wrapper.text()).toContain('Applications');
    });

    it('should display priority pending orders badge when there are priority pending orders', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        roles: [RolesEnum.Admin],
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [
        generateOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.ProtectionOrders
        ),
        generateOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.CourtDirected
        ),
        generateOrder(OrderReviewStatus.Approved),
      ];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);
      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      const badge = wrapper.find('[data-testid="priority-badge"]');

      expect(badge.exists()).toBe(true);
      expect(badge.attributes('content')).toBe('2');
      expect((wrapper.vm as any).priorityPendingOrdersCount).toBe(2);
    });

    it('should display regular pending orders badge when there are non-priority pending orders', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        roles: [RolesEnum.Admin],
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [
        generateOrder(OrderReviewStatus.Pending),
        generateOrder(OrderReviewStatus.Pending),
        generateOrder(OrderReviewStatus.Approved),
      ];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);
      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      const badge = wrapper.find('[data-testid="regular-badge"]');

      expect(badge.exists()).toBe(true);
      expect(badge.attributes('content')).toBe('2');
      expect((wrapper.vm as any).regularPendingOrdersCount).toBe(2);
    });

    it('should not display badge when there are no pending orders', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        roles: [RolesEnum.Admin],
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [generateOrder(OrderReviewStatus.Approved)];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);

      const wrapper = createWrapper();
      await flushPromises();

      expect((wrapper.vm as any).regularPendingOrdersCount).toBe(0);
      expect((wrapper.vm as any).priorityPendingOrdersCount).toBe(0);
      expect(wrapper.find('[data-testid="order-badge"]').exists()).toBe(false);
    });

    it('should show order-combo-badge element when there are both priority and regular pending orders', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        roles: [RolesEnum.Admin],
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [
        generateOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.ProtectionOrders
        ),
        generateOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.CourtDirected
        ),
        generateOrder(OrderReviewStatus.Pending),
      ];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);

      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      const comboBadge = wrapper.find('[data-testid="order-combo-badge"]');
      expect(comboBadge.exists()).toBe(true);
    });
  });

  describe('Applications tab (desk orders)', () => {
    it('should split desk orders into desk-order counts and not into For Signing counts', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        roles: [RolesEnum.Admin],
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [
        // For Signing: 1 priority, 1 regular
        generateOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.ProtectionOrders
        ),
        generateOrder(OrderReviewStatus.Pending),
        // Applications (desk): 2 priority, 1 regular
        generateDeskOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.ProtectionOrders
        ),
        generateDeskOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.CourtDirected
        ),
        generateDeskOrder(OrderReviewStatus.Pending),
        // Should be ignored (not pending)
        generateDeskOrder(OrderReviewStatus.Approved),
      ];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);
      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      expect((wrapper.vm as any).priorityPendingOrdersCount).toBe(1);
      expect((wrapper.vm as any).regularPendingOrdersCount).toBe(1);
      expect((wrapper.vm as any).priorityPendingDeskOrdersCount).toBe(2);
      expect((wrapper.vm as any).regularPendingDeskOrdersCount).toBe(1);
    });

    it('should display priority badge on Applications tab when there are priority pending desk orders', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        roles: [RolesEnum.Admin],
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [
        generateDeskOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.ProtectionOrders
        ),
        generateDeskOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.CourtDirected
        ),
        generateDeskOrder(OrderReviewStatus.Approved),
      ];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);
      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      const badge = wrapper.find('[data-testid="priority-badge"]');

      expect(badge.exists()).toBe(true);
      expect(badge.attributes('content')).toBe('2');
      expect((wrapper.vm as any).priorityPendingDeskOrdersCount).toBe(2);
      expect((wrapper.vm as any).priorityPendingOrdersCount).toBe(0);
    });

    it('should display regular badge on Applications tab when there are non-priority pending desk orders', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [
        generateDeskOrder(OrderReviewStatus.Pending),
        generateDeskOrder(OrderReviewStatus.Pending),
        generateDeskOrder(OrderReviewStatus.Approved),
      ];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);
      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      const badge = wrapper.find('[data-testid="regular-badge"]');

      expect(badge.exists()).toBe(true);
      expect(badge.attributes('content')).toBe('2');
      expect((wrapper.vm as any).regularPendingDeskOrdersCount).toBe(2);
      expect((wrapper.vm as any).regularPendingOrdersCount).toBe(0);
    });

    it('should show order-combo-badge when there are both priority and regular pending desk orders', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [
        generateDeskOrder(
          OrderReviewStatus.Pending,
          OrderPriorityEnum.ProtectionOrders
        ),
        generateDeskOrder(OrderReviewStatus.Pending),
      ];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);
      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      const comboBadge = wrapper.find('[data-testid="order-combo-badge"]');
      expect(comboBadge.exists()).toBe(true);
    });

    it('should not display any desk-order badge when there are no pending desk orders', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const mockOrders = [generateDeskOrder(OrderReviewStatus.Approved)];

      mockOrderService.getOrders.mockResolvedValue(mockOrders);
      const orderStore = useOrdersStore();
      orderStore.orders = mockOrders;

      const wrapper = createWrapper();
      await flushPromises();

      expect((wrapper.vm as any).priorityPendingDeskOrdersCount).toBe(0);
      expect((wrapper.vm as any).regularPendingDeskOrdersCount).toBe(0);
    });
  });

  describe('Judge Selector', () => {
    it('should show judge selector on dashboard tab', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo();

      const judges: PersonSearchItem[] = [generateJudge()];

      const wrapper = createWrapper();
      (wrapper.vm as any).judges = judges;
      (wrapper.vm as any).selectedTab = 'dashboard';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.find('[data-testid="judge-selector"]');
      expect(judgeSelector.exists()).toBe(true);
    });

    it('should show judge selector on court-list tab', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo();

      const judges: PersonSearchItem[] = [generateJudge()];

      const wrapper = createWrapper();
      (wrapper.vm as any).judges = judges;
      (wrapper.vm as any).selectedTab = 'court-list';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.find('[data-testid="judge-selector"]');
      expect(judgeSelector.exists()).toBe(true);
    });

    it('should show judge selector on orders tab', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({
        permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD],
      });

      const judges: PersonSearchItem[] = [generateJudge()];

      const wrapper = createWrapper();
      (wrapper.vm as any).judges = judges;
      (wrapper.vm as any).selectedTab = 'orders';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.find('[data-testid="judge-selector"]');
      expect(judgeSelector.exists()).toBe(true);
    });

    it('should show judge selector on desk-orders tab', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({ roles: [RolesEnum.Admin] });

      const judges: PersonSearchItem[] = [generateJudge()];

      const wrapper = createWrapper();
      await flushPromises();
      (wrapper.vm as any).judges = judges;
      (wrapper.vm as any).selectedTab = 'desk-orders';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.find('[data-testid="judge-selector"]');
      expect(judgeSelector.exists()).toBe(true);
      expect((wrapper.vm as any).showJudgeSelector).toBe(true);
    });

    it('should pass judges to the JudgeSelector when shown', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo();

      const judges: PersonSearchItem[] = [generateJudge(), generateJudge()];

      const wrapper = createWrapper();
      (wrapper.vm as any).judges = judges;
      (wrapper.vm as any).selectedTab = 'dashboard';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.findComponent({ name: 'JudgeSelector' });
      expect(judgeSelector.exists()).toBe(true);
      expect(judgeSelector.props('judges')).toEqual(judges);
    });

    it('should not show judge selector when there are no judges', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo();

      const wrapper = createWrapper();
      (wrapper.vm as any).judges = [];
      (wrapper.vm as any).selectedTab = 'dashboard';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.find('[data-testid="judge-selector"]');
      expect(judgeSelector.exists()).toBe(false);
    });

    it('should not show judge selector on court-file-search tab', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo();

      const judges: PersonSearchItem[] = [generateJudge()];

      const wrapper = createWrapper();
      (wrapper.vm as any).judges = judges;
      (wrapper.vm as any).selectedTab = 'court-file-search';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.find('[data-testid="judge-selector"]');
      expect(judgeSelector.exists()).toBe(false);
    });

    it('should not show judge selector on desk-orders tab when there are no judges', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo({ roles: [RolesEnum.Admin] });

      const wrapper = createWrapper();
      await flushPromises();
      (wrapper.vm as any).judges = [];
      (wrapper.vm as any).selectedTab = 'desk-orders';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.find('[data-testid="judge-selector"]');
      expect(judgeSelector.exists()).toBe(false);
      expect((wrapper.vm as any).showJudgeSelector).toBe(false);
    });

    it('should not show judge selector on an unrelated tab even with judges', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = generateUserInfo();

      const judges: PersonSearchItem[] = [generateJudge()];

      const wrapper = createWrapper();
      await flushPromises();
      (wrapper.vm as any).judges = judges;
      (wrapper.vm as any).selectedTab = 'some-other-tab';
      await wrapper.vm.$nextTick();

      const judgeSelector = wrapper.find('[data-testid="judge-selector"]');
      expect(judgeSelector.exists()).toBe(false);
      expect((wrapper.vm as any).showJudgeSelector).toBe(false);
    });
  });

  describe('lifecycle', () => {
    it('should fetch judges on mount', async () => {
      const judges = [generateJudge(), generateJudge()];

      mockJudgeService.getJudges.mockResolvedValue(judges);

      const wrapper = createWrapper();
      await flushPromises();

      expect(mockJudgeService.getJudges).toHaveBeenCalled();
      expect((wrapper.vm as any).judges).toEqual(judges);
    });
  });

  describe('error handling', () => {
    it('should throw error if orderService is not provided', () => {
      expect(() => {
        mount(AppBar, {
          global: {
            plugins: [router],
            provide: {
              orderService: undefined,
              judgeService: mockJudgeService,
              notificationsService: mockNotificationsService,
            },
            stubs: {
              VAppBar: false,
              VAppBarTitle: false,
              VTabs: false,
              VTab: false,
              VBtn: false,
              VSpacer: false,
              VBadge: false,
              VIcon: false,
              JudgeSelector: { template: '<div></div>' },
            },
          },
        });
      }).toThrow('Service is not available!');
    });

    it('should throw error if judgeService is not provided', () => {
      expect(() => {
        mount(AppBar, {
          global: {
            plugins: [router],
            provide: {
              orderService: mockOrderService,
              judgeService: undefined,
              notificationsService: mockNotificationsService,
            },
            stubs: {
              VAppBar: false,
              VAppBarTitle: false,
              VTabs: false,
              VTab: false,
              VBtn: false,
              VSpacer: false,
              VBadge: false,
              VIcon: false,
              JudgeSelector: { template: '<div></div>' },
            },
          },
        });
      }).toThrow('Service is not available!');
    });

    it('should throw error if notificationsService is not provided', () => {
      expect(() => {
        mount(AppBar, {
          global: {
            plugins: [router],
            provide: {
              orderService: mockOrderService,
              judgeService: mockJudgeService,
              notificationsService: undefined,
            },
            stubs: {
              VAppBar: false,
              VAppBarTitle: false,
              VTabs: false,
              VTab: false,
              VBtn: false,
              VSpacer: false,
              VBadge: false,
              VIcon: false,
              JudgeSelector: { template: '<div></div>' },
            },
          },
        });
      }).toThrow('Service is not available!');
    });
  });

  describe('computed properties', () => {
    it('should compute userName from commonStore', async () => {
      const commonStore = useCommonStore();
      const userInfo = generateUserInfo();
      commonStore.userInfo = userInfo;

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      expect((wrapper.vm as any).userName).toBe(userInfo.userTitle);
    });

    it('should return empty string for userName when userInfo is null', async () => {
      const commonStore = useCommonStore();
      commonStore.userInfo = null;

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      expect((wrapper.vm as any).userName).toBe('');
    });
  });

  describe('release notes highlight', () => {
    it('should highlight username when release notes are unviewed', async () => {
      const commonStore = useCommonStore();
      commonStore.appInfo = generateAppInfo({ version: '2.0.0' });
      commonStore.userInfo = generateUserInfo({
        releaseNotes: { lastViewedVersion: '1.0.0' },
      });

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      expect(wrapper.find('.release-notes-emphasis').exists()).toBe(true);
    });

    it('should not highlight username when release notes are up to date', async () => {
      const commonStore = useCommonStore();
      commonStore.appInfo = generateAppInfo({ version: '2.0.0' });
      commonStore.userInfo = generateUserInfo({
        releaseNotes: { lastViewedVersion: '2.0.0' },
      });

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      expect(wrapper.find('.release-notes-emphasis').exists()).toBe(false);
    });

    it('should not highlight username when release notes url is missing', async () => {
      const commonStore = useCommonStore();
      commonStore.appInfo = generateAppInfo({ configuration: [] });
      commonStore.userInfo = generateUserInfo({
        releaseNotes: { lastViewedVersion: '1.0.0' },
      });

      const wrapper = createWrapper();
      await wrapper.vm.$nextTick();

      expect(wrapper.find('.release-notes-emphasis').exists()).toBe(false);
    });
  });
});
