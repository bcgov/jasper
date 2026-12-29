import CourtFileSearchResult from '@/components/courtfilesearch/CourtFileSearchResult.vue';
import { FileDetail } from '@/types/courtFileSearch';
import { flushPromises, mount } from '@vue/test-utils';
import { expect, it } from 'vitest';
import { createVuetify } from 'vuetify';
import { VBanner, VDataTableVirtual } from 'vuetify/components';

const file = (physicalFileId: string, courtLevelCd?: string) => ({
  physicalFileId,
  fileNumberTxt: `Case ${physicalFileId}`,
  courtLevelCd,
  courtClassCd: 'F',
  participant: [{ fullNm: `Party ${physicalFileId}`, charge: [] }],
  sealStatusCd: 'NA',
} as FileDetail);

it('keeps search results visible and opens only cases with permitted or missing classifications', async () => {
  const provincial = file('100', 'P');
  const stale = file('200', 'P');
  const appeal = file('200', 'A');
  const unclassified = file('300');
  const sharedId = { ...file('100', 'S'), fileNumberTxt: 'Prohibited duplicate' };
  const missingId = { ...file('', 'A'), fileNumberTxt: 'Prohibited with no ID' };
  const unknownLevel = { ...file('', 'other'), fileNumberTxt: 'Unknown classification' };
  const wrapper = mount(CourtFileSearchResult, {
    props: {
      modelValue: [provincial, stale, unknownLevel],
      searchResults: [provincial, sharedId, appeal, unclassified, missingId, unknownLevel],
      courtRooms: [],
      classes: [],
      isCriminal: false,
      isSearching: false,
      isSearchResultsOver: false,
    },
    global: {
      plugins: [createVuetify({
        components: { VBanner, VDataTableVirtual },
        display: { mobileBreakpoint: 0 },
      })],
    },
  });
  await flushPromises();

  const rows = wrapper.findAll('.v-data-table__tr');
  const appealRow = rows.find((row) => row.text().includes('Case 200'))!;
  expect(appealRow.findAll('td').map((cell) => cell.text())).toContain('Case 200');
  expect(appealRow.text()).toContain('Party 200');
  expect(appealRow.find('a').exists()).toBe(false);

  const viewFiles = wrapper.findAll('v-btn').find((button) => button.text() === 'View case details')!;
  await viewFiles.trigger('click');
  expect(wrapper.emitted('files-viewed')?.[0]).toEqual([[
    { key: '100', value: 'Case 100' },
    { key: '', value: 'Unknown classification' },
  ]]);

  const unclassifiedRow = rows.find((row) => row.text().includes('Case 300'))!;
  await unclassifiedRow.get('a').trigger('click');
  expect(wrapper.emitted('files-viewed')?.[1]).toEqual([[{ key: '300', value: 'Case 300' }]]);
});
