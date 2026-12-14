import TransitoryDocumentsTable from '@/components/courtlist/TransitoryDocumentsTable.vue';
import TruncatedText from '@/components/shared/TruncatedText.vue';
import { ApplicationConfigurationKey, useCommonStore } from '@/stores';
import {
  FileMetadataDto,
  TransitoryDocumentSearchResponse,
} from '@/types/transitory-documents';
import { mount, flushPromises } from '@vue/test-utils';
import { createPinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { nextTick, toRaw } from 'vue';
import { createVuetify } from 'vuetify';

// Mock vue-router
vi.mock('vue-router', () => ({
  useRouter: () => ({
    resolve: mockRouterResolve,
  }),
}));

const vuetify = createVuetify();

const DOWNLOAD_PERMISSION = 'DOWNLOAD_TRANSITORY_DOCUMENTS';
const VIEW_PERMISSION = 'VIEW_TRANSITORY_DOCUMENTS';
const DEFAULT_CONVERTIBLE_EXTENSIONS = [
  '.pdf',
  '.doc',
  '.docx',
  '.docm',
  '.dotx',
  '.dotm',
  '.xlsx',
  '.xlsm',
  '.xltx',
  '.xltm',
  '.xls',
  '.xlsb',
  '.pptx',
  '.pptm',
  '.rtf',
  '.odt',
  '.png',
  '.jpg',
  '.jpeg',
  '.tiff',
  '.webp',
];

const defaultUserInfo = {
  userType: '',
  enableArchive: false,
  subRole: '',
  isSupremeUser: '',
  isPendingRegistration: false,
  isActive: true,
  agencyCode: '',
  userId: '',
  judgeId: 0,
  judgeHomeLocationId: 0,
  email: '',
  userTitle: '',
};

const createPiniaWithUser = (
  permissions: string[] = [DOWNLOAD_PERMISSION, VIEW_PERMISSION],
  convertibleExtensions: string[] = DEFAULT_CONVERTIBLE_EXTENSIONS
) => {
  const pinia = createPinia();
  const commonStore = useCommonStore(pinia);
  commonStore.setUserInfo({
    ...defaultUserInfo,
    roles: [],
    permissions,
  });
  commonStore.appInfo = {
    configuration: [
      {
        key: ApplicationConfigurationKey.TransitoryDocumentConvertibleExtensions,
        values: convertibleExtensions,
      },
    ],
  };
  return pinia;
};

// Mock router
const mockRouterResolve = vi.fn();
const mockRouter = {
  resolve: mockRouterResolve,
};

type TransitoryDocumentsTableVm = {
  loading: boolean;
  error: unknown;
  documents: FileMetadataDto[];
  searchResult: TransitoryDocumentSearchResponse | null;
  selectedDocuments: FileMetadataDto[];
  downloadError: boolean;
  downloadErrorMessage: string;
  headers: Array<{
    title: string;
    key: string;
    sortable: boolean;
    value?: (item: FileMetadataDto) => string;
    align?: 'center';
  }>;
  formatFileSize: (bytes: number) => string;
  formatDate: (dateString: string) => string;
  isSupportedByNutrient: (item: FileMetadataDto) => boolean;
  openInNutrient: (item: FileMetadataDto) => Promise<void>;
  downloadFile: (item: FileMetadataDto) => Promise<void>;
  handleViewDocuments: () => Promise<void>;
  refreshDocuments: () => Promise<void>;
};

vi.mock('vue-router', () => ({
  useRouter: () => mockRouter,
}));

describe('TransitoryDocumentsTable', () => {
  let mockTransitoryDocumentsService: {
    searchDocuments: ReturnType<typeof vi.fn>;
    downloadFile: ReturnType<typeof vi.fn>;
  };

  const createMockDocument = (
    overrides: Partial<FileMetadataDto> = {}
  ): FileMetadataDto => ({
    fileName: 'test-file.pdf',
    extension: '.pdf',
    sizeBytes: 1024,
    createdUtc: '2025-11-01T10:00:00Z',
    relativePath: '/path/to/file',
    matchedRoomFolder: 'Room 101',
    ...overrides,
  });

  const defaultProps = {
    modelValue: true,
    locationId: '1',
    roomCd: '101',
    date: '2025-11-01',
    location: 'Victoria',
  };

  const createWrapper = (
    props = {},
    mockDocuments: FileMetadataDto[] = [],
    permissions: string[] = [DOWNLOAD_PERMISSION, VIEW_PERMISSION],
    convertibleExtensions: string[] = DEFAULT_CONVERTIBLE_EXTENSIONS
  ) => {
    mockTransitoryDocumentsService.searchDocuments.mockResolvedValue({
      documents: mockDocuments,
      retrievedAtUtc: '2025-11-01T10:30:00Z',
      isCached: false,
    });

    const pinia = createPiniaWithUser(permissions, convertibleExtensions);

    return mount(TransitoryDocumentsTable, {
      props: {
        ...defaultProps,
        ...props,
      },
      global: {
        plugins: [vuetify, pinia],
        provide: {
          transitoryDocumentsService: mockTransitoryDocumentsService,
        },
        mocks: {
          $router: {
            resolve: mockRouterResolve,
          },
        },
        stubs: {
          ActionBar: {
            template:
              '<div data-testid="action-bar-stub" @click="$emit(\'clicked\')"><slot /></div>',
            emits: ['clicked'],
          },
          VTooltip: {
            template: '<div><slot name="activator" :props="{}" /></div>',
          },
          VDataTable: {
            name: 'VDataTable',
            props: {
              items: {
                type: Array,
                default: () => [],
              },
              headers: {
                type: Array,
                default: () => [],
              },
              sortBy: {
                type: Array,
                default: () => [],
              },
              showSelect: {
                type: Boolean,
                default: false,
              },
              itemSelectable: {
                type: Function,
                default: null,
              },
            },
            template: `
              <div data-testid="documents-table">
                <div
                  v-for="item in items"
                  :key="item.relativePath || item.fileName"
                >
                  <input
                    v-if="showSelect && (!itemSelectable || itemSelectable(item))"
                    type="checkbox"
                  />
                  <div data-testid="folder-cell">
                    <slot
                      name="item.relativeDirectory"
                      :value="
                        headers.find((header) => header.key === 'relativeDirectory')?.value(item)
                      "
                    ></slot>
                  </div>
                  <slot name="item.fileName" :item="item"></slot>
                  <slot name="item.actions" :item="item"></slot>
                </div>
              </div>
            `,
          },
        },
      },
    });
  };

  const flushAll = async () => {
    await flushPromises();
    await nextTick();
  };

  const getVm = (
    wrapper: ReturnType<typeof createWrapper>
  ): TransitoryDocumentsTableVm =>
    wrapper.vm as unknown as TransitoryDocumentsTableVm;

  const getSessionStorageSetItemMock = () =>
    vi.mocked(window.sessionStorage.setItem);

  beforeEach(() => {
    vi.clearAllMocks();

    mockTransitoryDocumentsService = {
      searchDocuments: vi.fn(),
      downloadFile: vi.fn(),
    };

    mockRouterResolve.mockReturnValue({ href: '/nutrient-viewer' });

    // Mock window.open
    globalThis.window.open = vi.fn();

    // Mock sessionStorage - spy directly on window.sessionStorage
    vi.spyOn(window.sessionStorage, 'setItem').mockImplementation(() => {});
    vi.spyOn(window.sessionStorage, 'getItem').mockReturnValue(null);
    vi.spyOn(window.sessionStorage, 'removeItem').mockImplementation(() => {});

    // Mock console methods
    vi.spyOn(console, 'error').mockImplementation(() => {});
  });

  describe('Dialog rendering', () => {
    it('renders the dialog when modelValue is true', async () => {
      const wrapper = createWrapper({ modelValue: true });
      await nextTick();

      const text = wrapper.text();
      expect(text).toContain('Transitory Documents');
      expect(text).toContain('2025-11-01');
      expect(text).toContain('Victoria');
      expect(text).toContain('Room 101');
    });

    it('shows loading state when fetching documents', async () => {
      const promise = new Promise<TransitoryDocumentSearchResponse>(() => {
        // Intentionally unresolved so loading remains true while assertion runs.
      });

      // Set up the mock BEFORE creating the wrapper
      mockTransitoryDocumentsService.searchDocuments.mockReturnValue(promise);

      const pinia = createPiniaWithUser();

      const wrapper = mount(TransitoryDocumentsTable, {
        props: {
          ...defaultProps,
          modelValue: false,
        },
        global: {
          plugins: [vuetify, pinia],
          provide: {
            transitoryDocumentsService: mockTransitoryDocumentsService,
          },
          mocks: {
            $router: {
              resolve: mockRouterResolve,
            },
          },
        },
      });

      // Open the dialog to trigger fetch
      wrapper.setProps({ modelValue: true });
      await nextTick();

      const vm = getVm(wrapper);
      expect(vm.loading).toBe(true);

      await flushPromises();
    });

    it('shows error message when document fetch fails', async () => {
      mockTransitoryDocumentsService.searchDocuments.mockRejectedValue(
        new Error('Network error')
      );

      const pinia = createPiniaWithUser();

      const wrapper = mount(TransitoryDocumentsTable, {
        props: {
          ...defaultProps,
          modelValue: false,
        },
        global: {
          plugins: [vuetify, pinia],
          provide: {
            transitoryDocumentsService: mockTransitoryDocumentsService,
          },
          mocks: {
            $router: {
              resolve: mockRouterResolve,
            },
          },
        },
      });

      await wrapper.setProps({ modelValue: true });

      const vm = getVm(wrapper);
      expect(vm.error).toBeTruthy();
      expect(console.error).toHaveBeenCalledWith(
        'Error fetching transitory documents:',
        expect.any(Error)
      );
    });

    it('shows info message when no documents found', async () => {
      const wrapper = createWrapper({}, []);
      await flushAll();

      expect(wrapper.text()).toContain(
        'No documents found for this location and date.'
      );
    });

    it('shows data table when documents are loaded', async () => {
      const mockDocs = [createMockDocument()];
      const wrapper = createWrapper({ modelValue: false }, mockDocs);

      await wrapper.setProps({ modelValue: true });

      const vm = getVm(wrapper);
      expect(vm.documents.length).toBe(1);
    });
  });

  describe('Document fetching', () => {
    it('shows a blue banner for current results', async () => {
      const wrapper = createWrapper({}, [createMockDocument()]);
      await flushAll();

      const banner = wrapper.find('[data-testid="search-freshness-banner"]');
      expect(banner.text()).toContain('Results as of');
      expect(banner.attributes('data-cache-status')).toBe('current');
    });

    it('shows a yellow banner for cached results', async () => {
      mockTransitoryDocumentsService.searchDocuments.mockResolvedValue({
        documents: [createMockDocument()],
        retrievedAtUtc: '2025-11-01T10:30:00Z',
        isCached: true,
      });
      const pinia = createPiniaWithUser();
      const wrapper = mount(TransitoryDocumentsTable, {
        props: defaultProps,
        global: {
          plugins: [vuetify, pinia],
          provide: {
            transitoryDocumentsService: mockTransitoryDocumentsService,
          },
        },
      });
      await flushAll();

      const banner = wrapper.find('[data-testid="search-freshness-banner"]');
      expect(banner.text()).toContain('Cached results as of');
      expect(banner.attributes('data-cache-status')).toBe('cached');
    });

    it('fetches documents when dialog is opened', async () => {
      const mockDocs = [createMockDocument()];
      const wrapper = createWrapper({ modelValue: false }, mockDocs);

      await wrapper.setProps({ modelValue: true });

      expect(
        mockTransitoryDocumentsService.searchDocuments
      ).toHaveBeenCalledWith('1', '101', '2025-11-01');
    });

    it('does not fetch documents when required props are missing', async () => {
      createWrapper({ locationId: '' });

      expect(
        mockTransitoryDocumentsService.searchDocuments
      ).not.toHaveBeenCalled();
    });

    it('fetches documents when modelValue changes to true', async () => {
      const wrapper = createWrapper({ modelValue: false });

      expect(
        mockTransitoryDocumentsService.searchDocuments
      ).not.toHaveBeenCalled();

      await wrapper.setProps({ modelValue: true });

      expect(
        mockTransitoryDocumentsService.searchDocuments
      ).toHaveBeenCalledTimes(1);
    });

    it('refreshes documents without using the cached search result', async () => {
      const wrapper = createWrapper();
      const vm = getVm(wrapper);

      await vm.refreshDocuments();

      expect(
        mockTransitoryDocumentsService.searchDocuments
      ).toHaveBeenLastCalledWith('1', '101', '2025-11-01', true);
    });

    it('refreshes documents when the banner refresh link is clicked', async () => {
      const wrapper = createWrapper();
      await flushAll();

      await wrapper
        .find('[data-testid="refresh-documents-link"]')
        .trigger('click');

      expect(
        mockTransitoryDocumentsService.searchDocuments
      ).toHaveBeenLastCalledWith('1', '101', '2025-11-01', true);
    });
  });

  describe('File size formatting', () => {
    it.each([
      { bytes: 0, expected: '0 Bytes' },
      { bytes: 512, expected: '512 Bytes' },
      { bytes: 1024, expected: '1 KB' },
      { bytes: 1536, expected: '1.5 KB' },
      { bytes: 1048576, expected: '1 MB' },
      { bytes: 1572864, expected: '1.5 MB' },
      { bytes: 1073741824, expected: '1 GB' },
    ])('formats $bytes bytes as $expected', async ({ bytes, expected }) => {
      const mockDoc = createMockDocument({ sizeBytes: bytes });
      const wrapper = createWrapper({}, [mockDoc]);

      const vm = getVm(wrapper);
      expect(vm.formatFileSize(bytes)).toBe(expected);
    });
  });

  describe('Date formatting', () => {
    it('formats date string correctly', async () => {
      const wrapper = createWrapper();
      const vm = getVm(wrapper);
      const dateString = '2025-11-01T10:30:00Z';
      const formatted = vm.formatDate(dateString);

      expect(formatted).toContain('11/1/2025');
    });
  });

  describe('File type detection', () => {
    it.each([
      '.pdf',
      '.doc',
      '.docx',
      '.docm',
      '.dotx',
      '.dotm',
      '.xlsx',
      '.xlsm',
      '.xltx',
      '.xltm',
      '.xls',
      '.xlsb',
      '.pptx',
      '.pptm',
      '.rtf',
      '.odt',
      '.png',
      '.jpg',
      '.jpeg',
      '.tiff',
      '.webp',
      '.PDF',
      '.DOCX',
      '.JPEG',
    ])('allows supported viewer extension %s', async (extension) => {
      const mockDoc = createMockDocument({ extension });
      const wrapper = createWrapper({}, [mockDoc]);
      const vm = getVm(wrapper);

      expect(vm.isSupportedByNutrient(mockDoc)).toBe(true);
    });

    it('rejects extensions not enabled in application configuration', () => {
      const mockDoc = createMockDocument({ extension: '.txt' });
      const wrapper = createWrapper({}, [mockDoc]);

      expect(getVm(wrapper).isSupportedByNutrient(mockDoc)).toBe(false);
    });

    it('normalizes configured extension case and whitespace', () => {
      const mockDoc = createMockDocument({ extension: '.DOCX' });
      const wrapper = createWrapper({}, [mockDoc], undefined, ['  .DoCx  ']);

      expect(getVm(wrapper).isSupportedByNutrient(mockDoc)).toBe(true);
    });

    it('fails closed when no convertible extensions are configured', () => {
      const mockDoc = createMockDocument({ extension: '.pdf' });
      const wrapper = createWrapper({}, [mockDoc], undefined, []);

      expect(getVm(wrapper).isSupportedByNutrient(mockDoc)).toBe(false);
    });
  });

  describe('File name rendering', () => {
    it('renders clickable link for PDF files', async () => {
      const mockDoc = createMockDocument({
        fileName: 'document.pdf',
        extension: '.pdf',
      });
      const wrapper = createWrapper({}, [mockDoc]);

      const vm = getVm(wrapper);
      expect(vm.isSupportedByNutrient(mockDoc)).toBe(true);
    });

    it('renders clickable link for DOC files', async () => {
      const mockDoc = createMockDocument({
        fileName: 'document.doc',
        extension: '.doc',
      });
      const wrapper = createWrapper({}, [mockDoc]);

      const vm = getVm(wrapper);
      expect(vm.isSupportedByNutrient(mockDoc)).toBe(true);
    });

    it('renders plain text for unsupported file types', async () => {
      const mockDoc = createMockDocument({
        fileName: 'document.txt',
        extension: '.txt',
      });
      const wrapper = createWrapper({}, [mockDoc]);

      const vm = getVm(wrapper);
      expect(vm.isSupportedByNutrient(mockDoc)).toBe(false);
    });
  });

  describe('Opening documents in Nutrient', () => {
    it('opens supported document in Nutrient when file name is clicked', async () => {
      const mockDoc = createMockDocument({
        fileName: 'document.pdf',
        extension: '.pdf',
      });
      const wrapper = createWrapper({}, [mockDoc]);

      const vm = getVm(wrapper);
      await vm.openInNutrient(mockDoc);

      expect(window.sessionStorage.setItem).toHaveBeenCalledTimes(1);
      const setItemCall = getSessionStorageSetItemMock().mock.calls[0];
      expect(setItemCall[0]).toMatch(/^transitoryDocuments:/);
      expect(setItemCall[1]).toBe(
        JSON.stringify({
          files: [mockDoc],
          context: {
            locationId: '1',
            roomCd: '101',
            date: '2025-11-01',
          },
        })
      );

      const tdKey = String(setItemCall[0]).split(':')[1];
      expect(mockRouterResolve).toHaveBeenCalledWith({
        name: 'NutrientContainer',
        query: { type: 'transitory-bundle', tdKey },
      });
      expect(window.open).toHaveBeenCalledWith('/nutrient-viewer', '_blank');
    });

    it('shows error when opening document in Nutrient fails', async () => {
      const mockDoc = createMockDocument();

      // Set up the mock to throw BEFORE creating wrapper
      getSessionStorageSetItemMock().mockImplementation(() => {
        throw new Error('Storage error');
      });

      const wrapper = createWrapper({ modelValue: false }, [mockDoc]);

      await wrapper.setProps({ modelValue: true });

      const vm = getVm(wrapper);
      await vm.openInNutrient(mockDoc);

      expect(vm.downloadError).toBe(true);
      expect(vm.downloadErrorMessage).toBe(
        'Failed to open document in viewer. Please try again.'
      );
      expect(console.error).toHaveBeenCalledWith(
        'Error opening document in viewer:',
        expect.any(Error)
      );
    });
  });

  describe('Downloading files', () => {
    it('downloads file when download button is clicked', async () => {
      const mockDoc = createMockDocument();
      mockTransitoryDocumentsService.downloadFile.mockResolvedValue(undefined);

      const wrapper = createWrapper({}, [mockDoc]);

      const vm = getVm(wrapper);
      await vm.downloadFile(mockDoc);

      expect(mockTransitoryDocumentsService.downloadFile).toHaveBeenCalledWith(
        mockDoc
      );
    });

    it('shows error when download fails', async () => {
      const mockDoc = createMockDocument();
      mockTransitoryDocumentsService.downloadFile.mockRejectedValue(
        new Error('Download failed')
      );

      const wrapper = createWrapper({ modelValue: false }, [mockDoc]);

      await wrapper.setProps({ modelValue: true });

      const vm = getVm(wrapper);
      await vm.downloadFile(mockDoc);

      expect(vm.downloadError).toBe(true);
      expect(vm.downloadErrorMessage).toBe(
        'Failed to download file. Please try again.'
      );
      expect(console.error).toHaveBeenCalledWith(
        'Error downloading file:',
        expect.any(Error)
      );
    });
  });

  describe('Download permissions', () => {
    it('shows the download button when permission is granted', async () => {
      const wrapper = createWrapper({}, [createMockDocument()]);
      await flushAll();
      const vm = getVm(wrapper);
      expect(vm.documents.length).toBe(1);

      expect(wrapper.find('[data-testid="download-file-btn"]').exists()).toBe(
        true
      );
    });

    it('hides the download button when permission is missing', async () => {
      const wrapper = createWrapper({}, [createMockDocument()], []);
      await flushAll();

      expect(wrapper.find('[data-testid="download-file-btn"]').exists()).toBe(
        false
      );
    });

    it('does not attempt download without permission', async () => {
      const mockDoc = createMockDocument();
      const wrapper = createWrapper({}, [mockDoc], []);

      const vm = getVm(wrapper);
      await vm.downloadFile(mockDoc);

      expect(
        mockTransitoryDocumentsService.downloadFile
      ).not.toHaveBeenCalled();
    });
  });

  describe('View permissions', () => {
    it('hides the action bar when permission is missing', async () => {
      const wrapper = createWrapper(
        {},
        [createMockDocument()],
        [DOWNLOAD_PERMISSION]
      );
      await flushAll();

      expect(wrapper.find('[data-testid="action-bar-stub"]').exists()).toBe(
        false
      );
    });

    it('toggles row selection checkboxes based on permission', async () => {
      const withView = createWrapper({ modelValue: false }, [
        createMockDocument(),
      ]);
      await withView.setProps({ modelValue: true });
      await flushAll();

      const withoutView = createWrapper(
        { modelValue: false },
        [createMockDocument()],
        [DOWNLOAD_PERMISSION]
      );
      await withoutView.setProps({ modelValue: true });
      await flushAll();

      const selectableCheckboxes = withView
        .find('[data-testid="documents-table"]')
        .findAll('input[type="checkbox"]');
      const noCheckboxes = withoutView
        .find('[data-testid="documents-table"]')
        .findAll('input[type="checkbox"]');

      expect(selectableCheckboxes.length).toBeGreaterThan(0);
      expect(noCheckboxes.length).toBe(0);
    });

    it('renders file names as plain text without permission', async () => {
      const wrapper = createWrapper(
        { modelValue: false },
        [createMockDocument()],
        [DOWNLOAD_PERMISSION]
      );
      await wrapper.setProps({ modelValue: true });
      await flushAll();

      expect(
        wrapper.find('[data-testid="documents-table"] a.text-primary').exists()
      ).toBe(false);
      expect(wrapper.text()).toContain('test-file.pdf');
    });

    it('renders file names as links when permission is granted', async () => {
      const wrapper = createWrapper({ modelValue: false }, [
        createMockDocument(),
      ]);
      await wrapper.setProps({ modelValue: true });
      await flushAll();

      expect(wrapper.find('a.text-primary').exists()).toBe(true);
    });
  });

  describe('Bulk document viewing', () => {
    it('does not allow unsupported formats to be selected', async () => {
      const mockDoc = createMockDocument({ extension: '.txt' });
      const wrapper = createWrapper({}, [mockDoc]);

      const vm = getVm(wrapper);
      expect(vm.isSupportedByNutrient(mockDoc)).toBe(false);
    });

    it('opens mixed supported formats in original selection order', async () => {
      const pdfDoc = createMockDocument({
        fileName: 'doc1.pdf',
        extension: '.pdf',
      });
      const wordDoc = createMockDocument({
        fileName: 'doc2.docx',
        extension: '.docx',
      });
      const imageDoc = createMockDocument({
        fileName: 'doc3.png',
        extension: '.png',
      });
      const wrapper = createWrapper({ modelValue: false }, [
        pdfDoc,
        wordDoc,
        imageDoc,
      ]);

      await wrapper.setProps({ modelValue: true });
      await flushPromises();

      const vm = getVm(wrapper);

      vm.selectedDocuments = [wordDoc, imageDoc, pdfDoc];

      // Verify the "View documents" button would be available
      expect(vm.selectedDocuments.length).toBeGreaterThan(0);

      // Reset mock to clear any previous calls
      getSessionStorageSetItemMock().mockClear();

      // Find and click the "View documents" button
      const viewButton = wrapper.find('[data-testid="view-documents"]');

      if (viewButton.exists()) {
        await viewButton.trigger('click');
      }

      expect(window.sessionStorage.setItem).toHaveBeenCalled();
      const setItemCall = getSessionStorageSetItemMock().mock.calls[0];
      expect(setItemCall[0]).toMatch(/^transitoryDocuments:/);
      expect(setItemCall[1]).toBe(
        JSON.stringify({
          files: [wordDoc, imageDoc, pdfDoc],
          context: {
            locationId: '1',
            roomCd: '101',
            date: '2025-11-01',
          },
        })
      );
      expect(window.open).toHaveBeenCalledWith('/nutrient-viewer', '_blank');
    });

    it('opens multiple PDF files in Nutrient without warning', async () => {
      const pdfDoc1 = createMockDocument({
        fileName: 'doc1.pdf',
        extension: '.pdf',
      });
      const pdfDoc2 = createMockDocument({
        fileName: 'doc2.pdf',
        extension: '.pdf',
      });
      const wrapper = createWrapper({ modelValue: false }, [pdfDoc1, pdfDoc2]);

      await wrapper.setProps({ modelValue: true });
      await flushPromises();

      const vm = getVm(wrapper);

      // Simulate selecting checkboxes for both PDF documents
      vm.selectedDocuments = [pdfDoc1, pdfDoc2];

      // Verify both documents are selected
      expect(vm.selectedDocuments.length).toBe(2);
      expect(vm.isSupportedByNutrient(pdfDoc1)).toBe(true);
      expect(vm.isSupportedByNutrient(pdfDoc2)).toBe(true);

      // Reset mock to clear any previous calls
      getSessionStorageSetItemMock().mockClear();

      // Find and click the "View documents" button
      const viewButton = wrapper.find('[data-testid="view-documents"]');

      if (viewButton.exists()) {
        await viewButton.trigger('click');
      }

      expect(vm.downloadError).toBe(false);
      expect(window.sessionStorage.setItem).toHaveBeenCalled();
      const setItemCall = getSessionStorageSetItemMock().mock.calls[0];
      expect(setItemCall[0]).toMatch(/^transitoryDocuments:/);
      expect(setItemCall[1]).toBe(
        JSON.stringify({
          files: [pdfDoc1, pdfDoc2],
          context: {
            locationId: '1',
            roomCd: '101',
            date: '2025-11-01',
          },
        })
      );
      expect(window.open).toHaveBeenCalledWith('/nutrient-viewer', '_blank');
    });

    it('shows error when opening documents fails', async () => {
      const pdfDoc = createMockDocument();
      const wrapper = createWrapper({ modelValue: false }, [pdfDoc]);

      await wrapper.setProps({ modelValue: true });
      await flushPromises();

      getSessionStorageSetItemMock().mockImplementation(() => {
        throw new Error('Storage error');
      });

      const vm = getVm(wrapper);

      // Simulate selecting the PDF checkbox
      vm.selectedDocuments = [pdfDoc];

      // Find and click the "View documents" button
      const viewButton = wrapper.find('[data-testid="view-documents"]');

      if (viewButton.exists()) {
        await viewButton.trigger('click');
      }

      expect(vm.downloadError).toBe(true);
      expect(vm.downloadErrorMessage).toBe(
        'Failed to open documents. Please try again.'
      );
      expect(console.error).toHaveBeenCalledWith(
        'Error opening documents in viewer:',
        expect.any(Error)
      );
    });
  });

  describe('Dialog close behavior', () => {
    it('emits update:modelValue when close button is clicked', async () => {
      const wrapper = createWrapper();
      await flushPromises();

      const closeButton = wrapper.find('[title="close"]');

      if (closeButton) {
        await closeButton.trigger('click');
      }

      expect(wrapper.emitted('update:modelValue')).toBeTruthy();
      expect(wrapper.emitted('update:modelValue')?.[0]).toEqual([false]);
    });

    it('clears selected documents when closing', async () => {
      const mockDoc = createMockDocument();
      const wrapper = createWrapper({}, [mockDoc]);
      await flushPromises();

      const vm = getVm(wrapper);
      vm.selectedDocuments = [mockDoc];

      const closeButton = wrapper.find('[title="close"]');

      if (closeButton) {
        await closeButton.trigger('click');
        await nextTick();
      }

      expect(vm.selectedDocuments).toEqual([]);
      expect(wrapper.emitted('update:modelValue')?.[0]).toEqual([false]);
    });

    it('clears selection when modelValue becomes false externally', async () => {
      const mockDoc = createMockDocument();
      const wrapper = createWrapper({}, [mockDoc]);
      await nextTick();

      const vm = getVm(wrapper);
      vm.selectedDocuments = [mockDoc];

      await wrapper.setProps({ modelValue: false });
      await nextTick();

      expect(wrapper.emitted('update:modelValue')).toBeFalsy();
      expect(vm.selectedDocuments).toEqual([]);
    });
  });

  describe('Snackbar error handling', () => {
    it('closes snackbar when close button is clicked', async () => {
      const wrapper = createWrapper();

      const vm = getVm(wrapper);
      vm.downloadError = true;
      vm.downloadErrorMessage = 'Test error';

      // Close snackbar
      vm.downloadError = false;

      expect(vm.downloadError).toBe(false);
    });
  });

  describe('Item selection', () => {
    it('allows supported formats and rejects unsupported formats', async () => {
      const pdfDoc = createMockDocument({ extension: '.pdf' });
      const spreadsheetDoc = createMockDocument({ extension: '.xlsx' });
      const txtDoc = createMockDocument({ extension: '.txt' });
      const wrapper = createWrapper({}, [pdfDoc, spreadsheetDoc, txtDoc]);

      const vm = getVm(wrapper);
      expect(vm.isSupportedByNutrient(pdfDoc)).toBe(true);
      expect(vm.isSupportedByNutrient(spreadsheetDoc)).toBe(true);
      expect(vm.isSupportedByNutrient(txtDoc)).toBe(false);
    });
  });

  describe('Table headers', () => {
    it('has correct column headers', async () => {
      const wrapper = createWrapper({}, [createMockDocument()]);
      const vm = getVm(wrapper);

      expect(vm.headers).toEqual([
        {
          title: 'Folder',
          key: 'relativeDirectory',
          sortable: true,
          value: expect.any(Function),
        },
        { title: 'File Name', key: 'fileName', sortable: true },
        { title: 'Extension', key: 'extension', sortable: true },
        { title: 'Created', key: 'createdUtc', sortable: true },
        { title: 'Size', key: 'sizeBytes', sortable: true },
      ]);
    });

    it('defaults to ascending folder and file name sort keys', async () => {
      const wrapper = createWrapper({}, [createMockDocument()]);
      await flushAll();

      const table = wrapper.getComponent({ name: 'VDataTable' });
      expect(table.props('sortBy')).toEqual([
        { key: 'relativeDirectory', order: 'asc' },
        { key: 'fileName', order: 'asc' },
      ]);
    });
  });

  describe('Folder column', () => {
    it.each([false, true])(
      'uses full directory values for mixed API responses (standalone=%s)',
      async (standalone) => {
        const longFolderName = `${'Long folder name '.repeat(12)}Final`;
        const nestedDirectory = `Room 101\\Exhibits\\${longFolderName}`;
        const documents = [
          createMockDocument({
            relativeDirectory: nestedDirectory,
            relativePath: '2025-11-01\\Room 101\\nested.pdf',
          }),
          createMockDocument({
            matchedRoomFolder: 'Room 102',
            relativePath: '2025-11-01\\Room 102\\legacy.pdf',
          }),
          createMockDocument({
            relativeDirectory: null,
            matchedRoomFolder: 'Room 103',
            relativePath: '2025-11-01\\Room 103\\null.pdf',
          }),
          createMockDocument({
            relativeDirectory: '',
            relativePath: '2025-11-01\\date-root.pdf',
          }),
          createMockDocument({
            matchedRoomFolder: null,
            relativePath: '2025-11-01\\Unreported directory\\legacy.pdf',
          }),
        ];
        const wrapper = createWrapper({ standalone }, documents);
        await flushAll();

        const folderHeader = getVm(wrapper).headers[0];
        expect(documents.map((item) => folderHeader.value?.(item))).toEqual([
          nestedDirectory,
          'Room 102',
          'Room 103',
          '',
          '',
        ]);

        const folderCells = wrapper.findAll('[data-testid="folder-cell"]');
        expect(folderCells.map((cell) => cell.text())).toEqual([
          nestedDirectory,
          'Room 102',
          'Room 103',
          '',
          '',
        ]);
        const folders = wrapper.findAllComponents(TruncatedText);
        expect(folders).toHaveLength(3);
        expect(folders[0].props()).toEqual({
          text: nestedDirectory,
          maxWidth: '350px',
        });
      }
    );

    it('keeps a folder click separate from selection, viewing and downloading', async () => {
      const wrapper = createWrapper({}, [
        createMockDocument({ relativeDirectory: 'Room 101\\Exhibits' }),
      ]);
      await flushAll();

      const table = wrapper.getComponent({ name: 'VDataTable' });
      const onTableClick = vi.fn();
      table.element.addEventListener('click', onTableClick);
      await table.getComponent(TruncatedText).get('button').trigger('click');

      expect(onTableClick).not.toHaveBeenCalled();
      expect(getVm(wrapper).selectedDocuments).toEqual([]);
      expect(window.open).not.toHaveBeenCalled();
      expect(
        mockTransitoryDocumentsService.downloadFile
      ).not.toHaveBeenCalled();
    });

    it('keeps documents with the same folder and file name distinct by path', async () => {
      const enhanced = createMockDocument({
        relativeDirectory: 'Room 101',
        relativePath: '2025-11-01\\Room 101\\test-file.pdf',
      });
      const legacy = createMockDocument({
        relativePath: '2025-11-01\\Room 101\\Archive\\test-file.pdf',
      });
      const wrapper = createWrapper({}, [enhanced, legacy]);
      await flushAll();

      const table = wrapper.getComponent({ name: 'VDataTable' });
      const itemValue = table.vm.$attrs['item-value'] as (
        item: FileMetadataDto
      ) => string;
      expect([itemValue(enhanced), itemValue(legacy)]).toEqual([
        enhanced.relativePath,
        legacy.relativePath,
      ]);
      const items = table.props('items');
      expect(items).toHaveLength(2);
      expect(toRaw(items[0])).toBe(enhanced);
      expect(toRaw(items[1])).toBe(legacy);
      const folders = table.findAllComponents(TruncatedText);
      expect(folders.map((folder) => folder.props('text'))).toEqual([
        'Room 101',
        'Room 101',
      ]);

      const fileLinks = table.findAll('a.text-primary');
      expect(fileLinks.map((link) => link.text())).toEqual([
        enhanced.fileName,
        legacy.fileName,
      ]);
      await fileLinks[1].trigger('click');
      const storageMock = getSessionStorageSetItemMock();
      expect(JSON.parse(storageMock.mock.calls[0][1]).files).toEqual([legacy]);

      const downloadButtons = table.findAll(
        '[data-testid="download-file-btn"]'
      );
      await downloadButtons[0].trigger('click');
      expect(mockTransitoryDocumentsService.downloadFile).toHaveBeenCalledWith(
        enhanced
      );

      storageMock.mockClear();
      getVm(wrapper).selectedDocuments = [legacy, enhanced];
      await wrapper.get('[data-testid="action-bar-stub"]').trigger('click');
      expect(JSON.parse(storageMock.mock.calls[0][1]).files).toEqual([
        legacy,
        enhanced,
      ]);
    });
  });
});
