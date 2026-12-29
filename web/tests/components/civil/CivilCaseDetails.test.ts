import CaseHeader from '@/components/case-details/common/CaseHeader.vue';
import CourtFilesSelector from '@/components/case-details/common/CourtFilesSelector.vue';
import CivilCaseDetails from '@/components/civil/CivilCaseDetails.vue';
import { useCivilFileStore, useCourtFileSearchStore } from '@/stores';
import { CustomAPIError } from '@/types/ApiResponse';
import { flushPromises, shallowMount } from '@vue/test-utils';
import { AxiosError, AxiosHeaders } from 'axios';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';
import { defineComponent, h } from 'vue';
import { useRoute } from 'vue-router';

vi.mock('vue-router', () => ({
  useRoute: vi.fn(),
}));

const genericError = 'Unable to load the civil file details. Please try again.';
const forbiddenError = 'You are not authorized to access this page.';
const fileDetails = (fileNumber = '123') => ({
  fileNumberTxt: `CIV-${fileNumber}-TXT`,
  physicalFileId: `PF-${fileNumber}`,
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
});

const retrievalError = (status?: number) => {
  const message = 'Internal upstream error details';
  const response =
    status === undefined
      ? undefined
      : {
          data: message,
          status,
          statusText: '',
          headers: {},
          config: { headers: new AxiosHeaders() },
        };
  const axiosError = new AxiosError(
    message,
    status === undefined ? AxiosError.ERR_NETWORK : undefined,
    response?.config,
    undefined,
    response
  );
  return new CustomAPIError(message, axiosError);
};

const skeletonLoader = defineComponent({
  props: { loading: Boolean },
  setup(props, { slots }) {
    return () =>
      props.loading
        ? h('div', { 'data-test': 'file-loading' })
        : slots.default?.();
  },
});

const getFile = vi.fn();
const getTranscripts = vi.fn();
const mountCase = () =>
  shallowMount(CivilCaseDetails, {
    global: {
      provide: {
        httpService: { get: getFile },
        darsService: { getTranscripts },
      },
      stubs: {
        'v-skeleton-loader': skeletonLoader,
        CourtFilesSelector: true,
        CivilSidePanel: true,
        CaseHeader: true,
      },
    },
  });

const selectFile = async (
  wrapper: ReturnType<typeof mountCase>,
  fileNumber: string
) => {
  wrapper
    .getComponent(CourtFilesSelector)
    .vm.$emit('update:modelValue', fileNumber);
  await flushPromises();
};

const seedSelectedFiles = () => {
  const files = [
    { key: '123', value: 'CIV-123-TXT' },
    { key: '456', value: 'CIV-456-SEARCH' },
  ];
  useCourtFileSearchStore().addFilesForViewing({
    searchCriteria: {},
    searchResults: [],
    files,
  });
  return files;
};

