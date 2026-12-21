<template>
  <v-data-table-virtual
    v-model="selected"
    must-sort
    :sort-by="sortBy"
    :items="data"
    :headers
    :search="search"
    :group-by
    :row-props="getRowProps"
    :return-object="true"
    show-expand
    show-select
    items-per-page="100"
    class="pb-5 notes-outside-table"
  >
    <template
      v-slot:[`item.data-table-expand`]="{
        internalItem,
        isExpanded,
        toggleExpand,
      }"
    >
      <v-icon
        color="primary"
        :icon="isExpanded(internalItem) ? mdiChevronUp : mdiChevronDown"
        @click="toggleExpand(internalItem)"
      />
    </template>
    <template v-slot:[`expanded-row`]="{ columns, item }">
      <tr class="expanded">
        <td :colspan="columns.length">
          <CourtListCriminalDetails
            v-if="item.courtDivisionCd === DivisionEnum.R"
            :fileId="item.justinNo"
            :appearanceId="item.appearanceId"
            :partId="item.profPartId"
            :courtClass="item.courtClassCd"
          />
          <CivilAppearanceDetails
            v-else
            :fileId="item.physicalFileId"
            :appearanceId="item.appearanceId"
            :showBinder="true"
            :courtClassCd="item.courtClassCd"
          />
        </td>
      </tr>
    </template>
    <template #[`item.accusedNm`]="{ item, value }">
      <a href="#" @click.prevent="viewCaseDetails([item])">
        {{ value }}
      </a>
    </template>
    <template
      v-slot:[`group-header`]="{ item, columns, isGroupOpen, toggleGroup }"
    >
      <tr>
        <td class="pa-0" style="height: 1rem" :colspan="columns.length">
          <v-banner
            :class="
              bannerClasses[getGroupDisplayName(item.value)] || 'table-banner'
            "
            :ref="
              () => {
                if (!isGroupOpen(item)) toggleGroup(item);
              }
            "
          >
            {{ getGroupDisplayName(item.value) }}
          </v-banner>
        </td>
      </tr>
    </template>
    <template v-slot:[`item.icons`]="{ item }">
      <template v-if="item.isComplete">
        <TooltipIcon
          text="Appearance is complete, one or more of the charges has a recorded result"
          :icon="mdiCheck"
        />
      </template>
      <template v-else-if="item.appearanceStatusCd === 'CNCL'">
        <TooltipIcon text="Cancelled" :icon="mdiTrashCanOutline" />
      </template>

      <template v-else-if="item.appearanceStatusCd === 'UNCF'">
        <TooltipIcon text="Unconfirmed" :icon="mdiCircleHalfFull" />
      </template>

      <template v-if="item.homeLocationNm">
        <v-btn
          v-if="canUseEnhancedCourtLocation"
          variant="text"
          icon
          size="small"
          @click="openCourtLocation(item)"
        >
          <TooltipIcon
            :text="'Court file home location: ' + item.homeLocationNm"
            :icon="mdiHomeOutline"
          />
        </v-btn>
        <TooltipIcon
          v-else
          :text="'Court file home location: ' + item.homeLocationNm"
          :icon="mdiHomeOutline"
        />
      </template>
      <template v-if="item.courtLevelCd === CourtLevelEnum.S">
        <TooltipIcon text="Supreme Court appearance" :icon="mdiBank" />
      </template>
    </template>
    <template v-slot:[`item.estimatedTime`]="{ item }">
      {{ hoursMinsFormatter(item.estimatedTimeHour, item.estimatedTimeMin) }}
    </template>
    <template v-slot:[`item.fileMarkers`]="{ item }">
      <FileMarkers
        class-override="ml-1 mt-1"
        :markers="getFileMarkers(item) ?? []"
      />
    </template>
    <template v-slot:[`item.appearanceReasonCd`]="{ value, item }">
      <v-tooltip :text="item.appearanceReasonDsc" location="top">
        <template v-slot:[`activator`]="{ props }">
          <span v-bind="props" class="has-tooltip">{{ value }}</span>
        </template>
      </v-tooltip>
    </template>
    <template v-slot:[`item.counselNames`]="{ item, value }">
      <v-tooltip
        :disabled="(item.counselNames?.length ?? 0) < 2"
        location="top"
      >
        <template #activator="{ props }">
          <span
            v-bind="props"
            :class="{ 'has-tooltip': (item.counselNames?.length ?? 0) > 1 }"
            >{{ value }}</span
          >
        </template>
        <span>
          <template v-for="(name, i) in item.counselNames" :key="i">
            {{ name }}<br v-if="i < (item.counselNames?.length ?? 0) - 1" />
          </template>
        </span>
      </v-tooltip>
    </template>
    <template v-slot:[`item.crown`]="{ value }">
      <v-tooltip :disabled="value?.length < 2" location="top">
        <template #activator="{ props }">
          <span :class="{ 'has-tooltip': value?.length > 1 }" v-bind="props">
            {{ renderName(value) }}
          </span>
        </template>
        <span>
          <template v-for="(person, i) in value" :key="i">
            {{ person?.lastNm }}, {{ person?.givenNm
            }}<br v-if="Number(i) < value.length - 1" />
          </template>
        </span>
      </v-tooltip>
    </template>
    <template v-slot:[`item.actions`]="{ item }">
      <v-tooltip v-if="item.scheduleNoteTxt" location="start">
        <template #activator="{ props: tooltipProps }">
          <v-btn
            v-bind="tooltipProps"
            icon
            variant="text"
            density="compact"
            :class="{
              'notes-trigger--hidden-empty':
                getNoteCount(item) === 0 && !props.launcherHovered,
              'notes-trigger-floating': true,
            }"
            @click="openNotes(item)"
          >
            <v-badge
              v-if="getNoteCount(item) > 0"
              :content="getNoteCount(item)"
              color="primary"
            >
              <v-icon :icon="mdiNoteTextOutline" />
            </v-badge>
            <v-icon v-else :icon="mdiNoteTextOutline" />
          </v-btn>
        </template>
        <span>{{ item.scheduleNoteTxt }}</span>
      </v-tooltip>
      <v-btn
        v-else
        icon
        variant="text"
        density="compact"
        :class="{
          'notes-trigger--hidden-empty':
            getNoteCount(item) === 0 && !props.launcherHovered,
          'notes-trigger-floating': true,
        }"
        @click="openNotes(item)"
      >
        <v-badge
          v-if="getNoteCount(item) > 0"
          :content="getNoteCount(item)"
          color="primary"
        >
          <v-icon :icon="mdiNoteTextOutline" />
        </v-badge>
        <v-icon v-else :icon="mdiNoteTextOutline" />
      </v-btn>
    </template>
  </v-data-table-virtual>
  <CourtListTableActionBarGroup
    :selected
    @view-case-details="viewCaseDetails"
    @view-key-documents="viewCriminalBundle"
    @view-informations="viewCriminalBundle"
    @view-judicial-binders="handleViewJudicialBinders"
  />
