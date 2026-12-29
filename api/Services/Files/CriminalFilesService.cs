using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using LazyCache;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json.Serialization;
using Scv.Api.Documents;
using Scv.Api.Models.Criminal.AppearanceDetail;
using Scv.Core.ContractResolver;
using Scv.Core.Helpers;
using Scv.Core.Helpers.Extensions;
using Scv.Db.Models;
using Scv.Models.Criminal.AppearanceDetail;
using Scv.Models.Criminal.Appearances;
using Scv.Models.Criminal.Detail;
using Scv.Models.Search;
using CounselNameDescriptor = PCSSCommon.Models.CounselNameDescriptor;
using CriminalAppearanceDetail = Scv.Models.Criminal.AppearanceDetail.CriminalAppearanceDetail;
using CriminalAppearanceMethod = Scv.Models.Criminal.AppearanceDetail.CriminalAppearanceMethod;
using CriminalParticipant = Scv.Models.Criminal.Detail.CriminalParticipant;
using CriminalWitness = Scv.Models.Criminal.Detail.CriminalWitness;
using PCSSFileDetailServices = PCSSCommon.Clients.FileDetailServices;

namespace Scv.Api.Services.Files
{
    public class CriminalFilesService
    {
        #region Variables

        private readonly IAppCache _cache;
        private readonly FileServicesClient _filesClient;
        private readonly IMapper _mapper;
        private readonly LookupService _lookupService;
        private readonly LocationService _locationService;
        private readonly string _applicationCode;
        private readonly string _requestAgencyIdentifierId;
        private readonly string _requestPartId;
        private readonly ClaimsPrincipal _currentUser;
        private readonly IDocumentConverter _documentConverter;
        private readonly PCSSFileDetailServices.FileDetailClient _pcssFileDetailClient;
        #endregion

        #region Constructor

        public CriminalFilesService(
            IConfiguration configuration,
            FileServicesClient filesClient,
            IMapper mapper,
            LookupService lookupService,
            LocationService locationService,
            IAppCache cache,
            ClaimsPrincipal user,
            IDocumentConverter documentConverter,
            PCSSFileDetailServices.FileDetailClient pcssFileDetailClient)
        {
            _filesClient = filesClient;
            _filesClient.JsonSerializerSettings.ContractResolver = new SafeContractResolver { NamingStrategy = new CamelCaseNamingStrategy() };
            _lookupService = lookupService;
            _locationService = locationService;
            _mapper = mapper;
            _applicationCode = configuration.GetNonEmptyValue("Request:ApplicationCd");
            _requestAgencyIdentifierId = user?.AgencyCode() ?? configuration.GetNonEmptyValue("Request:AgencyIdentifierId");
            _requestPartId = user?.ParticipantId() ?? configuration.GetNonEmptyValue("Request:PartId");
            _cache = cache;
            _currentUser = user;
            _documentConverter = documentConverter;
            _pcssFileDetailClient = pcssFileDetailClient;
        }

        #endregion Constructor

        #region Methods
        public async Task<FileSearchResponse> SearchAsync(FilesCriminalQuery fcq)
        {
            fcq.FilePermissions =
                "[\"A\", \"Y\", \"T\", \"F\", \"C\", \"M\", \"L\", \"R\", \"B\", \"D\", \"E\", \"G\", \"H\", \"N\", \"O\", \"P\", \"S\", \"V\"]"; // for now, use all types - TODO: determine proper list of types?

            // CourtLevel = "S"  Supreme court data, CourtLevel = "P" - Province.
            // Only Provincial files can be accessed in JASPER
            var response = await _filesClient.FilesCriminalGetAsync(_requestAgencyIdentifierId,
                _requestPartId, _applicationCode, fcq.SearchMode, fcq.FileHomeAgencyId, fcq.FileNumberTxt,
                fcq.FilePrefixTxt, fcq.FilePermissions, fcq.FileSuffixNo, fcq.MdocRefTypeCode, fcq.CourtClass,
                CourtLevelCd.P, fcq.NameSearchTypeCd, fcq.LastName, fcq.OrgName, fcq.GivenName,
                fcq.Birth?.ToString("yyyy-MM-dd"), fcq.SearchByCrownPartId, fcq.SearchByCrownActiveOnly,
                fcq.SearchByCrownFileDesignation, fcq.MdocJustinNoSet, fcq.PhysicalFileIdSet);

            // The upstream court level filter is not relied upon; prohibited rows are removed here.
            return CourtFileAccess.ExcludeProhibitedFiles(response);
        }

