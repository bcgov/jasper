import CriminalCaseDetails from '@/components/criminal/CriminalCaseDetails.vue';
import {
  useCourtFileSearchStore,
  useCriminalFileStore,
  useSnackbarStore,
} from '@/stores';
import { CustomAPIError } from '@/types/ApiResponse';
import { createPinia, setActivePinia } from 'pinia';
import { shallowMount, flushPromises } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';
import { useRoute } from 'vue-router';

vi.mock('vue-router', () => ({
  useRoute: vi.fn(),
}));

describe('CriminalCaseDetails.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    (useRoute as unknown as Mock).mockReturnValue({
      params: {
        fileNumber: '789',
      },
    });
  });

  it('syncs selected files for the current criminal case when overview loads', async () => {
    const filesService = {
      criminalFileOverview: vi.fn().mockResolvedValue({
        justinNo: 'J-789',
        fileNumberTxt: 'CRIM-789-TXT',
        participant: [],
        crown: [],
        witness: [],
        appearances: { apprDetail: [] },
        hearingRestriction: [],
        courtLevelCd: 'P',
        courtClassCd: 'A',
        activityClassCd: 'B',
      }),
      criminalFileParticipants: vi.fn().mockResolvedValue([]),
      criminalFileAppearances: vi.fn().mockResolvedValue({ apprDetail: [] }),
      criminalFileHearingRestrictions: vi.fn().mockResolvedValue([]),
    };

    const httpService = {
      post: vi.fn(),
    };

    const darsService = {
      getTranscripts: vi.fn().mockResolvedValue([]),
    };

    const courtFileSearchStore = useCourtFileSearchStore();
    courtFileSearchStore.clearSelectedFiles();

    shallowMount(CriminalCaseDetails, {
      global: {
        provide: {
          filesService,
          httpService,
          darsService,
        },
        stubs: {
          CourtFilesSelector: true,
          CriminalSidePanel: true,
          CaseHeader: true,
        },
      },
    });

    await flushPromises();

    expect(filesService.criminalFileOverview).toHaveBeenCalledWith('789');
    expect(courtFileSearchStore.selectedFiles).toEqual([
      {
        key: '789',
        value: 'CRIM-789-TXT',
      },
    ]);
  });

  it('stops criminal section requests for a denied file and ignores stale responses during navigation', async () => {
    (useRoute as unknown as Mock).mockReturnValue({ params: { fileNumber: '789' } });
    const overview = (id: string) => ({
      justinNo: id, fileNumberTxt: `Criminal ${id}`, participant: [], crown: [], witness: [],
      appearances: { apprDetail: [] }, hearingRestriction: [], courtLevelCd: 'P', courtClassCd: 'A',
    });
    let resolveStale!: (value: ReturnType<typeof overview>) => void;
    const staleOverview = new Promise<ReturnType<typeof overview>>((resolve) => { resolveStale = resolve; });
    const filesService = {
      criminalFileOverview: vi.fn()
        .mockResolvedValueOnce(overview('789'))
        .mockReturnValueOnce(staleOverview)
        .mockRejectedValueOnce(new CustomAPIError('Forbidden', {
          isAxiosError: true, response: { status: 403 },
        }))
        .mockResolvedValueOnce(overview('792')),
      criminalFileParticipants: vi.fn()
        .mockResolvedValueOnce([])
        .mockRejectedValueOnce(new CustomAPIError('Forbidden', {
          isAxiosError: true, response: { status: 403 },
        })),
      criminalFileAppearances: vi.fn().mockResolvedValue({ apprDetail: [] }),
      criminalFileHearingRestrictions: vi.fn().mockResolvedValue([]),
    };
    const darsService = { getTranscripts: vi.fn().mockResolvedValue([]) };
    const wrapper = shallowMount(CriminalCaseDetails, {
      global: {
        provide: { filesService, httpService: { post: vi.fn() }, darsService },
        stubs: { CourtFilesSelector: true, CriminalSidePanel: true, CaseHeader: true },
      },
    });

    await flushPromises();
    expect(wrapper.getComponent({ name: 'CaseHeader' }).props('fileId')).toBe('789');
    const selector = wrapper.getComponent({ name: 'CourtFilesSelector' });
    selector.vm.$emit('update:modelValue', '790');
    await flushPromises();
    selector.vm.$emit('update:modelValue', '791');
    await flushPromises();
    resolveStale(overview('790'));
    await flushPromises();

    expect(wrapper.text()).toContain('You are not authorized to access this page.');
    expect(wrapper.findComponent({ name: 'CaseHeader' }).exists()).toBe(false);
    expect(wrapper.vm.loading).toBe(false);
    expect(useCriminalFileStore().criminalFileInformation.detailsData).toBeUndefined();
    expect(filesService.criminalFileParticipants.mock.calls).toEqual([['789']]);
    expect(filesService.criminalFileAppearances.mock.calls).toEqual([['789']]);
    expect(filesService.criminalFileHearingRestrictions.mock.calls).toEqual([['789']]);
    expect(darsService.getTranscripts.mock.calls).toEqual([[undefined, '789']]);

    selector.vm.$emit('update:modelValue', '792');
    await flushPromises();
    expect(selector.props('modelValue')).toBe('792');
    expect(wrapper.getComponent({ name: 'CaseHeader' }).props('fileId')).toBe('792');
    expect(wrapper.text()).not.toContain('You are not authorized to access this page.');
    expect(useSnackbarStore().title).toBe('Access denied');
    expect(useSnackbarStore().message).toBe(
      'You are not authorized to access these participants.'
    );
    expect(filesService.criminalFileAppearances).toHaveBeenLastCalledWith('792');
    expect(filesService.criminalFileHearingRestrictions).toHaveBeenLastCalledWith('792');
    expect(darsService.getTranscripts).toHaveBeenLastCalledWith(undefined, '792');
  });
});