</template>

<script setup lang="ts">
  import CivilAppearanceDetails from '@/components/civil/CivilAppearanceDetails.vue';
  import CourtListTableActionBarGroup from '@/components/courtlist/CourtListTableActionBarGroup.vue';
  import shared from '@/components/shared';
  import FileMarkers from '@/components/shared/FileMarkers.vue';
  import TooltipIcon from '@/components/shared/TooltipIcon.vue';
  import { bannerClasses } from '@/constants/bannerClasses';
  import { PERMISSIONS } from '@/constants/permissions';
  import { useCourtFileSearchStore } from '@/stores';
  import {
    CourtClassEnum,
    CourtLevelEnum,
    DivisionEnum,
    FileMarkerEnum,
    KeyValueInfo,
  } from '@/types/common';
  import { CourtListAppearance } from '@/types/courtlist';
  import { NoteArtifact } from '@/types/UserArtifact';
  import { BinderRequest } from '@/types/DocumentBundleRequest';
  import { hoursMinsFormatter } from '@/utils/dateUtils';
  import {
    getCourtClassLabel,
    getEnumName,
    hasPermission,
  } from '@/utils/utils';
  import {
    mdiBank,
    mdiCheck,
    mdiChevronDown,
    mdiChevronUp,
    mdiCircleHalfFull,
    mdiHomeOutline,
    mdiNoteTextOutline,
    mdiTrashCanOutline,
  } from '@mdi/js';
  import { computed, ref } from 'vue';
  import { getAppearanceKey } from './courtListNoteContext';

  const emit = defineEmits<{
    (e: 'open-notes', appearance: CourtListAppearance): void;
    (
      event: 'open-location-info',
      opts: { locationId?: string; locationName?: string }
    ): void;
  }>();

  const selected = ref<CourtListAppearance[]>([]);
  const sortBy = ref([
    { key: 'appearanceSequenceNumber', order: 'asc' },
  ] as const);
  const groupBy = ref([
    {
      key: 'courtClassSort',
      order: 'asc',
    },
  ] as const);

  const canUseEnhancedCourtLocation = computed(() =>
    hasPermission(PERMISSIONS.USE_ENHANCED_COURT_LOCATION)
  );

  const props = defineProps<{
    data: CourtListAppearance[];
    search: string;
    notesByAppearanceId?: Record<string, NoteArtifact[]>;
    highlightAppearanceId?: string | null;
    launcherHovered?: boolean;
  }>();

  const courtClassOrder = [
    'Criminal - Adult',
    'Tickets',
    'Youth',
    'Family',
    'Small Claims',
  ];

  const data = computed(() =>
    props.data
      .map((item) => {
        const courtClass = getCourtClassLabel(item.courtClassCd);
        const orderIndex = courtClassOrder.indexOf(courtClass);
        const sortOrder = orderIndex === -1 ? 99 : orderIndex;

        return {
          ...item,
          courtClass,
          courtClassSort: `${sortOrder.toString().padStart(2, '0')}-${courtClass}`,
          groupOrder: item.courtClassCd,
        };
      })
      .sort((a, b) => {
        const aIndex = courtClassOrder.indexOf(a.courtClass);
        const bIndex = courtClassOrder.indexOf(b.courtClass);
        const aOrder = aIndex === -1 ? 99 : aIndex;
        const bOrder = bIndex === -1 ? 99 : bIndex;
        return aOrder - bOrder;
      })
  );
  const courtFileSearchStore = useCourtFileSearchStore();
  const headers = ref([
    { key: 'data-table-expand' },
    { key: 'data-table-group' },
    {
      title: '#',
      key: 'appearanceSequenceNumber',
    },
    { title: 'FILE #', key: 'courtFileNumber' },
    {
      title: '',
      key: 'icons',
      width: '5%',
      sortable: false,
    },
    {
      title: 'ACCUSED/PARTIES',
      key: 'accusedNm',
      value: (item: CourtListAppearance) => item.accusedNm || item.styleOfCause,
    },
    { title: 'TIME', key: 'appearanceTm' },
    { title: 'EST.', key: 'estimatedTime' },
    { title: 'ROOM', key: 'courtRoomCd' },
    { title: 'REASON', key: 'appearanceReasonCd' },
    { title: 'FILE MARKERS', key: 'fileMarkers', sortable: false },
    {
      title: 'COUNSEL',
      key: 'counselNames',
      value: (item: CourtListAppearance) =>
        renderCounselNames(item.counselNames),
    },
    { title: 'CROWN', key: 'crown' },
    {
      title: 'CASE AGE (days)',
      key: 'caseAgeDays',
      value: (item: CourtListAppearance) => item.caseAgeDays ?? '',
    },
    { title: '', key: 'actions', width: '1', sortable: false },
  ]);

  const renderName = (items: any[], additionalItem?: string) => {
    if (!items?.length && !additionalItem) {
      return '';
    }
    let name = items?.[0] ? `${items[0]?.lastNm}, ${items[0]?.givenNm}` : '';
    const count = (items?.length || 0) + (additionalItem ? 1 : 0);
    if (additionalItem && !name) {
      name = splitNames(additionalItem);
    }
    return count > 1 ? `${name} +${count - 1}` : name;
  };

  const renderCounselNames = (names: string[]) => {
    if (!names.length) {
      return '';
    }
    const [first] = names;
    return names.length > 1 ? `${first} +${names.length - 1}` : first;
  };

  const splitNames = (name: string) => {
    const [firstName, lastName] = name.split(' ');
    return `${lastName}, ${firstName}`;
  };

  const getFileMarkers = (item: CourtListAppearance) => {
    const {
      continuationYn,
      lackCourtTimeYn,
      otherFactorsYn,
      otherFactorsComment,
      appearanceAdjudicatorRestriction,
    } = item;

    let fileMarkers: {
      marker: FileMarkerEnum;
      value: string;
      notes?: string[];
    }[] = [
      { marker: FileMarkerEnum.CNT, value: continuationYn },
      { marker: FileMarkerEnum.LOCT, value: lackCourtTimeYn },
      {
        marker: FileMarkerEnum.OTH,
        value: otherFactorsYn,
        notes:
          otherFactorsYn === 'Y' && otherFactorsComment
            ? [otherFactorsComment]
            : [],
      },
    ];

    const restrictions = appearanceAdjudicatorRestriction
      ?.sort((a, b) =>
        a.hearingRestrictionTxt.localeCompare(b.hearingRestrictionTxt)
      )
      .map((ar) => ar.hearingRestrictionTxt);

    // Include AR if any
    if (restrictions && restrictions.length > 0) {
      fileMarkers.push({
        marker: FileMarkerEnum.ADJ,
        value: 'Y',
        notes: restrictions,
      });
    }

    // Criminal
    if (item.courtDivisionCd === DivisionEnum.R) {
      const [continuation, ...rest] = fileMarkers;
      const criminalFileMarkers = getCriminalFileMarkers(item);
      fileMarkers = [continuation, ...criminalFileMarkers, ...rest];
    }
    // Civil
    else if (item.courtDivisionCd === DivisionEnum.I) {
      const civilFileMarkers = getCivilFileMarkers(item);
      fileMarkers = [...civilFileMarkers, ...fileMarkers];
    }
    return fileMarkers;
  };

  const getCriminalFileMarkers = (item: CourtListAppearance) => {
    const { condSentenceOrderYn, detainedYn, inCustodyYn } = item;

    return [
      { marker: FileMarkerEnum.CSO, value: condSentenceOrderYn },
      { marker: FileMarkerEnum.DO, value: detainedYn },
      { marker: FileMarkerEnum.IC, value: inCustodyYn },
    ];
  };

  const getCivilFileMarkers = (item: CourtListAppearance) => {
    // Family
    if (item.courtClassCd === getEnumName(CourtClassEnum, CourtClassEnum.F)) {
      const { cfcsaYn } = item;

      return [{ marker: FileMarkerEnum.CPA, value: cfcsaYn }];
    }

    return [];
  };

  const viewCriminalBundle = async (
    appearances: CourtListAppearance[],
    categories: string[]
  ) => {
    if (appearances.length === 0) {
      return;
    }

    shared.openCourtListCriminalBundle(appearances, categories);
  };

  const handleViewJudicialBinders = (binders: BinderRequest[]) => {
    if (binders.length === 0) {
      return;
    }

    shared.openJudicialBinderDocuments(binders);
  };

  const viewCaseDetails = (selectedItems: CourtListAppearance[]) => {
    if (selectedItems.length === 0) {
      return;
    }

    const { justinNo, physicalFileId, courtDivisionCd } = selectedItems[0];

    // User can only view case details of the same class which means the same division as well.
    const isCriminal = courtDivisionCd === DivisionEnum.R;

    // Prepare the first case detail info
    const number = isCriminal ? justinNo : physicalFileId;
    const caseDetailUrl = `/${isCriminal ? 'criminal-file' : 'civil-file'}/${number}`;

    // Make a list of unique key (justinNo or physicalFileId) - value (file number) pairs
    const files = Array.from(
      new Map(
        selectedItems.map(
          ({ justinNo, physicalFileId, aslCourtFileNumber }) => [
            isCriminal ? justinNo : physicalFileId,
            {
              key: isCriminal ? justinNo : physicalFileId,
              value: aslCourtFileNumber,
            },
          ]
        )
      ).values()
    ) as KeyValueInfo[];

    courtFileSearchStore.addFilesForViewing({
      searchCriteria: {},
      searchResults: [],
      files,
    });

    window.open(caseDetailUrl);
  };

  const getGroupDisplayName = (sortableValue: string) => {
    // Extract the court class name from the sortable key (format: "00-Criminal - Adult")
    return sortableValue.split('-').slice(1).join('-');
  };

  const openNotes = (appearance: CourtListAppearance) => {
    emit('open-notes', appearance);
  };

  const getNoteCount = (appearance: CourtListAppearance) =>
    props.notesByAppearanceId?.[getAppearanceKey(appearance)]?.length ?? 0;

  const isHighlighted = (appearanceId: string) =>
    props.highlightAppearanceId === appearanceId;

  const getRowProps = (row: { item: CourtListAppearance }) => ({
    class: isHighlighted(getAppearanceKey(row.item)) ? 'note-related-row' : '',
  });

  const openCourtLocation = (item: CourtListAppearance) => {
    emit('open-location-info', {
      locationId: item.homeLocationId?.toString(),
      locationName: item.homeLocationNm,
    });
  };
