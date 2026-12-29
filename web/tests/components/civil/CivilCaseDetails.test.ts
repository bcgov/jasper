import CivilCaseDetails from '@/components/civil/CivilCaseDetails.vue';
import { useCivilFileStore, useCourtFileSearchStore } from '@/stores';
import { CustomAPIError } from '@/types/ApiResponse';
import { createPinia, setActivePinia } from 'pinia';
import { shallowMount, flushPromises } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';
import { useRoute } from 'vue-router';

vi.mock('vue-router', () => ({
  useRoute: vi.fn(),
}));

describe('CivilCaseDetails.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    (useRoute as unknown as Mock).mockReturnValue({
      params: {
        fileNumber: '123',
        section: undefined,
      },
    });
  });

  it('syncs selected files for the current civil case on load', async () => {
    const httpService = {
      get: vi.fn().mockResolvedValue({
        fileNumberTxt: 'CIV-123-TXT',
        physicalFileId: 'PF-123',
        sealedYN: 'N',
        party: [
          {
            partyId: 'P1',
            roleTypeDescription: 'Plaintiff',
            counsel: [],
            leftRightCd: 'L',
            givenNm: 'Jane',
            lastNm: 'Doe',
            orgNm: '',
          },
        ],
        hearingRestriction: [],
        document: [],
        referenceDocument: [],
        courtClassCd: 'A',
        activityClassCd: 'B',
      }),
      post: vi.fn(),
    };

    const darsService = {
      getTranscripts: vi.fn().mockResolvedValue([]),
    };

    const courtFileSearchStore = useCourtFileSearchStore();
    courtFileSearchStore.clearSelectedFiles();

    shallowMount(CivilCaseDetails, {
      global: {
        provide: {
          httpService,
          darsService,
        },
        stubs: {
          CourtFilesSelector: true,
          CivilSidePanel: true,
          CaseHeader: true,
        },
      },
    });

    await flushPromises();

    expect(httpService.get).toHaveBeenCalledWith('api/files/civil/123');
    expect(courtFileSearchStore.selectedFiles).toEqual([
      {
        key: '123',
        value: 'CIV-123-TXT',
      },
    ]);
  });

  it('hides stale case content on a wrapped 403 and allows navigation to another civil case', async () => {
    (useRoute as unknown as Mock).mockReturnValue({ params: { fileNumber: '123' } });
    const caseDetails = (id: string) => ({
      physicalFileId: id,
      fileNumberTxt: `Civil ${id}`,
      sealedYN: 'N',
      party: [{ partyId: '1', roleTypeDescription: 'Plaintiff', counsel: [], leftRightCd: 'L', givenNm: 'Jane', lastNm: 'Doe' }],
      hearingRestriction: [],
      document: [],
      referenceDocument: [],
      courtClassCd: 'F',
      activityClassCd: 'B',
    });
    let resolveStale!: (value: ReturnType<typeof caseDetails>) => void;
    const staleResponse = new Promise<ReturnType<typeof caseDetails>>((resolve) => { resolveStale = resolve; });
    let rejectStale!: (error: CustomAPIError) => void;
    const staleDenial = new Promise<never>((_, reject) => { rejectStale = reject; });
    const httpService = {
      get: vi.fn()
        .mockResolvedValueOnce(caseDetails('123'))
        .mockReturnValueOnce(staleResponse)
        .mockRejectedValueOnce(new CustomAPIError('Forbidden', {
          isAxiosError: true, response: { status: 403 },
        }))
        .mockResolvedValueOnce(caseDetails('126'))
        .mockReturnValueOnce(staleDenial)
        .mockResolvedValueOnce(caseDetails('128')),
    };
    const staleTranscripts = [{ id: 'stale', orderId: 'stale' }];
    let resolveStaleTranscripts!: (value: typeof staleTranscripts) => void;
    const transcriptResponse = new Promise<typeof staleTranscripts>((resolve) => {
      resolveStaleTranscripts = resolve;
    });
    const darsService = {
      getTranscripts: vi.fn()
        .mockReturnValueOnce(transcriptResponse)
        .mockResolvedValue([]),
    };
    const wrapper = shallowMount(CivilCaseDetails, {
      global: {
        provide: { httpService, darsService },
        stubs: { CourtFilesSelector: true, CivilSidePanel: true, CaseHeader: true },
      },
    });

    await flushPromises();
    expect(wrapper.getComponent({ name: 'CaseHeader' }).props('fileId')).toBe('123');
    const selector = wrapper.getComponent({ name: 'CourtFilesSelector' });
    selector.vm.$emit('update:modelValue', '124');
    await flushPromises();
    selector.vm.$emit('update:modelValue', '125');
    await flushPromises();
    resolveStale(caseDetails('124'));
    await flushPromises();

    expect(wrapper.text()).toContain('You are not authorized to access this page.');
    expect(wrapper.findComponent({ name: 'CaseHeader' }).exists()).toBe(false);
    expect(useCivilFileStore().civilFileInformation.detailsData).toBeUndefined();
    expect(wrapper.vm.loading).toBe(false);
    expect(darsService.getTranscripts.mock.calls).toEqual([['123']]);

    selector.vm.$emit('update:modelValue', '126');
    await flushPromises();
    resolveStaleTranscripts(staleTranscripts);
    await flushPromises();
    expect(selector.props('modelValue')).toBe('126');
    expect(wrapper.getComponent({ name: 'CaseHeader' }).props('fileId')).toBe('126');
    expect(wrapper.getComponent({ name: 'CaseHeader' }).props('transcripts')).toEqual([]);
    expect(wrapper.text()).not.toContain('You are not authorized to access this page.');

    selector.vm.$emit('update:modelValue', '127');
    await flushPromises();
    selector.vm.$emit('update:modelValue', '128');
    await flushPromises();
    rejectStale(new CustomAPIError('Forbidden', {
      isAxiosError: true, response: { status: 403 },
    }));
    await flushPromises();

    expect(wrapper.getComponent({ name: 'CaseHeader' }).props('fileId')).toBe('128');
    expect(useCivilFileStore().civilFileInformation.detailsData.physicalFileId).toBe('128');
    expect(wrapper.text()).not.toContain('You are not authorized to access this page.');
  });
});