        public async Task<List<RedactedCriminalFileDetailResponse>> GetFilesByAgencyIdCodeAndFileNumberText(string location,
            string fileNumber, CourtLevelCd courtLevel = CourtLevelCd.S)
        {
            var fileDetails = new List<RedactedCriminalFileDetailResponse>();

            var fileNumberText = fileNumber.Contains('-') ? fileNumber.Split("-")[0] : fileNumber;
            var mdocSequenceNumber = fileNumber.Contains('-') ? fileNumber.Split("-")[1] : null;
            var fileSearchResponse = await SearchAsync(new FilesCriminalQuery
            {
                FileHomeAgencyId = location,
                FileNumberTxt = fileNumberText,
                SearchMode = SearchMode.FILENO,
                CourtLevel = courtLevel
            });

            var fileIdAndAppearanceDate = fileSearchResponse?.FileDetail?.Where(fd => mdocSequenceNumber == null || fd.MdocSeqNo == mdocSequenceNumber)
                .SelectToList(fd => new { fd.MdocJustinNo, fd.NextApprDt });

            if (fileIdAndAppearanceDate == null || fileIdAndAppearanceDate.Count == 0)
                return fileDetails;

            //Return the basic entry without doing a lookup.
            if (fileIdAndAppearanceDate.Count == 1)
                return [new RedactedCriminalFileDetailResponse { JustinNo = fileIdAndAppearanceDate.First().MdocJustinNo }];

            //It seems the fileSearch and the FileDetails/FileContent bring up two different participant lists
            //The fileSearch seems to include have extra participants.
            var fileDetailTasks = new List<Task<CriminalFileDetailResponse>>();
            foreach (var fileIdAndAppearance in fileIdAndAppearanceDate)
            {
                async Task<CriminalFileDetailResponse> FileDetails() =>
                    await _filesClient.FilesCriminalGetAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode,
                        fileIdAndAppearance.MdocJustinNo);
                fileDetailTasks.Add(_cache.GetOrAddAsync($"CriminalFileDetail-{fileIdAndAppearance.MdocJustinNo}-{_requestAgencyIdentifierId}", FileDetails));
            }

            var fileDetailResponses = await fileDetailTasks.WhenAll();
            fileDetails = fileDetailResponses
                .Where(fdr => fdr == null || CourtFileAccess.IsAllowed(CourtFileAccess.ToCourtLevel(fdr.CourtLevelCd)))
                .SelectToList(fdr => _mapper.Map<RedactedCriminalFileDetailResponse>(fdr));

            foreach (var fileDetail in fileDetails)
                fileDetail.NextApprDt = fileIdAndAppearanceDate.First(fa => fa.MdocJustinNo == fileDetail.JustinNo)
                    .NextApprDt;

            return fileDetails;
        }

        public async Task<RedactedCriminalFileDetailResponse> FileIdAsync(string fileId)
        {
            var (fileDetail, fileContent, appearances) = await GetFileDetailContentAndAppearancesAsync(fileId);

            //CriminalFileContent can return null when an invalid fileId is inserted.
            if (fileDetail == null || fileContent == null)
                return null;

            var detail = _mapper.Map<RedactedCriminalFileDetailResponse>(fileDetail);
            var (documents, criminalCourtLists, pcssCriminalFileDetail) = await GetDocumentsCourtListsAndPcssCaseDetailsAsync(fileDetail, fileContent, appearances);
            detail = await PopulateBaseDetail(detail);
            detail.Appearances = appearances;
            detail.Witness = await PopulateDetailWitnesses(detail);
            detail.Participant = await PopulateDetailParticipants(detail, documents, fileContent.AccusedFile, criminalCourtLists, pcssCriminalFileDetail);
            detail.HearingRestriction = await PopulateDetailHearingRestrictions(detail);
            detail.Crown = PopulateDetailCrown(detail);
            return detail;
        }

        public async Task<RedactedCriminalFileDetailResponse> FileOverviewAsync(string fileId)
        {
            var fileDetail = await GetFileDetailsAsync(fileId);

            if (fileDetail == null)
                return null;

            var detail = _mapper.Map<RedactedCriminalFileDetailResponse>(fileDetail);
            detail = await PopulateBaseDetail(detail);
            detail.Crown = PopulateDetailCrown(detail);
            detail.Witness = [];
            detail.HearingRestriction = [];
            detail.Appearances = null;
            detail.Participant ??= [];

            return detail;
        }

        public async Task<CriminalFileAppearances> FileAppearancesAsync(string fileId)
        {
            var fileDetail = await GetFileDetailsAsync(fileId);

            if (fileDetail == null)
                return null;

            return await GetFileAppearancesAsync(fileId);
        }

        public async Task<ICollection<CriminalParticipant>> FileParticipantsAsync(string fileId)
        {
            var (fileDetail, fileContent, appearances) = await GetFileDetailContentAndAppearancesAsync(fileId);

            if (fileDetail == null || fileContent == null)
                return null;

            var detail = _mapper.Map<RedactedCriminalFileDetailResponse>(fileDetail);
            var (documents, criminalCourtLists, pcssCriminalFileDetail) = await GetDocumentsCourtListsAndPcssCaseDetailsAsync(fileDetail, fileContent, appearances);
            detail.Participant = await PopulateDetailParticipants(detail, documents, fileContent.AccusedFile, criminalCourtLists, pcssCriminalFileDetail);

            return detail.Participant;
        }