</script>

<style scoped>
  :deep(.note-related-row > td) {
    background: rgba(var(--v-theme-warning), 0.18) !important;
    transition: background 0.15s ease-in-out;
  }

  :deep(.notes-outside-table .v-table__wrapper) {
    padding-right: 0.5rem;
  }

  :deep(.notes-outside-table thead tr > th:last-child) {
    width: 52px !important;
    min-width: 52px !important;
    max-width: 52px !important;
    padding: 0 !important;
    position: sticky;
    right: 0;
    z-index: 2;
    background: rgb(var(--v-theme-surface));
  }

  :deep(.notes-outside-table tbody tr > td:last-child) {
    width: 52px !important;
    min-width: 52px !important;
    max-width: 52px !important;
    padding: 0 !important;
    position: sticky;
    right: 0;
    z-index: 1;
    background: rgb(var(--v-theme-surface));
  }

  :deep(.notes-trigger-floating) {
    margin: 0 auto;
    display: flex;
  }

  :deep(tbody tr:hover .notes-trigger--hidden-empty) {
    opacity: 1;
  }

  :deep(tbody tr:focus-within .notes-trigger--hidden-empty) {
    opacity: 1;
  }

  :deep(.notes-trigger--hidden-empty) {
    opacity: 0;
    transition: opacity 0.15s ease-in-out;
  }
</style>
