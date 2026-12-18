import shared from '@/components/shared';
import { BinderService } from '@/services';
import { useCommonStore } from '@/stores';
import { CustomAPIError } from '@/types/ApiResponse';
import { DocumentRequestType } from '@/types/shared';
import {
  SCHEDULED_CATEGORY_FILTER,
  UNCATEGORIZED_CATEGORY_FILTER,
} from '@/utils/categoryFilterUtils';
import { flushPromises, shallowMount } from '@vue/test-utils';
import CivilDocumentsView from 'CMP/case-details/civil/CivilDocumentsView.vue';
import { beforeEach, describe, expect, it, Mock, vi } from 'vitest';
import { nextTick } from 'vue';

vi.mock('@/stores', () => ({
  useCivilFileStore: vi.fn(() => ({
    civilFileInformation: {
      fileNumber: '12345',
      detailsData: {
        courtClassCd: 'A',
        courtLevelCd: 'B',
        homeLocationAgencyName: 'Test Location',
      },
    },
  })),
  useCommonStore: vi.fn(() => ({
    roles: [{}],
    setRoles: vi.fn(() => ({})),
  })),
  useSnackbarStore: vi.fn(() => ({ showSnackbar: vi.fn() })),
}));

const mockBinderService = {
  getBinders: vi.fn(),
  addBinder: vi.fn(),
  updateBinder: vi.fn(),
  deleteBinder: vi.fn(),
} as unknown as BinderService;

const mockLookupService = {
  getRoles: vi.fn().mockResolvedValue([]),
};

