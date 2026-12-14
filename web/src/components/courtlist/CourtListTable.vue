<template>
  <v-data-table-virtual
    v-model="selected"
    must-sort
    :sort-by="sortBy"
    :items="data"
    :headers
    :search="search"
    :group-by
    :return-object="true"
    :item-selectable="canOpenCase"
    show-expand
    show-select
    items-per-page="100"
    class="pb-5"
  >
    <template
      v-slot:[`item.data-table-expand`]="{
        internalItem,
        item,
        isExpanded,
        toggleExpand,
      }"
    >
      <v-icon
        v-if="canOpenCase(item)"
        color="primary"
        :icon="isExpanded(internalItem) ? mdiChevronUp : mdiChevronDown"
        @click="toggleExpand(internalItem)"
      />
    </template>
    <template v-slot:[`expanded-row`]="{ columns, item }">
      <tr v-if="canOpenCase(item)" class="expanded">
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
      <a
        v-if="canOpenCase(item)"
        href="#"
        @click.prevent="viewCaseDetails([item])"
      >
        {{ value }}
      </a>
      <span v-else>{{ value }}</span>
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
      <TooltipIcon
        v-if="item.scheduleNoteTxt"
        location="start"
        :text="item.scheduleNoteTxt"
        :icon="mdiNotebookOutline"
      />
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
  import { BinderRequest } from '@/types/DocumentBundleRequest';
  import { isProhibitedCourtLevel } from '@/utils/courtFileAccess';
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
    mdiNotebookOutline,
    mdiTrashCanOutline,
  } from '@mdi/js';
  import { computed, ref, watchEffect } from 'vue';

  const emit = defineEmits<{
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
    allAppearances?: CourtListAppearance[];
    search: string;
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

  const canOpenCase = (item: CourtListAppearance) =>
    !isProhibitedCourtLevel(item.courtLevelCd);
  const getAllowedAppearances = (appearances: CourtListAppearance[]) => {
    const allAppearances = props.allAppearances ?? props.data;
    return appearances.filter((item) => {
      if (!canOpenCase(item)) return false;

      const pcssMatches = item.pcssAppearanceId
        ? allAppearances.filter(
            (appearance) =>
              appearance.courtDivisionCd === item.courtDivisionCd &&
              appearance.pcssAppearanceId === item.pcssAppearanceId
          )
        : [];
      if (pcssMatches.length) return pcssMatches.some(canOpenCase);

      const isCriminal = item.courtDivisionCd === DivisionEnum.R;
      const fileId = isCriminal ? item.justinNo : item.physicalFileId;
      if (
        !item.appearanceId?.trim() ||
        !fileId?.trim() ||
        (isCriminal && !item.profPartId?.trim())
      ) {
        return true;
      }

      const matches = allAppearances.filter(
        (appearance) =>
          appearance.courtDivisionCd === item.courtDivisionCd &&
          (!item.pcssAppearanceId || !appearance.pcssAppearanceId) &&
          appearance.appearanceId === item.appearanceId &&
          (isCriminal
            ? appearance.justinNo === fileId &&
              appearance.profPartId === item.profPartId
            : appearance.physicalFileId === fileId)
      );

      // Conflicting classifications on a shared case-system identifier are inconclusive.
      return matches.length === 0 || matches.some(canOpenCase);
    });
  };

  watchEffect(() => {
    const current = getAllowedAppearances(selected.value);
    if (current.length !== selected.value.length) {
      selected.value = current;
    }
  });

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
    { title: 'NOTES', key: 'actions', width: '5%', sortable: false },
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
    const allowed = getAllowedAppearances(appearances);
    if (allowed.length === 0) {
      return;
    }

    shared.openCourtListCriminalBundle(allowed, categories);
  };

  const handleViewJudicialBinders = (binders: BinderRequest[]) => {
    if (binders.length === 0) {
      return;
    }

    shared.openJudicialBinderDocuments(binders);
  };

  const viewCaseDetails = (selectedItems: CourtListAppearance[]) => {
    const allowed = getAllowedAppearances(selectedItems);
    if (allowed.length === 0) {
      return;
    }

    const { justinNo, physicalFileId, courtDivisionCd } = allowed[0];

    // User can only view case details of the same class which means the same division as well.
    const isCriminal = courtDivisionCd === DivisionEnum.R;

    // Prepare the first case detail info
    const number = isCriminal ? justinNo : physicalFileId;
    const caseDetailUrl = `/${isCriminal ? 'criminal-file' : 'civil-file'}/${number}`;

    // Make a list of unique key (justinNo or physicalFileId) - value (file number) pairs
    const files = Array.from(
      new Map(
        allowed.map(({ justinNo, physicalFileId, aslCourtFileNumber }) => [
          isCriminal ? justinNo : physicalFileId,
          {
            key: isCriminal ? justinNo : physicalFileId,
            value: aslCourtFileNumber,
          },
        ])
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

  const openCourtLocation = (item: CourtListAppearance) => {
    emit('open-location-info', {
      locationId: item.homeLocationId?.toString(),
      locationName: item.homeLocationNm,
    });
  };
</script>