        public async Task<ICollection<CriminalHearingRestriction>> FileHearingRestrictionsAsync(string fileId)
        {
            var fileDetail = await GetFileDetailsAsync(fileId);

            if (fileDetail == null)
                return null;

            var detail = _mapper.Map<RedactedCriminalFileDetailResponse>(fileDetail);
            return await PopulateDetailHearingRestrictions(detail);
        }

        public async Task<CriminalAppearanceDetail> AppearanceDetailAsync(string fileId, string appearanceId, string partId)
        {
            async Task<CriminalFileAppearances> Appearances() => await PopulateDetailsAppearancesAsync(fileId, FutureYN.Y, HistoryYN.Y);
            async Task<CriminalFileAppearanceCountResponse> AppearanceCounts() => await _filesClient.FilesCriminalAppearanceCountsAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, appearanceId);
            async Task<CriminalFileAppearanceApprMethodResponse> AppearanceMethods() => await _filesClient.FilesCriminalAppearanceAppearancemethodsAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, appearanceId);

            var appearancesTask = _cache.GetOrAddAsync($"CriminalAppearancesFull-{fileId}-{_requestAgencyIdentifierId}", Appearances);
            var fileDetailTask = GetFileDetailsAsync(fileId);
            var appearanceCountTask = _cache.GetOrAddAsync($"CriminalAppearanceCounts-{fileId}-{appearanceId}-{_requestAgencyIdentifierId}", AppearanceCounts);
            var appearanceMethodsTask = _cache.GetOrAddAsync($"CriminalAppearanceMethods-{fileId}-{appearanceId}-{_requestAgencyIdentifierId}", AppearanceMethods);

            // Wait for critical data needed for validation
            var retrieval = Task.WhenAll(appearancesTask, fileDetailTask);
            try
            {
                await retrieval;
            }
            catch
            {
                CourtFileAccess.RethrowDenial(retrieval.Exception);
                throw;
            }

            var appearances = appearancesTask.Result;
            var fileDetail = fileDetailTask.Result;
            var detail = _mapper.Map<RedactedCriminalFileDetailResponse>(fileDetail);
            var targetAppearance = appearances?.ApprDetail?.FirstOrDefault(app => app.AppearanceId == appearanceId && app.PartId == partId);

            if (targetAppearance == null)
                return null;

            var agencyIdTask = _locationService.GetLocationAgencyIdentifier(fileDetail.HomeLocationAgenId);

            // Create court list task that starts as soon as agency ID is available
            var courtListTask = agencyIdTask.ContinueWith(async agencyTask =>
            {
                var agencyId = await agencyTask;
                if (agencyId == null) return null;

                async Task<CourtList> CourtList() => await _filesClient.FilesCourtlistAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, agencyId, targetAppearance.CourtRoomCd, targetAppearance.AppearanceDt, "CR", detail.FileNumberTxt);
                return await _cache.GetOrAddAsync($"CriminalCourtList-{agencyId}-{targetAppearance.CourtRoomCd}-{targetAppearance.AppearanceDt}-{fileDetail.FileNumberTxt}-{_requestAgencyIdentifierId}", CourtList);
            }, TaskContinuationOptions.OnlyOnRanToCompletion).Unwrap();

            // Wait for all tasks including the chained court list task
            await Task.WhenAll(appearanceCountTask, appearanceMethodsTask, courtListTask, agencyIdTask);
            var appearanceCount = appearanceCountTask.Result;
            var appearanceMethods = appearanceMethodsTask.Result;
            var courtList = courtListTask.Result;
            var agencyId = agencyIdTask.Result;

            // Early exit if agency ID is null
            if (agencyId == null)
                return null;

            var criminalParticipant = detail?.Participant?.FirstOrDefault(p => p.PartId == partId);

            if (criminalParticipant == null)
                return null;

            var targetCourtList = courtList?.CriminalCourtList?.FirstOrDefault(cl => cl.CriminalAppearanceID == appearanceId);
            var attendanceMethods = targetCourtList?.AttendanceMethod;
            var accused = new CriminalAccused
            {
                FullName = criminalParticipant.FullName,
                FullNameLastFirst = criminalParticipant.FullNameLastFirst,
                PartId = partId
            };

            // Execute all remaining expensive operations in parallel
            var appearanceMethodsPopulatedTask = PopulateAppearanceMethods(appearanceMethods.AppearanceMethod);
            var justinCounselTask = PopulateAppearanceDetailJustinCounsel(criminalParticipant, attendanceMethods, appearanceMethods.AppearanceMethod);
            var chargesTask = PopulateCharges(appearanceCount.ApprCount, targetCourtList?.AppearanceCount, targetAppearance.AppearanceDt);

            await Task.WhenAll(appearanceMethodsPopulatedTask, justinCounselTask, chargesTask);

            var appearanceDetail = new CriminalAppearanceDetail
            {
                JustinNo = fileId,
                AgencyId = agencyId,
                AppearanceId = appearanceId,
                PartId = targetAppearance.PartId,
                ProfSeqNo = targetAppearance.ProfSeqNo,
                CourtRoomCd = targetAppearance.CourtRoomCd,
                FileNumberTxt = fileDetail.FileNumberTxt,
                AppearanceMethods = appearanceMethodsPopulatedTask.Result,
                AppearanceDt = targetAppearance.AppearanceDt,
                Accused = accused,
                JustinCounsel = justinCounselTask.Result,
                Charges = chargesTask.Result,
            };
            return appearanceDetail;
        }

        public async Task<CriminalAppearanceDocuments> AppearanceDetailDocuments(string fileId, string partId)
        {
            var accusedFile = await GetAuthorizedAccusedFileAsync(fileId, partId);

            if (accusedFile == null)
                return null;

            var documentsResult = await _documentConverter.GetCriminalDocuments(accusedFile);

            return new CriminalAppearanceDocuments
            {
                Documents = documentsResult,
            };
        }

        internal Task<CfcAccusedFile> GetAuthorizedAccusedFileAsync(string fileId, string partId)
        {
            if (string.IsNullOrWhiteSpace(fileId) || string.IsNullOrWhiteSpace(partId))
                return Task.FromResult<CfcAccusedFile>(null);

            return CourtFileAccess.GetAuthorizedAsync(
                async () => (await GetFileContentAsync(fileId))?.AccusedFile
                    ?.FirstOrDefault(af => af != null && af.MdocJustinNo == fileId && af.PartId == partId),
                af => CourtFileAccess.ToCourtLevel(af.CourtLevelCd));
        }

        #endregion

        #region Helpers

        #region Criminal Details

        private async Task<CriminalFileAppearances> PopulateDetailsAppearancesAsync(string fileId, FutureYN? future, HistoryYN? history)
        {
            var criminalFileIdAppearances = await _filesClient.FilesCriminalAppearancesAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, future, history, fileId);
            var criminalAppearances = _mapper.Map<CriminalFileAppearances>(criminalFileIdAppearances);

            var tasks = new List<Task>();
            foreach (var appearance in criminalAppearances.ApprDetail)
            {
                tasks.Add(Task.Run(async () => appearance.AppearanceReasonDsc = await _lookupService.GetCriminalAppearanceReasonsDescription(appearance.AppearanceReasonCd)));
                tasks.Add(Task.Run(async () => appearance.AppearanceResultDsc = await _lookupService.GetCriminalAppearanceResultsDescription(appearance.AppearanceResultCd)));
                tasks.Add(Task.Run(async () => appearance.AppearanceStatusDsc = await _lookupService.GetCriminalAppearanceStatusDescription(appearance.AppearanceStatusCd.ToString())));
                tasks.Add(Task.Run(async () => appearance.CourtLocationId = await _locationService.GetLocationAgencyIdentifier(appearance.CourtAgencyId)));
                tasks.Add(Task.Run(async () => appearance.CourtLocation = await _locationService.GetLocationName(appearance.CourtAgencyId)));
                appearance.LocationId = await _locationService.GetLocationId(appearance.CourtAgencyId);
            }

            await Task.WhenAll(tasks);
            return criminalAppearances;
        }

        private string GetParticipantIdFromDetail(string partId, RedactedCriminalFileDetailResponse detail) => detail.Participant?.FirstOrDefault(p => p != null && p.PartId == partId)?.PartId;

        private async Task<List<CriminalBan>> PopulateBans(CfcAccusedFile accusedFile)
        {
            var banStatutes = await _lookupService.GetCriminalBanStatutesAsync();
            var bans = _mapper.Map<List<CriminalBan>>(accusedFile.Ban.Where(b => b != null));
            bans.ForEach(b =>
            {
                b.PartId = accusedFile.PartId;
                b.BanStatuteDesc = banStatutes?.FirstOrDefault(bs => bs.Code == b.BanStatuteId)?.LongDesc ?? b.BanStatuteId;
            });
            return bans;
        }

        private async Task<List<CriminalCount>> PopulateCounts(CfcAccusedFile accusedFile, RedactedCriminalFileDetailResponse detail)
        {
            var criminalCount = new List<CriminalCount>();
            foreach (var appearance in accusedFile.Appearance.Where(a => a != null))
            {
                foreach (var count in _mapper.Map<ICollection<CriminalCount>>(appearance.AppearanceCount.Where(a => a?.AppearanceResult == "END")))
                {
                    count.PartId = GetParticipantIdFromDetail(accusedFile.PartId, detail);
                    count.AppearanceDate = appearance.AppearanceDate;
                    count.Sentence = [.. count.Sentence.Where(s => s != null)];
                    foreach (var criminalSentence in count.Sentence)
                    {
                        criminalSentence.JudgesRecommendation = appearance.JudgesRecommendation;
                        criminalSentence.SentenceTypeDesc = await _lookupService.GetCriminalSentenceDescription(criminalSentence.SntpCd);
                    }
                    count.FindingDsc = await _lookupService.GetFindingDescription(count.Finding);
                    criminalCount.Add(count);
                }
            }
            return criminalCount;
        }

        private async Task<List<CriminalDocument>> PopulateDetailDocuments(CriminalFileContent criminalFileContent)
        {
            if (criminalFileContent?.AccusedFile == null)
                return [];

            var documents = await Task.WhenAll(criminalFileContent.AccusedFile.Select(async ac => await _documentConverter.GetCriminalDocuments(ac)));
            return [.. documents.SelectMany(docs => docs)];
        }

        private async Task<ICollection<CriminalWitness>> PopulateDetailWitnesses(RedactedCriminalFileDetailResponse detail)
        {
            var tasks = new List<Task>();
            foreach (var witness in detail.Witness ?? [])
            {
                tasks.Add(Task.Run(async () => witness.AgencyCd = await _lookupService.GetAgencyLocationCode(witness.AgencyId)));
                tasks.Add(Task.Run(async () => witness.AgencyDsc = await _lookupService.GetAgencyLocationDescription(witness.AgencyId)));
                tasks.Add(Task.Run(async () => witness.WitnessTypeDsc = await _lookupService.GetWitnessRoleTypeDescription(witness.WitnessTypeCd)));
            }

            await Task.WhenAll(tasks);
            return detail.Witness;
        }

        private async Task<ICollection<CriminalParticipant>> PopulateDetailParticipants(
            RedactedCriminalFileDetailResponse detail,
            ICollection<CriminalDocument> documents,
            ICollection<CfcAccusedFile> accusedFiles,
            IEnumerable<ClCriminalCourtList> courtLists,
            PCSSCommon.Models.CriminalFileDetail pcssCriminalFileDetail)
        {
            foreach (var participant in detail.Participant)
            {
                participant.AgeNotice = courtLists?.Where(cl => cl.FileInformation.PartId == participant.PartId)
                    .SelectMany(cl => cl.AgeNotice)
                    .ToList();
                participant.Document = [.. (documents ?? []).Where(doc => doc.PartId == participant.PartId)];

                PopulateParticipantCounsel(pcssCriminalFileDetail, participant);

                foreach (var accusedFile in (accusedFiles ?? []).Where(af => af?.PartId == participant.PartId))
                {
                    participant.Count.AddRange(await PopulateCounts(accusedFile, detail));
                    participant.Ban.AddRange(await PopulateBans(accusedFile));
                }
            }
            return detail.Participant;
        }

        private static void PopulateParticipantCounsel(PCSSCommon.Models.CriminalFileDetail pcssCriminalFileDetail, CriminalParticipant participant)
        {
            var pcssParticipant = pcssCriminalFileDetail?
                .Participant?
                .FirstOrDefault(p => p.PartId == participant.PartId);
            if (pcssParticipant == null)
            {
                return;
            }

            if (CounselNameDescriptor.IsSelfRepresented(pcssParticipant.SelfRepresentedYn))
            {
                participant.CounselLastNm = CounselNameDescriptor.SELF_REPRESENTED;
                participant.CounselGivenNm = string.Empty;
            }
            else if (pcssParticipant.Counsel is { } counsel)
            {
                (participant.CounselGivenNm, participant.CounselLastNm) = CounselNameDescriptor.ResolveName(counsel);
            }
            else if (pcssParticipant.JustinCounsel is { } justinCounsel)
            {
                participant.CounselGivenNm = $"JUSTIN: {justinCounsel.GivenNm}".Trim();
                participant.CounselLastNm = justinCounsel.LastNm?.Trim() ?? string.Empty;
            }
        }

        private async Task<RedactedCriminalFileDetailResponse> PopulateBaseDetail(RedactedCriminalFileDetailResponse detail)
        {
            var homeLocationAgencyNameTask = _locationService.GetLocationName(detail.HomeLocationAgenId);
            var homeLocationAgencyCodeTask = _locationService.GetLocationAgencyIdentifier(detail.HomeLocationAgenId);
            var homeLocationRegionNameTask = GetRegionNameAsync(homeLocationAgencyCodeTask);
            var courtClassDescriptionTask = _lookupService.GetCourtClassDescription(detail.CourtClassCd.ToString());
            var courtLevelDescriptionTask = _lookupService.GetCourtLevelDescription(detail.CourtLevelCd.ToString());
            var activityClassCdTask = _lookupService.GetActivityClassCdLong(detail.CourtClassCd.ToString());
            var activityClassDescTask = _lookupService.GetActivityClassCdShort(detail.CourtClassCd.ToString());
            var crownEstimateLenDscTask = detail.CrownEstimateLenUnit.HasValue
                ? _lookupService.GetAppearanceDuration(detail.CrownEstimateLenUnit.Value.ToString())
                : Task.FromResult<string>(null);
            var assignmentTypeDscTask = _lookupService.GetComplexityTypeDescription(detail.ComplexityTypeCd?.ToString());

            await Task.WhenAll(
                homeLocationAgencyNameTask,
                homeLocationAgencyCodeTask,
                homeLocationRegionNameTask,
                courtClassDescriptionTask,
                courtLevelDescriptionTask,
                activityClassCdTask,
                activityClassDescTask,
                crownEstimateLenDscTask,
                assignmentTypeDscTask);

            detail.HomeLocationAgencyName = homeLocationAgencyNameTask.Result;
            detail.HomeLocationAgencyCode = homeLocationAgencyCodeTask.Result;
            detail.HomeLocationRegionName = homeLocationRegionNameTask.Result;
            detail.CourtClassDescription = courtClassDescriptionTask.Result;
            detail.CourtLevelDescription = courtLevelDescriptionTask.Result;
            detail.ActivityClassCd = activityClassCdTask.Result;
            detail.ActivityClassDesc = activityClassDescTask.Result;
            //Some lookups have LongDesc and ShortDesc the same. 
            if (detail.ActivityClassCd == detail.ActivityClassDesc)
                detail.ActivityClassCd = detail.CourtClassCd.ToString();
            detail.CrownEstimateLenDsc = crownEstimateLenDscTask.Result;
            detail.AssignmentTypeDsc = assignmentTypeDscTask.Result;
            return detail;

            async Task<string> GetRegionNameAsync(Task<string> agencyCodeTask)
            {
                var agencyCode = await agencyCodeTask;
                return await _locationService.GetRegionName(agencyCode);
            }
        }

        private async Task<ICollection<CriminalHearingRestriction>> PopulateDetailHearingRestrictions(RedactedCriminalFileDetailResponse detail)
        {
            // Assigned restriction is only included if current user is assigned to any of the role
            var includeAssigned = _currentUser
                .HasRoles(
                [
                    Role.ADMIN,
                    Role.ACJ_CHIEF_JUDGE,
                    Role.RAJ,
                    Role.PO_MANAGER
                ], true);
            var restrictionTypeOrder = new List<HearingRestriction2HearingRestrictionTypeCd>
            {
                HearingRestriction2HearingRestrictionTypeCd.S,
                HearingRestriction2HearingRestrictionTypeCd.G,
                HearingRestriction2HearingRestrictionTypeCd.A,
                HearingRestriction2HearingRestrictionTypeCd.D,
            };

            var restrictions = detail.HearingRestriction
                .Where(r => includeAssigned
                    || r.HearingRestrictionTypeCd != HearingRestriction2HearingRestrictionTypeCd.G)
                .OrderBy(r => restrictionTypeOrder.IndexOf(r.HearingRestrictionTypeCd))
                .ThenBy(r => r.AdjFullNm);

            foreach (var hearingRestriction in restrictions)
            {
                hearingRestriction.HearingRestrictionTypeDsc = await _lookupService.GetHearingRestrictionDescription(hearingRestriction.HearingRestrictionTypeCd.ToString());
            }

            detail.HearingRestriction = [.. restrictions];

            return detail.HearingRestriction;
        }

        private ICollection<CrownWitness> PopulateDetailCrown(RedactedCriminalFileDetailResponse detail)
        {
            var crownWitnesses = _mapper.Map<ICollection<CrownWitness>>((detail.Witness ?? []).Where(w => w.RoleTypeCd == CriminalWitnessRoleTypeCd.CRN).ToList()) ?? [];
            foreach (var crownWitness in crownWitnesses)
            {
                crownWitness.Assigned = crownWitness.IsAssigned(detail.AssignedPartNm);
            }
            return crownWitnesses;
        }

        internal async Task<bool> HasDocumentAsync(string fileId, string documentId)
        {
            var detail = await GetFileDetailsAsync(fileId);
            ValidUserHelper.CheckIfValidUser(detail?.ResponseMessageTxt);
            if (detail?.JustinNo != fileId)
                return false;

            var content = await GetFileContentAsync(fileId);
            var accusedFiles = content?.AccusedFile?.Where(file => file?.MdocJustinNo == fileId).ToList() ?? [];
            if (!accusedFiles.Any(file => file.Document?.Any(doc => doc?.ImageId == documentId) == true))
                return false;

            foreach (var file in accusedFiles)
                CourtFileAccess.EnsureAllowed(CourtFileAccess.ToCourtLevel(file.CourtLevelCd));

            return true;
        }

        private Task<CriminalFileDetailResponse> GetFileDetailsAsync(string fileId)
        {
            async Task<CriminalFileDetailResponse> FileDetails() => await _filesClient.FilesCriminalGetAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, fileId);
            return CourtFileAccess.GetAuthorizedAsync(
                () => _cache.GetOrAddAsync($"CriminalFileDetail-{fileId}-{_requestAgencyIdentifierId}", FileDetails),
                detail => CourtFileAccess.ToCourtLevel(detail.CourtLevelCd));
        }

        private Task<CriminalFileContent> GetFileContentAsync(string fileId)
        {
            async Task<CriminalFileContent> FileContent() => await _filesClient.FilesCriminalFilecontentAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, null, null, null, null, fileId);
            return _cache.GetOrAddAsync($"CriminalFileContent-{fileId}-{_requestAgencyIdentifierId}", FileContent);
        }

        private Task<CriminalFileAppearances> GetFileAppearancesAsync(string fileId)
        {
            async Task<CriminalFileAppearances> FileAppearances() => await PopulateDetailsAppearancesAsync(fileId, FutureYN.Y, HistoryYN.Y);
            return _cache.GetOrAddAsync($"CriminalAppearancesFull-{fileId}-{_requestAgencyIdentifierId}", FileAppearances);
        }

        private async Task<(CriminalFileDetailResponse fileDetail, CriminalFileContent fileContent, CriminalFileAppearances appearances)> GetFileDetailContentAndAppearancesAsync(string fileId)
        {
            var fileDetailTask = GetFileDetailsAsync(fileId);
            var fileContentTask = GetFileContentAsync(fileId);
            var appearancesTask = GetFileAppearancesAsync(fileId);

            await Task.WhenAll(fileDetailTask, fileContentTask, appearancesTask);

            return (fileDetailTask.Result, fileContentTask.Result, appearancesTask.Result);
        }

        private async Task<(ICollection<CriminalDocument> documents, IEnumerable<ClCriminalCourtList> criminalCourtLists, PCSSCommon.Models.CriminalFileDetail pcssCriminalFileDetail)>
            GetDocumentsCourtListsAndPcssCaseDetailsAsync(
                CriminalFileDetailResponse fileDetail,
                CriminalFileContent fileContent,
                CriminalFileAppearances appearances)
        {
            var documentsTask = PopulateDetailDocuments(fileContent);
            var criminalCourtListsTask = GetCourtListsAsync(fileDetail, appearances);
            var pcssCriminalFileDetailTask = GetPcssCriminalFileDetailAsync(fileDetail.JustinNo);

            await Task.WhenAll(documentsTask, criminalCourtListsTask, pcssCriminalFileDetailTask);

            return (documentsTask.Result, criminalCourtListsTask.Result, pcssCriminalFileDetailTask.Result);
        }

        private async Task<IEnumerable<ClCriminalCourtList>> GetCourtListsAsync(CriminalFileDetailResponse fileDetail, CriminalFileAppearances appearances)
        {
            if (fileDetail == null || appearances?.ApprDetail == null || appearances.ApprDetail.Count == 0)
                return default;

            var latestAppearance = appearances.ApprDetail.OrderByDescending(a => a.AppearanceDt).FirstOrDefault();
            if (latestAppearance == null)
                return default;

            var agencyId = await _locationService.GetLocationAgencyIdentifier(fileDetail.HomeLocationAgenId);
            if (agencyId == null)
                return default;

            async Task<CourtList> CourtList() => await _filesClient.FilesCourtlistAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, agencyId, latestAppearance.CourtRoomCd, latestAppearance.AppearanceDt, "CR", fileDetail.FileNumberTxt);
            var courtList = await _cache.GetOrAddAsync($"CriminalCourtList-{agencyId}-{latestAppearance.CourtRoomCd}-{latestAppearance.AppearanceDt}-{fileDetail.FileNumberTxt}-{_requestAgencyIdentifierId}", CourtList);
            return courtList?.CriminalCourtList;
        }

        private async Task<PCSSCommon.Models.CriminalFileDetail> GetPcssCriminalFileDetailAsync(string justinNo)
        {
            if (!int.TryParse(justinNo, out int justinNoInt))
            {
                return null;
            }
            async Task<PCSSCommon.Models.CriminalFileDetail> PcssCriminalFileDetailAsync() => await _pcssFileDetailClient.GetCriminalFileDetailAsync(justinNoInt);
            return await _cache.GetOrAddAsync($"{nameof(PcssCriminalFileDetailAsync)}-{justinNoInt}", PcssCriminalFileDetailAsync);
        }

        #endregion Criminal Details

        #region Criminal Appearance Details

        private async Task<JustinCounsel> PopulateAppearanceDetailJustinCounsel(CriminalParticipant criminalParticipant, ICollection<ClAttendanceMethod> attendanceMethods, ICollection<JCCommon.Clients.FileServices.CriminalAppearanceMethod> appearanceMethods)
        {
            if (criminalParticipant == null)
                return null;

            var justinCounsel = _mapper.Map<JustinCounsel>(criminalParticipant);
            var attendanceMethod = attendanceMethods?.FirstOrDefault(am => am.RoleType == "CON");
            var appearanceMethod = appearanceMethods?.FirstOrDefault(am => am.RoleTypeCd == "CON");

            justinCounsel.AttendanceMethodCd = attendanceMethod?.AttendanceMethodCd;
            justinCounsel.AppearanceMethodCd = appearanceMethod?.AppearanceMethodCd;

            // Execute lookup tasks in parallel
            var lookupTasks = Task.WhenAll(
                _lookupService.GetCriminalAssetsDescriptions(attendanceMethod?.AttendanceMethodCd),
                _lookupService.GetCriminalAssetsDescriptions(appearanceMethod?.AppearanceMethodCd)
            );
            var lookupResults = await lookupTasks;

            justinCounsel.AttendanceMethodDesc = lookupResults[0];
            justinCounsel.AppearanceMethodDesc = lookupResults[1];

            //We could assign name here from the PartyAppearance, but that doesn't appear to be correct. 
            //While testing I found data inside of PartyAppearances, but used CourtList and saw there was no assigned counsel. 
            //FileId 1180, AppearanceId 1528.0026, PartId 15911.0026 is an example of this on the Development Environment. 
            return justinCounsel;
        }

        public async Task<CriminalFileContent> FileContentAsync(string agencyId, string roomCode, DateTime? proceeding, string appearanceId, string justinNumber)
        {
            var proceedingDateString = proceeding.HasValue ? proceeding.Value.ToString("yyyy-MM-dd") : "";
            return await _filesClient.FilesCriminalFilecontentAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, agencyId, roomCode,
                proceedingDateString, appearanceId, justinNumber);
        }

        public async Task<RopResponse> RecordOfProceedingsAsync(string partId, string profSequenceNumber, CourtLevelCd courtLevelCode, CourtClassCd courtClassCode)
        {
            CourtFileAccess.EnsureRecordOfProceedingsSelectorAllowed(courtLevelCode);

            return await _filesClient.FilesRecordOfProceedingsAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, partId, profSequenceNumber, courtLevelCode, courtClassCode);
        }

        private async Task<ICollection<CriminalCharges>> PopulateCharges(ICollection<CriminalAppearanceCount> appearanceCount, ICollection<ClAppearanceCount> clAppearanceCounts, string appearanceDate)
        {
            var charges = _mapper.Map<ICollection<CriminalCharges>>(appearanceCount);
            var tasks = new List<Task>();
            foreach (var charge in charges)
            {
                var matchingAppearanceCount = clAppearanceCounts?.FirstOrDefault(ac => ac.CountPrintSequenceNumber == charge.PrintSeqNo);
                if (matchingAppearanceCount is null)
                    continue;

                bool hasAppearanceDt = DateTime.TryParse(appearanceDate, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime appearanceDt);
                bool hasPleaDt = DateTime.TryParse(matchingAppearanceCount.PleaDate, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime pleaDt);

                // We compare the appearance and plea dates to prevent using backward propagated pleas
                if (hasAppearanceDt && hasPleaDt && appearanceDt < pleaDt)
                {
                    charge.PleaCode = null;
                    charge.PleaDate = null;
                }
                else
                {
                    charge.PleaCode = matchingAppearanceCount.PleaCode;
                    charge.PleaDate = hasPleaDt ? pleaDt : null;
                }

                tasks.Add(Task.Run(async () => charge.AppearanceReasonDsc = await _lookupService.GetCriminalAppearanceReasonsDescription(charge.AppearanceReasonCd)));
                tasks.Add(Task.Run(async () => charge.AppearanceResultDesc = await _lookupService.GetCriminalAppearanceResultsDescription(charge.AppearanceResultCd)));
                tasks.Add(Task.Run(async () => charge.FindingDsc = await _lookupService.GetFindingDescription(charge.FindingCd)));
            }

            await Task.WhenAll(tasks);
            return charges;
        }

        private async Task<ICollection<CriminalAppearanceMethod>> PopulateAppearanceMethods(ICollection<JCCommon.Clients.FileServices.CriminalAppearanceMethod> appearanceMethods)
        {
            var criminalAppearanceMethods = _mapper.Map<ICollection<CriminalAppearanceMethod>>(appearanceMethods);
            //Populate appearance methods extra fields.

            var tasks = new List<Task>();
            foreach (var appearanceMethod in criminalAppearanceMethods)
            {
                tasks.Add(Task.Run(async () => appearanceMethod.AppearanceMethodDesc = await _lookupService.GetCriminalAssetsDescriptions(appearanceMethod.AppearanceMethodCd)));
                tasks.Add(Task.Run(async () => appearanceMethod.RoleTypeDsc = await _lookupService.GetCriminalParticipantRoleDescription(appearanceMethod.RoleTypeCd)));
            }

            await Task.WhenAll(tasks);
            return criminalAppearanceMethods;
        }

        #endregion Criminal Appearance Details

        #endregion
    }
}
