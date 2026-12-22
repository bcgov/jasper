import { PERMISSIONS } from '@/constants/permissions';
import { beforeEach, describe, expect, it, vi } from 'vitest';

type RouteResult = { path: string } | boolean | undefined;
type RouteLike = {
  path: string;
  name: string;
  props?: boolean;
  meta?: { requiredPermission?: string };
};

interface RouterHooks {
  beforeEach?: (
    to: RouteLike,
    from: unknown
  ) => Promise<RouteResult> | RouteResult;
  afterEach?: () => void;
}

interface MockStore {
  isInitialized: boolean;
  userInfo: {
    roles: string[];
    isActive: boolean;
    judgeId: number | null;
    permissions?: string[];
  };
}

describe('router/index', () => {
  const hooks: RouterHooks = {};
  let routes: RouteLike[];

  let mockStore: MockStore;
  const callTrackPageView = vi.fn();
  const initializeSessionSettings = vi.fn().mockResolvedValue(true);

  const loadRouter = async () => {
    vi.resetModules();
    hooks.beforeEach = undefined;
    hooks.afterEach = undefined;

    vi.doMock('@/stores', () => ({
      useCommonStore: () => mockStore,
    }));

    vi.doMock('@/utils/snowplowUtils', () => ({
      callTrackPageView,
    }));

    vi.doMock('@/utils/utils', () => ({
      initializeSessionSettings,
      isPositiveInteger: (n: number) => Number.isInteger(n) && n > 0,
    }));

    vi.doMock('vue-router', () => ({
      createWebHistory: vi.fn(),
      createRouter: vi.fn((options: { routes: RouteLike[] }) => {
        routes = options.routes;
        return {
          beforeEach: (cb: RouterHooks['beforeEach']) => {
            hooks.beforeEach = cb;
          },
          afterEach: (cb: () => void) => {
            hooks.afterEach = cb;
          },
        };
      }),
    }));

    await import('@/router/index');
  };

  beforeEach(() => {
    mockStore = {
      isInitialized: false,
      userInfo: {
        roles: ['role-1'],
        isActive: true,
        judgeId: 123,
      },
    };
    callTrackPageView.mockClear();
    initializeSessionSettings.mockClear();
  });

  it('allows root path without auth guard', async () => {
    await loadRouter();

    const result = await hooks.beforeEach?.(
      { path: '/', name: 'HomeView' },
      {}
    );

    expect(result).toBe(true);
  });

  it('redirects to request access when user is unauthorized', async () => {
    mockStore.userInfo = {
      roles: [],
      isActive: true,
      judgeId: null,
    };

    await loadRouter();

    const result = await hooks.beforeEach?.(
      { path: '/dashboard', name: 'DashboardView' },
      {}
    );

    expect(result).toEqual({ path: '/request-access' });
  });

  it('allows navigation to request access for unauthorized user', async () => {
    mockStore.userInfo = {
      roles: [],
      isActive: false,
      judgeId: null,
    };

    await loadRouter();

    const result = await hooks.beforeEach?.(
      { path: '/request-access', name: 'RequestAccess' },
      {}
    );

    expect(result).toBe(true);
  });

  it('redirects authorized user away from request access', async () => {
    await loadRouter();

    const result = await hooks.beforeEach?.(
      { path: '/request-access', name: 'RequestAccess' },
      {}
    );

    expect(result).toEqual({ path: '/' });
  });

  it('allows authorized user to access other routes', async () => {
    await loadRouter();

    const result = await hooks.beforeEach?.(
      { path: '/dashboard', name: 'DashboardView' },
      {}
    );

    expect(result).toBe(true);
  });

  it('redirects users without the required permission', async () => {
    await loadRouter();

    const result = await hooks.beforeEach?.(
      {
        path: '/transitory-documents/location/1/room/101/date/2025-11-01',
        name: 'TransitoryDocuments',
        meta: { requiredPermission: 'LIST_TRANSITORY_DOCUMENTS' },
      },
      {}
    );

    expect(result).toEqual({ path: '/court-list' });
  });

  it('allows users with the required permission', async () => {
    mockStore.userInfo.permissions = ['LIST_TRANSITORY_DOCUMENTS'];
    await loadRouter();

    const result = await hooks.beforeEach?.(
      {
        path: '/transitory-documents/location/1/room/101/date/2025-11-01',
        name: 'TransitoryDocuments',
        meta: { requiredPermission: 'LIST_TRANSITORY_DOCUMENTS' },
      },
      {}
    );

    expect(result).toBe(true);
  });

  it.each([
    { permissions: [], allowed: false },
    { permissions: [PERMISSIONS.SEARCH_ORDERS], allowed: true },
    { permissions: [PERMISSIONS.EXPORT_ORDERS], allowed: false },
    {
      permissions: [PERMISSIONS.SEARCH_ORDERS, PERMISSIONS.EXPORT_ORDERS],
      allowed: true,
    },
    { permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD], allowed: false },
  ])(
    'enforces the order-search route permission for $permissions',
    async ({ permissions, allowed }) => {
      mockStore.userInfo.permissions = permissions;
      await loadRouter();
      const route = routes.find(({ path }) => path === '/order-search');

      expect(route?.meta?.requiredPermission).toBe(PERMISSIONS.SEARCH_ORDERS);
      expect(await hooks.beforeEach?.(route!, {})).toEqual(
        allowed ? true : { path: '/court-list' }
      );
    }
  );

  it('applies existing account eligibility before reporting permissions', async () => {
    mockStore.userInfo.permissions = [
      PERMISSIONS.SEARCH_ORDERS,
      PERMISSIONS.EXPORT_ORDERS,
    ];
    mockStore.userInfo.judgeId = 0;
    await loadRouter();
    const route = routes.find(({ path }) => path === '/order-search')!;

    expect(await hooks.beforeEach?.(route, {})).toEqual({
      path: '/request-access',
    });
  });

  it.each([
    { permissions: [PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS], allowed: true },
    { permissions: [PERMISSIONS.SEARCH_ORDERS], allowed: false },
    { permissions: [PERMISSIONS.VIEW_ORDERS_DASHBOARD], allowed: false },
    { permissions: [], allowed: false },
  ])(
    'authorizes direct order details navigation for $permissions',
    async ({ permissions, allowed }) => {
      mockStore.userInfo.permissions = permissions;
      await loadRouter();
      const route = routes.find(({ path }) => path === '/order-search/:orderId');

      expect(route).toMatchObject({
        name: 'OrderAdminDetails',
        props: true,
        meta: { requiredPermission: PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS },
      });
      expect(await hooks.beforeEach?.(route!, {})).toEqual(
        allowed ? true : { path: '/court-list' }
      );
      expect(initializeSessionSettings).toHaveBeenCalledOnce();
    }
  );

  it('allows navigation when store is already initialized', async () => {
    mockStore.isInitialized = true;

    await loadRouter();

    const result = await hooks.beforeEach?.(
      { path: '/dashboard', name: 'DashboardView' },
      {}
    );

    expect(result).toBe(true);
  });

  it('tracks page view on afterEach hook', async () => {
    await loadRouter();

    hooks.afterEach?.();

    expect(callTrackPageView).toHaveBeenCalledTimes(1);
  });

  it('calls initializeSessionSettings when store is not yet initialized', async () => {
    mockStore.isInitialized = false;

    await loadRouter();
    await hooks.beforeEach?.({ path: '/dashboard', name: 'DashboardView' }, {});

    expect(initializeSessionSettings).toHaveBeenCalledTimes(1);
  });

  it('skips initializeSessionSettings when store is already initialized', async () => {
    mockStore.isInitialized = true;

    await loadRouter();
    await hooks.beforeEach?.({ path: '/dashboard', name: 'DashboardView' }, {});

    expect(initializeSessionSettings).not.toHaveBeenCalled();
  });
});