describe('CivilDocumentsView.vue', () => {
  let wrapper: any;
  let commonStore: any;
  const mockDocuments = [
    {
      civilDocumentId: '1',
      category: 'CSR',
      documentTypeDescription: 'Civil Document 1',
      filedDt: '2023-01-01',
      filedBy: [{ roleTypeCode: 'Role1' }],
      fileSeqNo: '1',
      issue: [{ issueTypeDesc: 'Issue1' }],
      documentSupport: [{ actCd: 'Act1' }],
      imageId: '123',
      lastAppearanceDt: '2023-01-02',
    },
    {
      civilDocumentId: '2',
      category: 'ROP',
      documentTypeDescription: 'Civil Document 2',
      filedDt: '2023-02-01',
      filedBy: [{ roleTypeCode: 'Role2' }],
      issue: [{ issueTypeDesc: 'Issue2' }],
      documentSupport: [{ actCd: 'Act2' }],
    },
    {
      civilDocumentId: '3',
      category: 'Pleadings',
      documentTypeDescription: 'Civil Document 3',
      filedDt: '2023-02-01',
      nextAppearanceDt: '2023-03-01',
      filedBy: [{ roleTypeCode: 'Role3' }],
      issue: [{ issueTypeDesc: 'Issue3' }],
      documentSupport: [{ actCd: 'Act3' }],
    },
    {
      civilDocumentId: '4',
      category: 'Affidavits',
      documentTypeDescription: 'Civil Document 4',
      filedDt: '2023-02-01',
      nextAppearanceDt: '2023-04-01',
      filedBy: [{ roleTypeCode: 'Role4' }],
      issue: [{ issueTypeDesc: 'Issue4' }],
      documentSupport: [{ actCd: 'Act4' }],
    },
    {
      civilDocumentId: '5',
      category: 'Transcript',
      documentTypeDescription: 'Transcript Document',
      filedDt: '2023-05-01',
      filedBy: [{ roleTypeCode: 'Role5' }],
      issue: [{ issueTypeDesc: 'Issue5' }],
      documentSupport: [{ actCd: 'Act5' }],
      transcriptOrderId: 12345,
      imageId: '456',
    },
  ];
  const mountView = (documents = mockDocuments) => {
    return shallowMount(CivilDocumentsView, {
      props: {
        documents,
        courtClassCd: 'F',
        fileId: 'PF-123',
      },
      global: {
        provide: {
          binderService: mockBinderService,
          lookupService: mockLookupService,
        },
      },
    });
  };

  beforeEach(() => {
    commonStore = {
      roles: [],
      setRoles: vi.fn(),
    };
    (useCommonStore as any).mockReturnValue(commonStore);
    mockLookupService.getRoles.mockResolvedValue([]);
    wrapper = mountView();
  });

  it('renders the component correctly', () => {
    (mockBinderService.getBinders as Mock).mockResolvedValue([]);

    expect(wrapper.exists()).toBe(true);
    expect(wrapper.findComponent({ name: 'ChipMultiSelect' }).exists()).toBe(
      true
    );
    expect(wrapper.findComponent({ name: 'JudicialBinder' }).exists()).toBe(
      true
    );
    expect(wrapper.findComponent({ name: 'AllDocuments' }).exists()).toBe(true);
  });

  it('filters documents by selected type', async () => {
    wrapper.vm.selectedCategories = ['csr'];

    expect(wrapper.vm.filteredDocuments).toEqual([mockDocuments[0]]);
  });

  it('renders action-bar when two or more documents with imageIds are selected', async () => {
    wrapper.vm.selectedItems = [mockDocuments[0], mockDocuments[0]];

    await nextTick();

    expect(wrapper.findComponent({ name: 'ActionBar' }).exists()).toBe(true);
  });

  it('renders both action-bars when two or more documents are selected', async () => {
    wrapper.vm.selectedItems = [{}, {}];
    wrapper.vm.selectedBinderItems = [{}];

    await nextTick();

    expect(wrapper.findAllComponents({ name: 'ActionBar' })).toHaveLength(2);
  });

  it('renders one action-bar when one document is selected', async () => {
    wrapper.vm.selectedItems = [mockDocuments[0]];

    await nextTick();

    expect(wrapper.findAllComponents({ name: 'ActionBar' })).toHaveLength(1);
  });

  it('renders one action-bar when one document is selected', async () => {
    wrapper.vm.selectedItems = [mockDocuments[0]];

    await nextTick();

    expect(wrapper.findAllComponents({ name: 'ActionBar' })).toHaveLength(1);
  });

  it('removeSelectedJudicialDocuments should clear all selected binder items', async () => {
    wrapper.vm.selectedItems = [{}, {}];
    wrapper.vm.selectedBinderItems = [mockDocuments[0]];
    wrapper.vm.removeSelectedJudicialDocuments();

    await nextTick();

    expect(wrapper.vm.selectedBinderItems).toEqual([]);
  });

  it('removeDocumentFromBinder should remove deleted documents from selected binder items', async () => {
    wrapper.vm.currentBinder = {
      id: 'binder-1',
      labels: {},
      documents: [
        {
          documentId: '1',
          order: 0,
          documentType: DocumentRequestType.CourtSummary,
          fileName: 'Civil Document 1',
        },
        {
          documentId: '2',
          order: 1,
          documentType: DocumentRequestType.File,
          fileName: 'Civil Document 2',
        },
      ],
    };
    wrapper.vm.selectedBinderItems = [mockDocuments[0]];
    (mockBinderService.updateBinder as Mock).mockResolvedValue({
      succeeded: true,
      payload: wrapper.vm.currentBinder,
    });

    await wrapper.vm.removeDocumentFromBinder('1');
    await nextTick();

    expect(wrapper.vm.selectedBinderItems).toEqual([]);
  });

  it('inserts "Scheduled" option when a document has a next appearance date', async () => {
    expect(wrapper.vm.documentCategories[0]).toEqual({
      title: 'Scheduled',
      value: SCHEDULED_CATEGORY_FILTER,
      count: 2,
    });
  });

  it(`renames 'CSR' to 'Court Summary' in the document categories`, async () => {
    expect(wrapper.vm.documentCategories[1]).toEqual({
      title: 'Court Summary',
      value: 'csr',
      count: 1,
    });
  });

  it(`renames 'Affidavits' to 'Affidavits/Financial Stmts' in the document categories`, async () => {
    expect(wrapper.vm.documentCategories[4]).toEqual({
      title: 'Affidavits/Financial Stmts',
      value: 'affidavits',
      count: 1,
    });
  });

  it('uses leaf document name to include filed date when opening merged civil documents', () => {
    const openMergedDocumentsSpy = vi
      .spyOn(shared, 'openMergedDocuments')
      .mockImplementation(() => {});

    wrapper.vm.openMergedDocuments([mockDocuments[0]]);

    expect(openMergedDocumentsSpy).toHaveBeenCalledWith([
      expect.objectContaining({
        groupKeyTwo: '',
        documentName:
          mockDocuments[0].fileSeqNo +
          ' - ' +
          mockDocuments[0].documentTypeDescription +
          ' - ' +
          '01-Jan-2023',
      }),
    ]);
  });

  describe('addDocumentToBinder', () => {
    beforeEach(() => {
      wrapper.vm.currentBinder = {
        id: 'binder-1',
        labels: {},
        documents: [],
      };
      (mockBinderService.updateBinder as Mock).mockImplementation((binder) => {
        return Promise.resolve({
          succeeded: true,
          payload: binder,
        });
      });
    });

    it('should add a transcript document to binder with orderId', async () => {
      await wrapper.vm.addDocumentToBinder(mockDocuments[4]);

      expect(wrapper.vm.currentBinder.documents).toHaveLength(1);
      expect(wrapper.vm.currentBinder.documents[0]).toMatchObject({
        documentId: '5',
        order: 0,
        documentType: DocumentRequestType.Transcript,
        fileName: 'Transcript Document',
        orderId: '12345',
      });
    });

    it('should add transcript without orderId if transcriptOrderId is missing', async () => {
      const transcriptWithoutOrderId = {
        ...mockDocuments[4],
        transcriptOrderId: undefined,
      };

      await wrapper.vm.addDocumentToBinder(transcriptWithoutOrderId);

      expect(wrapper.vm.currentBinder.documents).toHaveLength(1);
      expect(wrapper.vm.currentBinder.documents[0]).toMatchObject({
        documentId: '5',
        order: 0,
        documentType: DocumentRequestType.Transcript,
        fileName: 'Transcript Document',
      });
      expect(wrapper.vm.currentBinder.documents[0].orderId).toBeUndefined();
    });

    it('should set correct order for multiple documents', async () => {
      await wrapper.vm.addDocumentToBinder(mockDocuments[0]);
      await wrapper.vm.addDocumentToBinder(mockDocuments[1]);

      expect(wrapper.vm.currentBinder.documents).toHaveLength(2);
      expect(wrapper.vm.currentBinder.documents[0].order).toBe(0);
      expect(wrapper.vm.currentBinder.documents[1].order).toBe(1);
    });

    it('restores saved documents locally when a binder update is denied', async () => {
      await flushPromises();
      wrapper.vm.currentBinder = { id: 'binder-1', labels: {}, documents: [] };
      await wrapper.vm.addDocumentToBinder(mockDocuments[0]);
      const lookups = vi.mocked(mockBinderService.getBinders).mock.calls.length;
      vi.mocked(mockBinderService.updateBinder).mockRejectedValueOnce(
        new CustomAPIError('Forbidden', {
          isAxiosError: true, response: { status: 403 },
        })
      );

      await wrapper.vm.addDocumentToBinder(mockDocuments[4]);

      expect(wrapper.vm.currentBinder.documents.map((item) => item.documentId)).toEqual(['1']);
      expect(mockBinderService.getBinders).toHaveBeenCalledTimes(lookups);
    });
  });

  describe('addSelectedItemsToBinder', () => {
    beforeEach(() => {
      wrapper.vm.currentBinder = {
        id: 'binder-1',
        labels: {},
        documents: [],
      };
      (mockBinderService.updateBinder as Mock).mockImplementation((binder) => {
        return Promise.resolve({
          succeeded: true,
          payload: binder,
        });
      });
    });

    it('should add multiple documents including transcripts with orderId', async () => {
      wrapper.vm.selectedItems = [mockDocuments[0], mockDocuments[4]];
      await wrapper.vm.addSelectedItemsToBinder();

      expect(wrapper.vm.currentBinder.documents).toHaveLength(2);
      expect(wrapper.vm.currentBinder.documents[0]).toMatchObject({
        documentId: '1',
        order: 0,
        documentType: DocumentRequestType.File,
        fileName: 'Civil Document 1',
      });
      expect(wrapper.vm.currentBinder.documents[1]).toMatchObject({
        documentId: '5',
        order: 1,
        documentType: DocumentRequestType.Transcript,
        fileName: 'Transcript Document',
        orderId: '12345',
      });
    });

    it('should skip documents already in binder', async () => {
      wrapper.vm.currentBinder.documents = [
        {
          documentId: '1',
          order: 0,
          documentType: DocumentRequestType.File,
          fileName: 'Civil Document 1',
        },
      ];
      wrapper.vm.selectedItems = [mockDocuments[0], mockDocuments[1]];
      await wrapper.vm.addSelectedItemsToBinder();

      expect(wrapper.vm.currentBinder.documents).toHaveLength(2);
      expect(wrapper.vm.currentBinder.documents[1].documentId).toBe('2');
    });

    it('should clear selectedItems after adding', async () => {
      wrapper.vm.selectedItems = [mockDocuments[0]];
      await wrapper.vm.addSelectedItemsToBinder();

      expect(wrapper.vm.selectedItems).toEqual([]);
    });

    it('should not save if all selected items are already in binder', async () => {
      wrapper.vm.currentBinder.documents = [
        {
          documentId: '1',
          order: 0,
          documentType: DocumentRequestType.File,
          fileName: 'Civil Document 1',
        },
      ];
      wrapper.vm.selectedItems = [mockDocuments[0]];

      const updateBinderSpy = vi.spyOn(mockBinderService, 'updateBinder');
      await wrapper.vm.addSelectedItemsToBinder();

      expect(updateBinderSpy).not.toHaveBeenCalled();
      expect(wrapper.vm.selectedItems).toEqual([]);
    });
  });
  describe('Category Filtering', () => {
    beforeEach(async () => {
      const mockBinders = [
        {
          binderId: 'binder-1',
          name: 'Test Binder',
          documents: [
            { documentId: '1', order: 1 },
            { documentId: '2', order: 2 },
            { documentId: '3', order: 3 },
            { documentId: '4', order: 4 },
          ],
        },
      ];
      (mockBinderService.getBinders as Mock).mockResolvedValue({
        succeeded: true,
        payload: mockBinders,
      });

      wrapper = mountView();

      await nextTick();
    });

    it('does not filter judicial binder documents by category', async () => {
      wrapper.vm.selectedCategories = ['csr'];
      await nextTick();

      expect(wrapper.vm.filteredDocuments).toHaveLength(1);
      expect(wrapper.vm.filteredDocuments[0].civilDocumentId).toBe('1');

      expect(wrapper.vm.binderDocuments).toHaveLength(4);
      expect(
        wrapper.vm.binderDocuments.map((d: any) => d.civilDocumentId)
      ).toEqual(['1', '2', '3', '4']);
    });

    it('filters all documents table by category', async () => {
      wrapper.vm.selectedCategories = ['rop'];
      await nextTick();

      expect(wrapper.vm.filteredDocuments).toHaveLength(1);
      expect(wrapper.vm.filteredDocuments[0].category).toBe('ROP');
      expect(wrapper.vm.filteredDocuments[0].civilDocumentId).toBe('2');
    });

    it('filters by multiple categories simultaneously', async () => {
      wrapper.vm.selectedCategories = ['csr', 'rop'];
      await nextTick();

      expect(
        wrapper.vm.filteredDocuments.map((document) => document.civilDocumentId)
      ).toEqual(['1', '2']);
    });

    it('shows all documents for empty selection and Select All', async () => {
      wrapper.vm.selectedCategories = [];
      await nextTick();
      const emptySelectionIds = wrapper.vm.filteredDocuments.map(
        (document) => document.civilDocumentId
      );

      wrapper.vm.selectedCategories = wrapper.vm.documentCategories.map(
        (category) => category.value
      );
      await nextTick();

      expect(
        wrapper.vm.filteredDocuments.map((document) => document.civilDocumentId)
      ).toEqual(emptySelectionIds);
    });
  });

  it('keeps a genuine Other category separate from uncategorized documents', async () => {
    wrapper = mountView([
      { ...mockDocuments[0], civilDocumentId: 'other', category: ' Other ' },
      { ...mockDocuments[1], civilDocumentId: 'empty', category: ' ' },
    ] as any);

    wrapper.vm.selectedCategories = ['other'];
    await nextTick();
    expect(wrapper.vm.documentCategories).toEqual([
      { title: 'Other', value: 'other', count: 1 },
      {
        title: 'Uncategorized',
        value: UNCATEGORIZED_CATEGORY_FILTER,
        count: 1,
      },
    ]);
    expect(
      wrapper.vm.filteredDocuments.map((document) => document.civilDocumentId)
    ).toEqual(['other']);

    wrapper.vm.selectedCategories = [UNCATEGORIZED_CATEGORY_FILTER];
    await nextTick();
    expect(
      wrapper.vm.filteredDocuments.map((document) => document.civilDocumentId)
    ).toEqual(['empty']);
  });

  it('deduplicates normalized categories and reports their combined count', () => {
    wrapper = mountView([
      { ...mockDocuments[0], civilDocumentId: 'csr-1', category: ' CSR ' },
      { ...mockDocuments[1], civilDocumentId: 'csr-2', category: 'csr' },
    ] as any);

    expect(wrapper.vm.documentCategories).toEqual([
      { title: 'Court Summary', value: 'csr', count: 2 },
    ]);
  });

  describe('Unique documents', () => {
    const duplicateDocuments = [
      {
        civilDocumentId: '1',
        category: 'CSR',
        documentTypeDescription: 'Civil Document 1 - Original',
        filedDt: '2024-01-01',
        filedBy: [{ roleTypeCode: 'Role1' }],
        fileSeqNo: '1',
        issue: [{ issueTypeDesc: 'Issue1' }],
        documentSupport: [{ actCd: 'Act1' }],
      },
      {
        civilDocumentId: '1',
        category: 'CSR',
        documentTypeDescription: 'Civil Document 1 - Duplicate',
        filedDt: '2024-01-02',
        filedBy: [{ roleTypeCode: 'Role1' }],
        fileSeqNo: '99',
        issue: [{ issueTypeDesc: 'Issue1' }],
        documentSupport: [{ actCd: 'Act1' }],
      },
      {
        civilDocumentId: '2',
        category: 'ROP',
        documentTypeDescription: 'Civil Document 2',
        filedDt: '2024-02-01',
        filedBy: [{ roleTypeCode: 'Role2' }],
        fileSeqNo: '2',
        issue: [{ issueTypeDesc: 'Issue2' }],
        documentSupport: [{ actCd: 'Act2' }],
      },
    ];

    beforeEach(async () => {
      wrapper = mountView(duplicateDocuments as any);

      await nextTick();
    });

    it('removes duplicate documents by civilDocumentId', () => {
      expect(wrapper.vm.uniqueDocuments).toHaveLength(2);
      expect(wrapper.vm.uniqueDocuments.map((d) => d.civilDocumentId)).toEqual([
        '1',
        '2',
      ]);
    });

    it('uses deduplicated documents in filteredDocuments', () => {
      expect(wrapper.vm.filteredDocuments).toHaveLength(2);
      expect(
        wrapper.vm.filteredDocuments.filter((d) => d.civilDocumentId === '1')
      ).toHaveLength(1);
    });

    it('uses deduplicated documents for category counts', () => {
      expect(wrapper.vm.categoryCount('csr')).toBe(1);
    });

    it('removes stale selected categories that are no longer valid', async () => {
      wrapper.vm.selectedCategories = [SCHEDULED_CATEGORY_FILTER];

      await wrapper.setProps({
        documents: [
          {
            civilDocumentId: '10',
            category: 'CSR',
            documentTypeDescription: 'Civil Document 10',
            filedDt: '2024-04-01',
            filedBy: [{ roleTypeCode: 'Role10' }],
            fileSeqNo: '10',
            issue: [{ issueTypeDesc: 'Issue10' }],
            documentSupport: [{ actCd: 'Act10' }],
            nextAppearanceDt: '',
          },
        ],
      });

      await nextTick();

      expect(wrapper.vm.selectedCategories).toEqual([]);
      expect(wrapper.vm.allDocumentsSectionTitle).toBe('All Documents');
    });
  });
});
