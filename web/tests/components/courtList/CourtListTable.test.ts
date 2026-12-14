import CourtListTable from '@/components/courtlist/CourtListTable.vue';
import CourtListTableActionBarGroup from '@/components/courtlist/CourtListTableActionBarGroup.vue';
import shared from '@/components/shared';
import { useCourtFileSearchStore } from '@/stores';
import { CourtListAppearance } from '@/types/courtlist';
import { flushPromises, mount } from '@vue/test-utils';
import { createPinia } from 'pinia';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createVuetify } from 'vuetify';
import { VBanner, VDataTableVirtual, VIcon } from 'vuetify/components';

const appearance = (appearanceId: string, courtLevelCd?: string, criminal = false) => ({
  appearanceId,
  appearanceSequenceNumber: appearanceId,
  physicalFileId: criminal ? '' : appearanceId,
  justinNo: criminal ? appearanceId : '',
  courtDivisionCd: criminal ? 'R' : 'I',
  courtClassCd: criminal ? 'A' : 'F',
  courtFileNumber: `File ${appearanceId}`,
  aslCourtFileNumber: `File ${appearanceId}`,
  styleOfCause: `Parties ${appearanceId}`,
  counselNames: [],
  courtLevelCd,
} as CourtListAppearance);

const mountTable = (data: CourtListAppearance[]) => mount(CourtListTable, {
  props: { data, search: '' },
  global: {
    plugins: [createPinia(), createVuetify({
      components: { VBanner, VDataTableVirtual, VIcon },
      display: { mobileBreakpoint: 0 },
    })],
    stubs: { CivilAppearanceDetails: true, CourtListTableActionBarGroup: true },
  },
});

