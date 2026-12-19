<template>
  <div class="main-container" style="overflow: hidden">
    <v-row>
      <v-col>
        <court-files-selector
          v-model="fileNumber"
          :files="selectedFiles"
          :courtClass="details?.courtClassCd"
        />
      </v-col>
    </v-row>
    <v-container>
      <v-skeleton-loader
        class="my-0"
        type="table"
        :loading="loading"
      >
        <v-card
          v-if="errorMessage && !details"
          style="min-height: 40px"
          role="alert"
        >
          <span>{{ errorMessage }}</span>
        </v-card>
        <v-row v-else-if="details">
          <v-col cols="3" style="overflow-y: auto">
            <CivilSidePanel
              v-if="isDataReady && details"
              :details="details"
              :adjudicatorRestrictions="adjudicatorRestrictions"
            />
          </v-col>
          <v-col>
            <CaseHeader
              :details="details"
              :activityClassCd="details.activityClassCd"
              :courtClassCd="details.courtClassCd"
              :fileId="fileId"
              :transcripts="transcripts"
            />
          </v-col>
        </v-row>
      </v-skeleton-loader>
    </v-container>

    <v-dialog v-model="showSealedWarning">
      <v-card class="pa-3">
        <v-card-text class="pa-3">
          <p class="m-0" v-if="isSealed">
            This file has been sealed. Only authorized users are permitted
            access to sealed files.
          </p>
          <p class="m-0" v-else-if="docIsSealed">
            This File contains one or more Sealed Documents.
          </p>
        </v-card-text>
        <v-card-actions class="justify-end">
          <v-btn-tertiary text="Continue" @click="showSealedWarning = false" />
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script lang="ts">
  import CaseHeader from '@/components/case-details/common/CaseHeader.vue';
  import CourtFilesSelector from '@/components/case-details/common/CourtFilesSelector.vue';
  import CivilSidePanel from '@/components/civil/CivilSidePanel.vue';
  import { beautifyDate } from '@/filters';
  import { DarsService, TranscriptDocument } from '@/services/DarsService';
  import { HttpService } from '@/services/HttpService';
  import {
    useCivilFileStore,
    useCommonStore,
    useCourtFileSearchStore,
  } from '@/stores';
  import { CustomAPIError } from '@/types/ApiResponse';
  import {
    csrRequestsInfoType,
    documentsInfoType,
    partiesInfoType,
    referenceDocumentsInfoType,
    summaryDocumentsInfoType,
  } from '@/types/civil';
  import {
    civilDocumentType,
    civilFileDetailsType,
    civilHearingRestrictionType,
    civilReferenceDocumentJsonType,
    partyType,
  } from '@/types/civil/jsonTypes';
  import {
    AdjudicatorRestrictionsInfoType,
    ArchiveInfoType,
    DocumentRequestsInfoType,
  } from '@/types/common';
  import { CourtDocumentType, DocumentData } from '@/types/shared';
  import { syncSelectedFilesForCurrentCase } from '@/utils/courtFileSelection';
  import { getSingleValue } from '@/utils/utils';
  import { isAxiosError } from 'axios';
  import base64url from 'base64url';
  import _ from 'underscore';
  import {
    computed,
    defineComponent,
    inject,
    onMounted,
    ref,
    watch,
  } from 'vue';
  import { useRoute } from 'vue-router';
  import shared from '../shared';

  const fileLoadErrorMessage =
    'Unable to load the civil file details. Please try again.';

  export default defineComponent({
    components: {
      CourtFilesSelector,
      CivilSidePanel,
      CaseHeader,
    },
    setup() {
      const civilFileStore = useCivilFileStore();
      const commonStore = useCommonStore();
      const courtFileSearchStore = useCourtFileSearchStore();
      const httpService = inject<HttpService>('httpService');
      const darsService = inject<DarsService>('darsService');

      if (!httpService || !darsService) {
        throw new Error('Service is undefined.');
      }

      const route = useRoute();

      let leftPartiesInfo: partiesInfoType[] = [];
      let rightPartiesInfo: partiesInfoType[] = [];
      const adjudicatorRestrictionsInfo = ref<
        AdjudicatorRestrictionsInfoType[]
      >([]);
      const documentsInfo = ref<documentsInfoType[]>([]);
      const providedDocumentsInfo = ref<referenceDocumentsInfoType[]>([]);
      const summaryDocumentsInfo = ref<summaryDocumentsInfoType[]>([]);
      const details = ref<civilFileDetailsType>();

      const isDataReady = ref(false);
      const downloadCompleted = ref(true);
      const isSealed = ref(false);
      const docIsSealed = ref(false);
      const showSealedWarning = ref(false);
      const errorMessage = ref('');
      const loading = ref(true);
      const fileNumber = ref('');
      const fileId = ref('');
      const transcripts = ref<TranscriptDocument[]>([]);
      const selectedFiles = computed(() => courtFileSearchStore.selectedFiles);

      const partiesJson = ref<partyType[]>([]);
      const adjudicatorRestrictionsJson = ref<civilHearingRestrictionType[]>(
        []
      );
      let documentsDetailsJson: civilDocumentType[] = [];
      let providedDocumentsDetailsJson: civilReferenceDocumentJsonType[] = [];
      const categories = ref<string[]>([]);
      const providedDocumentCategories = ref<string[]>([]);
      const sidePanelTitles = ref([
        'Case Details',
        'Future Appearances',
        'Past Appearances',
        'All Documents',
        'Documents',
        'Provided Documents',
      ]);

      watch(fileNumber, () => {
        return reloadCaseDetails();
      });

      onMounted(() => {
        const routeFileNumber = getSingleValue(route.params.fileNumber);
        civilFileStore.civilFileInformation.fileNumber = routeFileNumber;
        civilFileStore.updateCivilFile(civilFileStore.civilFileInformation);
        navigateToSection(route.params.section);
        fileNumber.value = routeFileNumber;
      });

      const navigateToSection = (section) => {
        if (section) {
          const sections = civilFileStore.showSections;
          for (const item of sidePanelTitles.value) {
            if (item == section) sections[item] = true;
            else sections[item] = false;
          }
          civilFileStore.updateShowSections(sections);
        }
      };

      const getFileDetails = () => {
        const requestedFileNumber =
          civilFileStore.civilFileInformation.fileNumber;

        return httpService
          .get<civilFileDetailsType | null>(
            'api/files/civil/' + requestedFileNumber
          )
          .then(
            (data) => {
              if (!data) {
                if (requestedFileNumber === fileNumber.value) {
                  errorMessage.value = fileLoadErrorMessage;
                }
                return;
              }

              civilFileStore.civilFileInformation.detailsData = data;
              partiesJson.value = data.party;
              adjudicatorRestrictionsJson.value = data.hearingRestriction;
              documentsDetailsJson = data.document.map((doc) => ({
                ...doc,
                orderMadeDt: doc.DateGranted || doc.orderMadeDt,
              }));
              providedDocumentsDetailsJson = [...data.referenceDocument];
              isSealed.value = data.sealedYN === 'Y';

              ExtractCaseInfo();

              // Load transcripts from DARS API
              loadTranscripts(data.physicalFileId);

              isDataReady.value =
                adjudicatorRestrictionsInfo.value.length > 0 ||
                leftPartiesInfo.length > 0 ||
                rightPartiesInfo.length > 0 ||
                documentsInfo.value.length > 0 ||
                summaryDocumentsInfo.value.length > 0;
              const fileInfo = civilFileStore.civilFileInformation;
              fileInfo.leftPartiesInfo = leftPartiesInfo;
              fileInfo.rightPartiesInfo = rightPartiesInfo;
              fileInfo.isSealed = isSealed.value;
              fileInfo.adjudicatorRestrictionsInfo =
                adjudicatorRestrictionsInfo.value;
              fileInfo.documentsInfo = documentsInfo.value;
              fileInfo.summaryDocumentsInfo = summaryDocumentsInfo.value;
              fileInfo.referenceDocumentInfo = providedDocumentsInfo.value;
              fileInfo.categories = categories.value;
              fileInfo.providedDocumentCategories =
                providedDocumentCategories.value;
              if (isDataReady.value) {
                civilFileStore.updateCivilFile(fileInfo);
              }
              showSealedWarning.value = isSealed.value || docIsSealed.value;
              details.value = {
                ...data,
                document: documentsDetailsJson,
              };
              fileId.value = data.physicalFileId;
              syncSelectedFilesForCurrentCase(
                courtFileSearchStore,
                fileInfo.fileNumber,
                data.fileNumberTxt
              );
            },
            (error: unknown) => {
              if (requestedFileNumber !== fileNumber.value) return;
              const status =
                error instanceof CustomAPIError &&
                isAxiosError(error.originalError)
                  ? error.originalError.response?.status
                  : undefined;
              errorMessage.value =
                status === 403
                  ? 'You are not authorized to access this page.'
                  : fileLoadErrorMessage;
            }
          )
          .finally(() => {
            loading.value = false;
          });
      };

      const downloadAllDocuments = () => {
        const fileName = shared.generateFileName(CourtDocumentType.CivilZip, {
          location:
            civilFileStore.civilFileInformation.detailsData
              .homeLocationAgencyName,
          courtLevel:
            civilFileStore.civilFileInformation.detailsData.courtLevelCd,
          fileNumberText:
            civilFileStore.civilFileInformation.detailsData.fileNumberTxt,
        });

        const documentsToDownload = {
          zipName: fileName,
          csrRequests: [],
          documentRequests: [],
          ropRequests: [],
          vcCivilFileId: civilFileStore.civilFileInformation.fileNumber,
        } as ArchiveInfoType;
        for (const doc of providedDocumentsInfo.value) {
          if (doc.isEnabled) {
            const id = doc.objectGuid;
            const documentRequest = {} as DocumentRequestsInfoType;
            documentRequest.isCriminal = false;
            const documentData: DocumentData = {
              appearanceDate: beautifyDate(doc.appearanceDate),
              courtLevel:
                civilFileStore.civilFileInformation.detailsData.courtLevelCd,
              documentDescription: doc.descriptionText,
              documentId: id,
              fileId: civilFileStore.civilFileInformation.fileNumber,
              fileNumberText:
                civilFileStore.civilFileInformation.detailsData.fileNumberTxt,
              location:
                civilFileStore.civilFileInformation.detailsData
                  .homeLocationAgencyName,
              partyName: doc.partyName.toString(),
            };
            documentRequest.pdfFileName = shared.generateFileName(
              CourtDocumentType.ProvidedCivil,
              documentData
            );
            documentRequest.base64UrlEncodedDocumentId = base64url(id);
            documentRequest.fileId =
              civilFileStore.civilFileInformation.fileNumber;
            documentsToDownload.documentRequests.push(documentRequest);
          }
        }

        for (const doc of documentsInfo.value) {
          if (doc.isEnabled) {
            const id = doc.documentId;
            const documentRequest = {} as DocumentRequestsInfoType;
            documentRequest.isCriminal = false;
            const documentData: DocumentData = {
              courtLevel:
                civilFileStore.civilFileInformation.detailsData.courtLevelCd,
              dateFiled: beautifyDate(doc.dateFiled),
              documentDescription: doc.documentType,
              documentId: id,
              fileId: civilFileStore.civilFileInformation.fileNumber,
              fileNumberText:
                civilFileStore.civilFileInformation.detailsData.fileNumberTxt,
              location:
                civilFileStore.civilFileInformation.detailsData
                  .homeLocationAgencyName,
            };
            documentRequest.pdfFileName = shared.generateFileName(
              CourtDocumentType.Civil,
              documentData
            );
            documentRequest.base64UrlEncodedDocumentId = base64url(id);
            documentRequest.fileId =
              civilFileStore.civilFileInformation.fileNumber;
            documentsToDownload.documentRequests.push(documentRequest);
          }
        }

        for (const doc of summaryDocumentsInfo.value) {
          if (doc.isEnabled) {
            const id = doc['Appearance ID'];
            const csrRequest = {} as csrRequestsInfoType;
            csrRequest.appearanceId = id;
            const documentData: DocumentData = {
              appearanceDate: beautifyDate(doc.appearanceDate),
              appearanceId: id,
              courtLevel:
                civilFileStore.civilFileInformation.detailsData.courtLevelCd,
              documentDescription: doc.documentType,
              fileNumberText:
                civilFileStore.civilFileInformation.detailsData.fileNumberTxt,
              fileId: civilFileStore.civilFileInformation.fileNumber,
              location:
                civilFileStore.civilFileInformation.detailsData
                  .homeLocationAgencyName,
            };
            csrRequest.pdfFileName = shared.generateFileName(
              CourtDocumentType.CSR,
              documentData
            );
            documentsToDownload.csrRequests.push(csrRequest);
          }
        }

        if (
          documentsToDownload.csrRequests.length > 0 ||
          documentsToDownload.documentRequests.length > 0
        ) {
          downloadCompleted.value = false;
          httpService
            .post<Blob>(
              'api/files/archive',
              documentsToDownload,
              {
                'Content-Type': 'application/json',
              },
              'blob'
            )
            .then(
              (data) => {
                const blob = data;
                const link = document.createElement('a');
                link.href = URL.createObjectURL(blob);
                document.body.appendChild(link);
                link.download = documentsToDownload.zipName;
                link.click();
                setTimeout(() => URL.revokeObjectURL(link.href), 1000);
                downloadCompleted.value = true;
              },
              (err) => {
                // $bvToast.toast(`Error - ${err.url} - ${err.status} - ${err.statusText}`, {
                //   title: "An error has occured.",
                //   variant: "danger",
                //   autoHideDelay: 10000,
                // });
                console.log(err);
                downloadCompleted.value = true;
              }
            );
        }
      };

      const selectedSideBar = computed(() => {
        for (const title of sidePanelTitles.value) {
          if (civilFileStore.showSections[title] == true) return title;
        }
        return '';
      });

      const showCaseDetails = computed(() => {
        return civilFileStore.showSections['Case Details'] && isDataReady.value;
      });

      const showFutureAppearances = computed(() => {
        return (
          (civilFileStore.showSections['Case Details'] ||
            civilFileStore.showSections['Future Appearances']) &&
          isDataReady.value
        );
      });

      const showPastAppearances = computed(() => {
        return (
          (civilFileStore.showSections['Case Details'] ||
            civilFileStore.showSections['Past Appearances']) &&
          isDataReady.value
        );
      });

      const showProvidedDocuments = computed(() => {
        return (
          (civilFileStore.showSections['Case Details'] ||
            civilFileStore.showSections['Provided Documents']) &&
          isDataReady.value
        );
      });

      const showDocuments = computed(() => {
        return (
          (civilFileStore.showSections['Case Details'] ||
            civilFileStore.showSections['Documents']) &&
          isDataReady.value
        );
      });

      const showAllDocuments = computed(() => {
        return (
          (civilFileStore.showSections['Case Details'] ||
            civilFileStore.showSections['All Documents']) &&
          isDataReady.value
        );
      });

      const ExtractCaseInfo = () => {
        let partyIndex = 0;
        for (const jParty of partiesJson.value) {
          const partyInfo = {} as partiesInfoType;
          partyInfo.partyId = jParty.partyId;
          partyInfo.role = jParty.roleTypeDescription;
          if (jParty.counsel.length > 0) {
            partyInfo.counsel = [];
            for (const couns of jParty.counsel) {
              partyInfo.counsel.push(couns.counselFullName);
            }
          } else {
            partyInfo.counsel = [];
          }
          partyInfo.leftRight = jParty.leftRightCd;
          partyInfo.firstName = jParty.givenNm ? jParty.givenNm : '';
          partyInfo.lastName = jParty.lastNm ? jParty.lastNm : jParty.orgNm;
          commonStore.updateDisplayName({
            lastName: partyInfo.lastName,
            givenName: partyInfo.firstName,
          });
          partyInfo.name = commonStore.displayName;
          partyInfo.id = jParty.partyId;
          partyInfo.index = partyIndex;
          partyIndex = partyIndex + 1;
          if (partyInfo.leftRight == 'R') {
            rightPartiesInfo.push(partyInfo);
          } else {
            leftPartiesInfo.push(partyInfo);
          }
        }
        leftPartiesInfo = [...SortParties(leftPartiesInfo)];
        rightPartiesInfo = [...SortParties(rightPartiesInfo)];

        for (const jRestriction of adjudicatorRestrictionsJson.value) {
          const restrictionInfo = {} as AdjudicatorRestrictionsInfoType;
          restrictionInfo.adjRestriction = jRestriction.adjInitialsTxt
            ? jRestriction.hearingRestrictionTypeDsc +
              ': ' +
              jRestriction.adjInitialsTxt
            : jRestriction.hearingRestrictionTypeDsc;
          restrictionInfo.adjudicator = jRestriction.adjInitialsTxt
            ? jRestriction.adjInitialsTxt + ' - ' + jRestriction.adjFullNm
            : jRestriction.adjFullNm;
          restrictionInfo.fullName = jRestriction.adjFullNm;
          restrictionInfo.status = jRestriction.hearingRestrictionTypeDsc + ' ';
          restrictionInfo.appliesTo = jRestriction.applyToNm
            ? jRestriction.applyToNm
            : 'All Documents';

          adjudicatorRestrictionsInfo.value.push(restrictionInfo);
        }

        for (const docIndex in documentsDetailsJson) {
          const jDoc = documentsDetailsJson[docIndex];
          if (jDoc.documentTypeCd != 'CSR') {
            const docInfo = {} as documentsInfoType;
            docInfo.index = docIndex;
            docInfo.seq = jDoc.fileSeqNo;
            docInfo.documentType = jDoc.documentTypeDescription;
            docInfo.concluded = jDoc.concludedYn;
            if (
              categories.value.indexOf('CONCLUDED') < 0 &&
              docInfo.concluded?.toUpperCase() == 'Y'
            )
              categories.value.push('CONCLUDED');
            docInfo.nextAppearanceDate = jDoc.nextAppearanceDt
              ? beautifyDate(jDoc.nextAppearanceDt)
              : '';
            if (
              docInfo.nextAppearanceDate.length > 0 &&
              categories.value.indexOf('SCHEDULED') < 0
            )
              categories.value.push('SCHEDULED');

            docInfo.category = jDoc.category ? jDoc.category : '';
            if (
              categories.value.indexOf(docInfo.category) < 0 &&
              docInfo.category.length > 0
            )
              categories.value.push(docInfo.category);

            docInfo.swornBy = jDoc.swornByNm ? jDoc.swornByNm : '';
            docInfo.affNo = jDoc.affidavitNo ? jDoc.affidavitNo : '';

            docInfo.act = [];
            if (jDoc.documentSupport && jDoc.documentSupport.length > 0) {
              for (const act of jDoc.documentSupport) {
                docInfo.act.push({ code: act.actCd, description: act.actDsc });
              }
            }

            docIsSealed.value = jDoc.sealedYN === 'Y';
            docInfo.sealed = jDoc.sealedYN === 'Y';
            docInfo.documentId = jDoc.civilDocumentId;
            docInfo.pdfAvail = jDoc.imageId ? true : false;
            if (docInfo.documentType?.toUpperCase() == 'ORDER') {
              docInfo.dateFiled = jDoc.DateGranted
                ? jDoc.DateGranted.split(' ')[0]
                : '';
            } else {
              docInfo.dateFiled = jDoc.filedDt
                ? jDoc.filedDt.split(' ')[0]
                : '';
            }
            docInfo.issues = [];
            if (jDoc.issue && jDoc.issue.length > 0) {
              for (const issue of jDoc.issue) {
                docInfo.issues.push(issue.issueDsc);
              }
            }
            docInfo.comment = jDoc.commentTxt ? jDoc.commentTxt : '';
            docInfo.filedByName = [];
            if (jDoc.filedBy && jDoc.filedBy[0] && jDoc.filedBy.length > 0) {
              for (const filed of jDoc.filedBy) {
                if (filed.roleTypeCode) {
                  docInfo.filedByName.push(
                    filed.filedByName + ' (' + filed.roleTypeCode + ')'
                  );
                } else {
                  docInfo.filedByName.push(filed.filedByName);
                }
              }
            }
            docInfo.orderMadeDate = jDoc.DateGranted
              ? beautifyDate(jDoc.DateGranted)
              : '';
            docInfo.isChecked = false;
            docInfo.isEnabled = docInfo.pdfAvail;

            documentsInfo.value.push(docInfo);
          } else {
            const docInfo = {} as summaryDocumentsInfoType;
            docInfo.index = docIndex;
            docInfo.documentType = 'CourtSummary';
            docInfo.appearanceDate = jDoc.lastAppearanceDt.split(' ')[0];
            docInfo.appearanceId = jDoc.imageId;
            docInfo.pdfAvail = jDoc.imageId ? true : false;
            docInfo.isChecked = false;
            docInfo.isEnabled = docInfo.pdfAvail;
            summaryDocumentsInfo.value.push(docInfo);
          }
        }
        civilFileStore.updateHasNonParty(false);
        for (const providedDocIndex in providedDocumentsDetailsJson) {
          const jDoc = providedDocumentsDetailsJson[providedDocIndex];
          const providedDocInfo = {} as referenceDocumentsInfoType;
          providedDocInfo.appearanceId = jDoc.AppearanceId;

          providedDocInfo.partyId = [];
          providedDocInfo.partyName = [];
          providedDocInfo.nonPartyName = [];
          for (const refDocInterestIndex in jDoc.ReferenceDocumentInterest) {
            const refDocInterest =
              jDoc.ReferenceDocumentInterest[refDocInterestIndex];
            if (refDocInterest.PartyId)
              providedDocInfo.partyId.push(refDocInterest.PartyId);
            if (refDocInterest.PartyName)
              providedDocInfo.partyName.push(refDocInterest.PartyName);
            if (refDocInterest.NonPartyName)
              providedDocInfo.nonPartyName.push(refDocInterest.NonPartyName);
          }
          if (providedDocInfo.nonPartyName.length > 0) {
            civilFileStore.updateHasNonParty(true);
          }
          providedDocInfo.appearanceDate = jDoc.AppearanceDate;
          providedDocInfo.descriptionText = jDoc.DescriptionText;
          // providedDocInfo.enterDtm = jDoc.EnterDtm;
          providedDocInfo.referenceDocumentTypeDsc =
            jDoc.ReferenceDocumentTypeDsc;
          providedDocInfo.objectGuid = jDoc.ObjectGuid;
          providedDocInfo.isChecked = false;
          providedDocInfo.isEnabled = jDoc.ObjectGuid ? true : false;
          if (
            providedDocumentCategories.value.indexOf(
              providedDocInfo.referenceDocumentTypeDsc
            ) < 0 &&
            providedDocInfo.referenceDocumentTypeDsc.length > 0
          ) {
            providedDocumentCategories.value.push(
              providedDocInfo.referenceDocumentTypeDsc
            );
          }
          providedDocumentsInfo.value.push(providedDocInfo);
        }
      };

      const loadTranscripts = async (physicalFileId: string) => {
        try {
          const transcriptsData =
            await darsService.getTranscripts(physicalFileId);
          if (!details.value) return;
          transcripts.value = transcriptsData;

          for (const transcript of transcriptsData) {
            const docInfo = {} as documentsInfoType;

            docInfo.documentId = transcript.id.toString();

            docInfo.documentType = `Transcript - ${transcript.description}`;

            docInfo.category = 'Transcript';
            if (!categories.value.includes('Transcript')) {
              categories.value.push('Transcript');
            }

            // Date filed is appearance date from first appearance
            if (transcript.appearances && transcript.appearances.length > 0) {
              const firstAppearance = transcript.appearances[0];
              docInfo.dateFiled = firstAppearance.appearanceDt
                ? firstAppearance.appearanceDt.split('T')[0]
                : '';
            } else {
              docInfo.dateFiled = '';
            }

            docInfo.seq = '';
            docInfo.filedByName = [];
            docInfo.issues = [];
            docInfo.act = [];
            docInfo.swornBy = '';
            docInfo.affNo = '';
            docInfo.comment = '';
            docInfo.concluded = '';
            docInfo.nextAppearanceDate =
              transcript.appearances.sort(
                (a, b) =>
                  new Date(a.appearanceDt).getTime() -
                  new Date(b.appearanceDt).getTime()
              )[0]?.appearanceDt || '';
            docInfo.orderMadeDate = '';
            docInfo.pdfAvail = true;
            docInfo.isChecked = false;
            docInfo.isEnabled = true;
            docInfo.sealed = false;

            docInfo.transcriptOrderId = transcript.orderId.toString();
            docInfo.documentId = transcript.id.toString();

            documentsInfo.value.push(docInfo);

            const civilDoc: civilDocumentType = {
              civilDocumentId: transcript.id.toString(),
              documentTypeDescription: `Transcript - ${transcript.description}`,
              documentTypeCd: 'TRANSCRIPT',
              category: 'Transcript',
              filedDt: docInfo.dateFiled,
              imageId: transcript.id.toString(),
              sealedYN: 'N',
              fileSeqNo: '',
              concludedYn: '',
              nextAppearanceDt: '',
              swornByNm: '',
              affidavitNo: '',
              filedByName: '',
              commentTxt: '',
              lastAppearanceId: '',
              lastAppearanceDt: '',
              lastAppearanceTm: '',
              DateGranted: '',
              documentSupport: [],
              issue: [],
              filedBy: [],
              appearance: [],
              additionalProperties: {},
              additionalProp1: {},
              additionalProp2: {},
              additionalProp3: {},
              ...({
                transcriptOrderId: transcript.orderId,
                documentId: transcript.id,
              } as any),
            };

            details.value.document.push(civilDoc);
          }
        } catch (error: any) {
          // Log warning for 404 errors (no transcripts found) but don't display error to user
          if (error?.status === 404 || error?.response?.status === 404) {
            console.warn(`No transcripts found for file ${physicalFileId}`);
          } else {
            console.error('Error loading transcripts:', error);
          }
        }
      };

      const SortParties = (partiesList) => {
        return _.sortBy(partiesList, (party: partiesInfoType) => {
          return party.lastName ? party.lastName.toUpperCase() : '';
        });
      };

      // const navigateToLandingPage = () => {
      //   router.push({ name: 'Home' });
      // };

      const reloadCaseDetails = () => {
        // Reset the properties to load new case details.
        civilFileStore.civilFileInformation.fileNumber = fileNumber.value;
        loading.value = true;
        errorMessage.value = '';
        details.value = undefined;
        transcripts.value = [];
        isDataReady.value = false;
        partiesJson.value.length = 0;
        adjudicatorRestrictionsJson.value.length = 0;
        documentsDetailsJson.length = 0;
        providedDocumentsDetailsJson.length = 0;
        categories.value.length = 0;
        providedDocumentCategories.value.length = 0;
        leftPartiesInfo.length = 0;
        rightPartiesInfo.length = 0;
        adjudicatorRestrictionsInfo.value.length = 0;
        documentsInfo.value.length = 0;
        providedDocumentsInfo.value.length = 0;
        summaryDocumentsInfo.value.length = 0;
        showSealedWarning.value = false;
        isSealed.value = false;
        docIsSealed.value = false;

        return getFileDetails();
      };

      return {
        isDataReady,
        errorMessage,
        selectedFiles,
        reloadCaseDetails,
        showAllDocuments,
        selectedSideBar,
        civilFileStore,
        downloadCompleted,
        enableArchive: commonStore.enableArchive,
        downloadAllDocuments,
        showCaseDetails,
        showDocuments,
        showProvidedDocuments,
        showPastAppearances,
        showFutureAppearances,
        showSealedWarning,
        isSealed,
        docIsSealed,
        fileNumber,
        fileId,
        loading,
        details,
        adjudicatorRestrictions: adjudicatorRestrictionsInfo.value,
        transcripts,
      };
    },
  });
</script>

<style scoped>
  .card {
    border: white;
  }

  body {
    overflow-x: hidden;
  }

  .v-dialog {
    max-width: 500px;
  }

  .v-dialog .v-card {
    border-radius: 1rem;
  }
</style>