describe('CivilCaseDetails.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    getFile.mockResolvedValue(fileDetails());
    getTranscripts.mockResolvedValue([]);
    (useRoute as unknown as Mock).mockReturnValue({
      params: {
        fileNumber: '123',
        section: undefined,
      },
    });
  });

  it('renders a file with no documents and syncs the selected files', async () => {
    const wrapper = mountCase();

    await flushPromises();

    expect(getFile).toHaveBeenCalledWith('api/files/civil/123');
    expect(useCourtFileSearchStore().selectedFiles).toEqual([
      { key: '123', value: 'CIV-123-TXT' },
    ]);
    expect(wrapper.getComponent(CaseHeader).props('details')).toMatchObject({
      fileNumberTxt: 'CIV-123-TXT',
      document: [],
      courtClassCd: 'A',
    });
    expect(wrapper.find('[role="alert"]').exists()).toBe(false);
  });

  it('renders a valid file even when there is no extracted case information', async () => {
    getFile.mockResolvedValue({ ...fileDetails(), party: [] });
    const wrapper = mountCase();

    await flushPromises();

    expect(wrapper.getComponent(CaseHeader).props('fileId')).toBe('PF-123');
    expect(wrapper.find('[role="alert"]').exists()).toBe(false);
  });

  it('does not carry populated case information into an empty selection', async () => {
    seedSelectedFiles();
    const emptyFile = { ...fileDetails('456'), party: [] };
    getFile
      .mockResolvedValueOnce({
        ...fileDetails(),
        sealedYN: 'Y',
        document: [
          {
            civilDocumentId: 'DOC-123',
            documentTypeCd: 'AFF',
            documentTypeDescription: 'Affidavit',
            category: 'Affidavits',
            filedDt: '2026-01-05',
            imageId: 'IMG-123',
            sealedYN: 'N',
          },
        ],
      })
      .mockResolvedValueOnce(emptyFile);
    const store = useCivilFileStore();
    const wrapper = mountCase();
    await flushPromises();

    expect(store.civilFileInformation).toMatchObject({
      fileNumber: '123',
      isSealed: true,
      leftPartiesInfo: [{ partyId: 'P1' }],
      documentsInfo: [{ documentId: 'DOC-123' }],
      categories: ['Affidavits'],
    });

    await selectFile(wrapper, '456');

    const header = wrapper.getComponent(CaseHeader);
    expect(header.props('fileId')).toBe('PF-456');
    expect(header.props('details')).toMatchObject(emptyFile);
    expect(store.civilFileInformation).toMatchObject({
      fileNumber: '456',
      isSealed: false,
      leftPartiesInfo: [],
      documentsInfo: [],
      categories: [],
    });
    expect(wrapper.find('[role="alert"]').exists()).toBe(false);
  });

  it.each([
    { name: 'HTTP 403', status: 403, message: forbiddenError },
    { name: 'HTTP 400', status: 400, message: genericError },
    { name: 'HTTP 500', status: 500, message: genericError },
    { name: 'a network failure', status: undefined, message: genericError },
  ])(
    'shows the inline error for $name without initializing case content',
    async ({ status, message }) => {
      getFile.mockRejectedValue(retrievalError(status));
      const wrapper = mountCase();

      await flushPromises();

      expect(wrapper.get('[role="alert"]').text()).toBe(message);
      expect(wrapper.find('[data-test="file-loading"]').exists()).toBe(false);
      expect(wrapper.findComponent(CaseHeader).exists()).toBe(false);
      expect(getTranscripts).not.toHaveBeenCalled();
    }
  );

  it('shows the generic error when the request returns no file', async () => {
    getFile.mockResolvedValue(null);
    const wrapper = mountCase();

    await flushPromises();

    expect(wrapper.get('[role="alert"]').text()).toBe(genericError);
    expect(wrapper.findComponent(CaseHeader).exists()).toBe(false);
  });

  it('hides the previous case after a failed selection and preserves the file list', async () => {
    const files = seedSelectedFiles();
    getFile
      .mockResolvedValueOnce(fileDetails())
      .mockRejectedValueOnce(retrievalError(400));
    const wrapper = mountCase();
    await flushPromises();
    expect(wrapper.findComponent(CaseHeader).exists()).toBe(true);

    await selectFile(wrapper, '456');

    expect(getFile).toHaveBeenLastCalledWith('api/files/civil/456');
    expect(wrapper.get('[role="alert"]').text()).toBe(genericError);
    expect(wrapper.findComponent(CaseHeader).exists()).toBe(false);
    expect(wrapper.getComponent(CourtFilesSelector).props('files')).toEqual(
      files
    );
  });

  it('clears the error and renders the next successful selection', async () => {
    const files = seedSelectedFiles();
    getFile
      .mockRejectedValueOnce(retrievalError(403))
      .mockResolvedValueOnce(fileDetails('456'));
    const wrapper = mountCase();
    await flushPromises();
    expect(wrapper.get('[role="alert"]').text()).toBe(forbiddenError);

    await selectFile(wrapper, '456');

    expect(wrapper.find('[role="alert"]').exists()).toBe(false);
    expect(wrapper.getComponent(CaseHeader).props('fileId')).toBe('PF-456');
    expect(useCourtFileSearchStore().selectedFiles).toEqual([
      files[0],
      { key: '456', value: 'CIV-456-TXT' },
    ]);
  });

  it('does not show a retrieval error from a different file', async () => {
    seedSelectedFiles();
    let rejectEarlier!: (reason: unknown) => void;
    let resolveSelected!: (details: ReturnType<typeof fileDetails>) => void;
    getFile
      .mockReturnValueOnce(
        new Promise<never>((_, reject) => {
          rejectEarlier = reject;
        })
      )
      .mockReturnValueOnce(
        new Promise<ReturnType<typeof fileDetails>>((resolve) => {
          resolveSelected = resolve;
        })
      );
    const wrapper = mountCase();
    await flushPromises();
    await selectFile(wrapper, '456');

    rejectEarlier(retrievalError(403));
    await flushPromises();
    expect(wrapper.find('[role="alert"]').exists()).toBe(false);

    resolveSelected(fileDetails('456'));
    await flushPromises();
    expect(wrapper.getComponent(CaseHeader).props('fileId')).toBe('PF-456');
  });
});