describe('CourtListTable court file access', () => {
  afterEach(() => vi.restoreAllMocks());

  it('keeps the scheduling rows and excludes Supreme and Appeal rows from selection and navigation', async () => {
    const rows = [appearance('1', 'P', true), appearance('2', 'S', true),
      appearance('3', 'A', true), appearance('4', undefined, true),
      appearance('5', 'X', true)];
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    const bundle = vi.spyOn(shared, 'openCourtListCriminalBundle').mockImplementation(() => {});
    const wrapper = mountTable(rows);
    await flushPromises();

    const renderedRows = wrapper.findAll('.v-data-table__tr');
    for (const id of ['2', '3']) {
      const row = renderedRows.find((candidate) => candidate.text().includes(`File ${id}`))!;
      expect(row.findAll('td').map((cell) => cell.text())).toContain(`File ${id}`);
      expect(row.text()).toContain(`Parties ${id}`);
      expect(row.find('a').exists()).toBe(false);
      expect(row.find('.v-data-table__td--expanded-row .v-icon').exists()).toBe(false);
      expect(row.get('input[type="checkbox"]').attributes('disabled')).toBeDefined();
    }

    const actionBar = wrapper.getComponent(CourtListTableActionBarGroup);
    const provincial = renderedRows.find((row) => row.text().includes('File 1'))!;
    await provincial.get('input[type="checkbox"]').trigger('click');
    expect(actionBar.props('selected').map((item) => item.appearanceId)).toEqual(['1']);

    await wrapper.get('thead input[type="checkbox"]').setValue(true);
    expect(actionBar.props('selected').map((item) => item.appearanceId)).toEqual(['1', '4', '5']);

    actionBar.vm.$emit('view-case-details', rows);
    expect(open).toHaveBeenCalledWith('/criminal-file/1');
    expect(useCourtFileSearchStore().selectedFiles.map((file) => file.key)).toEqual(['1', '4', '5']);
    actionBar.vm.$emit('view-key-documents', rows, []);
    expect(bundle.mock.calls[0][0].map((item) => item.appearanceId)).toEqual(['1', '4', '5']);

    const unclassified = renderedRows.find((row) => row.text().includes('File 4'))!;
    await unclassified.get('a').trigger('click');
    expect(open).toHaveBeenLastCalledWith('/criminal-file/4');

    const unrecognized = renderedRows.find((row) => row.text().includes('File 5'))!;
    await unrecognized.get('a').trigger('click');
    expect(open).toHaveBeenLastCalledWith('/criminal-file/5');
  });

  it.each(['S', 'A'])('drops a filtered Provincial selection when its level becomes %s', async (courtLevelCd) => {
    const provincial = appearance('1', 'P');
    const prohibited = appearance('1', courtLevelCd);
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    const wrapper = mountTable([provincial]);
    await flushPromises();
    await wrapper.get('.v-data-table__tr input[type="checkbox"]').trigger('click');
    await wrapper.get('.v-data-table__td--expanded-row .v-icon').trigger('click');
    expect(wrapper.find('.expanded').exists()).toBe(true);
    const actionBar = wrapper.getComponent(CourtListTableActionBarGroup);
    expect(actionBar.props('selected')).toHaveLength(1);
    actionBar.vm.$emit('view-case-details', [provincial]);
    expect(open).toHaveBeenCalledWith('/civil-file/1');

    await wrapper.setProps({ data: [], allAppearances: [provincial] });
    expect(wrapper.getComponent(CourtListTableActionBarGroup).props('selected')).toHaveLength(1);

    await wrapper.setProps({ allAppearances: [prohibited] });
    expect(actionBar.props('selected')).toEqual([]);
    await wrapper.setProps({ data: [prohibited] });
    expect(wrapper.text()).toContain('File 1');
    expect(wrapper.find('.expanded').exists()).toBe(false);
    expect(wrapper.getComponent(CourtListTableActionBarGroup).props('selected')).toEqual([]);
    actionBar.vm.$emit('view-case-details', [provincial]);
    expect(open).toHaveBeenCalledTimes(1);

    const refreshed = { ...provincial };
    await wrapper.setProps({ data: [refreshed], allAppearances: [refreshed] });
    expect(wrapper.find('.expanded').exists()).toBe(false);
    expect(wrapper.getComponent(CourtListTableActionBarGroup).props('selected')).toEqual([]);
  });

  it('drops a reclassified selection by its PCSS ID when the case-system appearance ID is missing', async () => {
    const provincial = { ...appearance('1', 'P', true), appearanceId: '', pcssAppearanceId: 101 };
    const supreme = { ...provincial, courtLevelCd: 'S' };
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    const bundle = vi.spyOn(shared, 'openCourtListCriminalBundle').mockImplementation(() => {});
    const wrapper = mountTable([provincial]);
    await flushPromises();
    await wrapper.get('.v-data-table__tr input[type="checkbox"]').trigger('click');

    const actionBar = wrapper.getComponent(CourtListTableActionBarGroup);
    const selected = actionBar.props('selected');
    expect(selected).toHaveLength(1);

    await wrapper.setProps({ data: [supreme] });
    expect(actionBar.props('selected')).toEqual([]);
    actionBar.vm.$emit('view-case-details', selected);
    actionBar.vm.$emit('view-key-documents', selected, []);
    expect(open).not.toHaveBeenCalled();
    expect(bundle).not.toHaveBeenCalled();
  });

  it.each([true, false])('keeps allowed rows with missing or shared appearance IDs after refresh (PCSS IDs present: %s)', async (hasPcssIds) => {
    const provincial = { ...appearance('1', 'P'), pcssAppearanceId: hasPcssIds ? 101 : undefined };
    const sharedId = {
      ...appearance('2', 'S'),
      appearanceId: provincial.appearanceId,
      physicalFileId: provincial.physicalFileId,
      pcssAppearanceId: hasPcssIds ? 102 : undefined,
    };
    const unclassified = { ...appearance('3'), appearanceId: '' };
    const missingId = { ...appearance('4', 'A'), appearanceId: '', physicalFileId: unclassified.physicalFileId };
    const rows = [provincial, sharedId, unclassified, missingId];
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    const wrapper = mountTable(rows);
    await flushPromises();

    await wrapper.get('thead input[type="checkbox"]').setValue(true);

    const actionBar = wrapper.getComponent(CourtListTableActionBarGroup);
    const selected = actionBar.props('selected');
    const allowedFileNumbers = [provincial.courtFileNumber, unclassified.courtFileNumber];
    expect(selected.map((item) => item.courtFileNumber)).toEqual(allowedFileNumbers);

    await wrapper.setProps({ data: rows.map((item) => ({ ...item })) });
    expect(actionBar.props('selected').map((item) => item.courtFileNumber)).toEqual(allowedFileNumbers);
    actionBar.vm.$emit('view-case-details', selected);
    expect(open).toHaveBeenCalledWith('/civil-file/1');
    expect(useCourtFileSearchStore().selectedFiles.map((file) => file.key)).toEqual(['1', '3']);
  });

  it('drops a reclassified PCSS appearance when another row on the same file remains permitted', async () => {
    const provincial = { ...appearance('1', 'P'), pcssAppearanceId: 101 };
    const other = { ...provincial, pcssAppearanceId: 102, styleOfCause: 'Other parties' };
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    const wrapper = mountTable([provincial, other]);
    await flushPromises();
    await wrapper.get('thead input[type="checkbox"]').setValue(true);

    const actionBar = wrapper.getComponent(CourtListTableActionBarGroup);
    const selected = actionBar.props('selected');
    expect(selected).toHaveLength(2);

    await wrapper.setProps({ data: [{ ...provincial, courtLevelCd: 'A' }, { ...other }] });
    expect(actionBar.props('selected').map((item) => item.pcssAppearanceId)).toEqual([102]);
    actionBar.vm.$emit('view-case-details', [provincial]);
    expect(open).not.toHaveBeenCalled();
    await wrapper.get('.v-data-table__tr a').trigger('click');
    expect(open).toHaveBeenCalledWith('/civil-file/1');
  });
});
