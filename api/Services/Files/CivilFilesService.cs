using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using LazyCache;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Serialization;
using Scv.Core.ContractResolver;
using Scv.Core.Exceptions;
using Scv.Core.Helpers;
using Scv.Core.Helpers.Extensions;
using Scv.Db.Models;
using Scv.Models.Civil.AppearanceDetail;
using Scv.Models.Civil.Appearances;
using Scv.Models.Civil.Detail;
using Scv.Models.Document;
using Scv.Models.Search;
using CivilAppearanceMethod = Scv.Models.Civil.AppearanceDetail.CivilAppearanceMethod;
using CounselNameDescriptor = PCSSCommon.Models.CounselNameDescriptor;
using PCSSFileDetailServices = PCSSCommon.Clients.FileDetailServices;

namespace Scv.Api.Services.Files
{
    public class CivilFilesService
    {
        #region Variables

        private readonly ILogger<CivilFilesService> _logger;
        private readonly IAppCache _cache;
        private readonly FileServicesClient _filesClient;
        private readonly IMapper _mapper;
        private readonly LookupService _lookupService;
        private readonly LocationService _locationService;
        private readonly string _applicationCode;
        private readonly string _requestAgencyIdentifierId;
        private readonly string _requestPartId;
        private readonly List<string> _filterOutDocumentTypes;
        private readonly ClaimsPrincipal _currentUser;
        private readonly PCSSFileDetailServices.FileDetailClient _pcssFileDetailClient;

        #endregion Variables

        #region Constructor

        public CivilFilesService(IConfiguration configuration,
            FileServicesClient filesClient,
            IMapper mapper,
            LookupService lookupService,
            LocationService locationService,
            IAppCache cache,
            ClaimsPrincipal user,
            ILogger<CivilFilesService> logger,
            PCSSFileDetailServices.FileDetailClient pcssFileDetailClient)
        {
            _filesClient = filesClient;
            _filesClient.JsonSerializerSettings.ContractResolver = new SafeContractResolver { NamingStrategy = new CamelCaseNamingStrategy() };
            _lookupService = lookupService;
            _locationService = locationService;
            _pcssFileDetailClient = pcssFileDetailClient;
            _mapper = mapper;
            _cache = cache;
            _applicationCode = configuration.GetNonEmptyValue("Request:ApplicationCd");
            _requestAgencyIdentifierId = user?.AgencyCode() ?? configuration.GetNonEmptyValue("Request:AgencyIdentifierId");
            _requestPartId = user?.ParticipantId() ?? configuration.GetNonEmptyValue("Request:PartId");

            _logger = logger;
            _filterOutDocumentTypes = [.. configuration.GetNonEmptyValue("ExcludeDocumentTypeCodesForCounsel").Split(",")];
            _currentUser = user;
        }

        #endregion Constructor

        #region Methods

        /// <summary>
        /// Search for Civil Small Claims, Motor Vehicle Accidents and Enforcement/Legislated Statute civil files. This is necessary because the class applied is inconsistent as per JASPER-394.
        /// </summary>
        /// <param name="fcq">Civil File Search Parameters</param>
        /// <returns>Combined FileSearchResponse of all 3 classes</returns>
        public async Task<FileSearchResponse> SearchSmallClaimsAsync(FilesCivilQuery fcq)
        {
            // Pass correct CourtClass
            async Task<FileSearchResponse> GetSmallClaimsTask() => await this.SearchAsync(fcq);

            var mvaQuery = _mapper.Map<FilesCivilQuery>(fcq);
            var enforcementQuery = _mapper.Map<FilesCivilQuery>(fcq);

            mvaQuery.CourtClass = CourtClassCd.M;
            enforcementQuery.CourtClass = CourtClassCd.L;

            async Task<FileSearchResponse> GetMVATask() =>
                await this.SearchAsync(mvaQuery);
            async Task<FileSearchResponse> GetEnforcementTask() =>
                await this.SearchAsync(enforcementQuery);

            // Query all 3 in parallel
            var searchFilesTasks = new List<Task<FileSearchResponse>>
            {
                GetSmallClaimsTask(),
                GetMVATask(),
                GetEnforcementTask()
            };
            var result = await searchFilesTasks.WhenAll();

            // Consolidate result
            var totalCount = result
                .Select(r => int.TryParse(r.RecCount, out var val) ? val : 0)
                .Sum();
            var message = totalCount > 100
                ? "More than 100 records matched the search criteria, only the first 100 are returned"
                : null;
            var combinedFileDetails = result
                .SelectMany(r => r.FileDetail)
                .Take(totalCount > 100 ? 100 : totalCount);

            var finalResult = new FileSearchResponse
            {
                RecCount = totalCount.ToString(),
                FileDetail = [.. combinedFileDetails],
                ResponseMessageTxt = message
            };

            return finalResult;
        }

        public async Task<FileSearchResponse> SearchAsync(FilesCivilQuery fcq)
        {
            fcq.FilePermissions =
                "[\"A\", \"Y\", \"T\", \"F\", \"C\", \"M\", \"L\", \"R\", \"B\", \"D\", \"E\", \"G\", \"H\", \"N\", \"O\", \"P\", \"S\", \"V\"]"; // for now, use all types - TODO: determine proper list of types?

            // CourtLevel = "S"  Supreme court data, CourtLevel = "P" - Province.
            // Only Provincial files can be accessed in JASPER
            var response = await _filesClient.FilesCivilGetAsync(_requestAgencyIdentifierId, _requestPartId,
                _applicationCode, fcq.SearchMode, fcq.FileHomeAgencyId, fcq.FileNumber, fcq.FilePrefix,
                fcq.FilePermissions, fcq.FileSuffixNumber, fcq.MDocReferenceTypeCode, fcq.CourtClass, CourtLevelCd.P,
                fcq.NameSearchType, fcq.LastName, fcq.OrgName, fcq.GivenName, fcq.Birth?.ToString("yyyy-MM-dd"),
                fcq.SearchByCrownPartId, fcq.SearchByCrownActiveOnly, fcq.SearchByCrownFileDesignation,
                fcq.MdocJustinNumberSet, fcq.PhysicalFileIdSet);

            // The upstream court level filter is not relied upon; prohibited rows are removed here.
            return CourtFileAccess.ExcludeProhibitedFiles(response);
        }

        public async Task<List<RedactedCivilFileDetailResponse>> GetFilesByAgencyIdCodeAndFileNumberText(string location,
            string fileNumber, CourtLevelCd courtLevelCd)
        {
            var fileDetails = new List<RedactedCivilFileDetailResponse>();
            CourtClassCd courtClass = CourtClassCd.A;
            var courtClassSet = fileNumber.Contains('-') && Enum.TryParse(fileNumber.Split("-")[0], out courtClass);
            fileNumber = fileNumber.Contains('-') ? fileNumber.Split("-")[1] : fileNumber;

            var fileSearchResponse = await SearchAsync(new FilesCivilQuery
            {
                FileHomeAgencyId = location,
                FileNumber = fileNumber,
                SearchMode = SearchMode.FILENO,
                CourtLevel = courtLevelCd
            });

            if (fileSearchResponse.ResponseCd != "0")
                _logger.LogInformation("Civil search returned responseCd != 0");

            ValidUserHelper.CheckIfValidUser(fileSearchResponse.ResponseMessageTxt);

            var fileIdAndAppearanceDate = fileSearchResponse?.FileDetail?.Where(fd => !courtClassSet || fd.CourtClassCd == courtClass)
                                                           .SelectToList(fd => new { fd.PhysicalFileId, fd.NextApprDt });

            if (fileIdAndAppearanceDate == null || fileIdAndAppearanceDate.Count == 0)
                return fileDetails;

            //Return the basic entry without doing a lookup.
            if (fileIdAndAppearanceDate.Count == 1)
                return [new RedactedCivilFileDetailResponse { PhysicalFileId = fileIdAndAppearanceDate[0].PhysicalFileId }];

            var fileDetailTasks = new List<Task<CivilFileDetailResponse>>();
            foreach (var fileId in fileIdAndAppearanceDate)
            {
                async Task<CivilFileDetailResponse> FileDetails() =>
                    await _filesClient.FilesCivilGetAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, fileId.PhysicalFileId);
                fileDetailTasks.Add(_cache.GetOrAddAsync($"CivilFileDetail-{fileId}-{_requestAgencyIdentifierId}", FileDetails));
            }

            var fileDetailResponses = await fileDetailTasks.WhenAll();
            fileDetails = fileDetailResponses
                .Where(fdr => fdr == null || CourtFileAccess.IsAllowed(CourtFileAccess.ToCourtLevel(fdr.CourtLevelCd)))
                .SelectToList(fdr => _mapper.Map<RedactedCivilFileDetailResponse>(fdr));

            foreach (var fileDetail in fileDetails)
                fileDetail.NextApprDt = fileIdAndAppearanceDate.First(fa => fa.PhysicalFileId == fileDetail.PhysicalFileId)
                    .NextApprDt;

            return fileDetails;
        }

        public async Task<RedactedCivilFileDetailResponse> FileIdAsync(string fileId, bool isVcUser, bool isStaff)
        {
            async Task<CivilFileContent> FileContent() => await _filesClient.FilesCivilFilecontentAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, null, null, null, null, fileId);
            async Task<CivilAppearanceResponse> Appearances() => await PopulateDetailAppearancesAsync(FutureYN.Y, HistoryYN.Y, fileId);

            var fileDetailTask = GetFileDetailsAsync(fileId);
            var fileContentTask = _cache.GetOrAddAsync($"CivilFileContent-{fileId}-{_requestAgencyIdentifierId}", FileContent);
            var appearancesTask = _cache.GetOrAddAsync($"CivilAppearancesFull-{fileId}-{_requestAgencyIdentifierId}", Appearances);

            var retrieval = Task.WhenAll(appearancesTask, fileContentTask, fileDetailTask);
            try
            {
                await retrieval;
            }
            catch
            {
                CourtFileAccess.RethrowDenial(retrieval.Exception);
                throw;
            }

            ValidUserHelper.CheckIfValidUser(fileDetailTask.Result.ResponseMessageTxt);
            if (fileDetailTask.Result?.PhysicalFileId == null)
                return null;

            var detail = _mapper.Map<RedactedCivilFileDetailResponse>(fileDetailTask.Result);
            var csrDocuments = PopulateDetailCsrsDocuments(fileDetailTask.Result.Appearance).Where(_ => !isVcUser);
            foreach (var document in csrDocuments)
                detail.Document.Add(document);

            detail = await PopulateBaseDetail(detail);
            detail.Appearances = appearancesTask.Result;

            ICollection<ClParty> courtListParties = [];
            if ((detail.CourtClassCd == CivilFileDetailResponseCourtClassCd.C
                || detail.CourtClassCd == CivilFileDetailResponseCourtClassCd.M
                || detail.CourtClassCd == CivilFileDetailResponseCourtClassCd.L
                || detail.CourtClassCd == CivilFileDetailResponseCourtClassCd.F)
                && detail.Appearances != null
                && detail.Appearances.ApprDetail.Count != 0)
            {
                // Call CourtList to get Party alias for Small Claims when case detail has an appearance.
                // Division Code, File Number and CourtLevel params appears to be not working and may introduce performance issues
                // because the endpoint returns all court list data.
                var latestApprearance = detail.Appearances.ApprDetail.OrderByDescending(a => a.AppearanceDt).FirstOrDefault();
                if (latestApprearance != null)
                {
                    var agencyId = await _locationService.GetLocationAgencyIdentifier(latestApprearance.CourtAgencyId);
                    var courtList = await _filesClient.FilesCourtlistAsync(
                        _requestAgencyIdentifierId,
                        _requestPartId,
                        _applicationCode,
                        agencyId,
                        latestApprearance.CourtRoomCd,
                        latestApprearance.AppearanceDt,
                        "CV",
                        detail.FileNumberTxt);
                    var civilCourtListFileDetail = courtList.CivilCourtList.FirstOrDefault(c => c.PhysicalFile.PhysicalFileID == detail.PhysicalFileId);
                    courtListParties = civilCourtListFileDetail?.Parties ?? [];
                }
            }

            var fileContentCivilFile = fileContentTask.Result?.CivilFile?.First(cf => cf.PhysicalFileID == fileId);
            var partyTask = PopulateDetailParties(detail.PhysicalFileId, detail.Party, courtListParties);
            var documentTask = PopulateDetailDocuments(detail.Document, detail, fileContentCivilFile, isVcUser, isStaff);
            var hearingRestrictionTask = PopulateDetailHearingRestrictions(fileDetailTask.Result.HearingRestriction);

            await Task.WhenAll(partyTask, documentTask, hearingRestrictionTask);

            detail.Party = partyTask.Result;
            detail.Document = documentTask.Result;
            detail.HearingRestriction = hearingRestrictionTask.Result;
            if (isVcUser)
            {
                //SCV-266 - Disable comments for VC Users.
                foreach (var document in detail.Document)
                    document.CommentTxt = "";
                detail.HearingRestriction = [];
            }

            return detail;
        }

        public async Task<CivilAppearanceDetailDocuments> DetailedAppearanceDocuments(string fileId, string appearanceId)
        {
            var fileDetail = await GetFileDetailsAsync(fileId);
            var fileDetailDocuments = fileDetail.Document.Where(doc => doc.Appearance != null && doc.Appearance.Any(app => app.AppearanceId == appearanceId)).ToList();
            var documentsTask = PopulateDetailedAppearanceDocuments(fileDetailDocuments, false);
            var agencyIdTask = _locationService.GetLocationAgencyIdentifier(fileDetail.HomeLocationAgenId);

            await Task.WhenAll(documentsTask, agencyIdTask);

            var detailedAppearance = new CivilAppearanceDetailDocuments
            {
                AgencyId = agencyIdTask.Result,
                AppearanceId = appearanceId,
                FileNumberTxt = fileDetail.FileNumberTxt,
                Document = documentsTask.Result,
                CourtLevelCd = fileDetail.CourtLevelCd,
            };

            return detailedAppearance;
        }

        public async Task<CivilAppearanceDetailParties> DetailedAppearanceParties(string fileId, string appearanceId)
        {
            async Task<CivilFileAppearancePartyResponse> AppearanceParty() => await _filesClient.FilesCivilAppearancePartiesAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, appearanceId);
            async Task<CivilAppearanceResponse> Appearances() => await PopulateDetailAppearancesAsync(FutureYN.Y, HistoryYN.Y, fileId);

            var fileDetailTask = GetFileDetailsAsync(fileId);
            var appearancePartyTask = _cache.GetOrAddAsync($"CivilAppearanceParty-{fileId}-{appearanceId}-{_requestAgencyIdentifierId}", AppearanceParty);
            var appearancesTask = _cache.GetOrAddAsync($"CivilAppearancesFull-{fileId}-{_requestAgencyIdentifierId}", Appearances);

            var retrieval = Task.WhenAll(fileDetailTask, appearancesTask, appearancePartyTask);
            try
            {
                await retrieval;
            }
            catch
            {
                CourtFileAccess.RethrowDenial(retrieval.Exception);
                throw;
            }
            var detail = fileDetailTask.Result;
            var targetAppearance = appearancesTask.Result?.ApprDetail?.FirstOrDefault(app => app.AppearanceId == appearanceId);

            if (targetAppearance == null)
                return null;

            //Sometimes we can have a bogus location, querying court list wont work.
            ClCivilCourtList civilCourtList = null;
            var agencyId = await _locationService.GetLocationAgencyIdentifier(detail.HomeLocationAgenId);

            if (agencyId != null)
            {
                async Task<CourtList> CourtList() => await _filesClient.FilesCourtlistAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, agencyId, targetAppearance.CourtRoomCd, targetAppearance.AppearanceDt, "CV", detail.FileNumberTxt);
                var courtListTask = _cache.GetOrAddAsync($"CivilCourtList-{agencyId}-{targetAppearance.CourtRoomCd}-{targetAppearance.AppearanceDt}-{detail.FileNumberTxt}-{_requestAgencyIdentifierId}", CourtList);
                var courtList = await courtListTask;
                civilCourtList = courtList.CivilCourtList.FirstOrDefault(cl => cl.AppearanceId == appearanceId);
            }

            var parties = await PopulateDetailedAppearancePartiesAsync(appearancePartyTask.Result.Party, civilCourtList?.Parties);

            var detailedParties = new CivilAppearanceDetailParties
            {
                AppearanceId = appearanceId,
                Party = parties,
            };

            return detailedParties;
        }

        public async Task<CivilAppearanceDetailMethods> DetailedAppearanceMethods(string fileId, string appearanceId)
        {
            async Task<CivilFileAppearanceApprMethodResponse> AppearanceMethods() => await _filesClient.FilesCivilAppearanceAppearancemethodsAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, appearanceId);

            if (!await HasAppearanceAsync(fileId, appearanceId))
                return null;

            var appearanceMethods = await _cache.GetOrAddAsync($"CivilAppearanceMethods-{fileId}-{appearanceId}-{_requestAgencyIdentifierId}", AppearanceMethods);

            var detailedAppearance = new CivilAppearanceDetailMethods
            {
                AppearanceId = appearanceId,
                AppearanceMethod = await PopulateAppearanceMethods(appearanceMethods.AppearanceMethod),
            };

            return detailedAppearance;
        }

        public Task<JustinReportResponse> CourtSummaryReportAsync(string appearanceId, string reportName, string fileId = null) =>
            CourtSummaryReportAsync(appearanceId, reportName, fileId, requireUserCredentials: false);

        internal async Task<JustinReportResponse> CourtSummaryReportAsync(string appearanceId, string reportName, string fileId, bool requireUserCredentials)
        {
            if (requireUserCredentials)
                FileServiceCredentials.RequireUserCredentials(_currentUser);

            var hasAssociation = string.IsNullOrWhiteSpace(fileId)
                ? await HasAppearanceFileAssociationAsync(appearanceId)
                : await HasAppearanceAsync(fileId, appearanceId);
            if (!hasAssociation)
                throw new NotFoundException("Couldn't find CSR with this appearance id.");

            return await _filesClient.FilesCivilCourtsummaryreportAsync(_requestAgencyIdentifierId,
                _requestPartId, _applicationCode, appearanceId, reportName);
        }

        public async Task<CivilFileContent> FileContentAsync(string agencyId, string roomCode, DateTime? proceeding, string appearanceId, string physicalFileId)
        {
            var proceedingDateString = proceeding.HasValue ? proceeding.Value.ToString("yyyy-MM-dd") : "";
            return await _filesClient.FilesCivilFilecontentAsync(_requestAgencyIdentifierId,
                _requestPartId, _applicationCode, agencyId, roomCode, proceedingDateString,
                appearanceId, physicalFileId);
        }

        public async Task<IList<CivilDocument>> GetDocumentsByIds(string fileId, List<string> documentIds)
        {
            if (string.IsNullOrWhiteSpace(fileId) || documentIds == null || documentIds.Count == 0)
            {
                return [];
            }

            async Task<CivilFileDetailResponse> FileDetails() => await _filesClient.FilesCivilGetAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, fileId);
            async Task<CivilFileContent> FileContent() => await _filesClient.FilesCivilFilecontentAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, null, null, null, null, fileId);

            // Cache case file data by (fileId, requestAgencyIdentifierId). Other fields (_applicationCode, _requestPartId)
            // are effectively constant (env-based) and documentIds are only used to filter after retrieval, so they are not included in the cache key.
            var fileDetailTask = CourtFileAccess.GetAuthorizedAsync(
                () => _cache.GetOrAddAsync($"GetDocumentsByIds-CivilFileDetail-{fileId}-{_requestAgencyIdentifierId}", FileDetails),
                detail => CourtFileAccess.ToCourtLevel(detail.CourtLevelCd));
            var fileContentTask = _cache.GetOrAddAsync($"GetDocumentsByIds-CivilFileContent-{fileId}-{_requestAgencyIdentifierId}", FileContent);

            var retrieval = Task.WhenAll(fileDetailTask, fileContentTask);
            try
            {
                await retrieval;
            }
            catch
            {
                CourtFileAccess.RethrowDenial(retrieval.Exception);
                throw;
            }

            var detail = _mapper.Map<RedactedCivilFileDetailResponse>(fileDetailTask.Result);
            var fileContentCivilFile = fileContentTask.Result?.CivilFile?.First(cf => cf.PhysicalFileID == fileId);

            var csrDocs = PopulateDetailCsrsDocuments([.. fileDetailTask.Result.Appearance.Where(a => documentIds.Contains(a.AppearanceId))]);

            // Deduplicate duplicate raw entries coming from file detail payload.
            var otherDocs = detail.Document
                .Where(d => documentIds.Contains(d.CivilDocumentId))
                .GroupBy(d => new { d.CivilDocumentId })
                .Select(g => g.First());

            var binderDocuments = await PopulateDetailDocuments([.. csrDocs.Concat(otherDocs)], detail, fileContentCivilFile, false, false);

            return [.. binderDocuments.Where(bd => documentIds.Contains(bd.CivilDocumentId))]; // Must re-apply document id filter to avoid reference documents being re-added by PopulateDetailDocuments.
        }

        internal async Task<bool> HasDocumentAsync(string fileId, string documentId)
        {
            var detail = await GetFileDetailsAsync(fileId);
            ValidUserHelper.CheckIfValidUser(detail?.ResponseMessageTxt);
            if (detail == null || detail.PhysicalFileId != fileId)
                return false;

            // Ordinary civil viewers and bundles send document IDs. FileServices also documents
            // image IDs, and reference viewers send the ObjectGuid from the reference row.
            if (detail.Document?.Any(doc => doc?.CivilDocumentId == documentId || doc?.ImageId == documentId) == true ||
                detail.ReferenceDocument?.Any(doc => doc?.ObjectGuid == documentId) == true)
                return true;

            var content = await GetFileContentAsync(fileId);
            var file = content?.CivilFile?.FirstOrDefault(candidate => candidate != null &&
                candidate.PhysicalFileID == fileId &&
                candidate.Document?.Any(doc => doc?.DocumentId == documentId || doc?.ImageId == documentId) == true);
            if (file == null)
                return false;

            CourtFileAccess.EnsureAllowed(CourtFileAccess.ToCourtLevel(file.CourtLevelCd));
            return true;
        }

        #endregion Methods

        #region Helpers

        #region File Retrieval

        private async Task<bool> HasAppearanceAsync(string fileId, string appearanceId)
        {
            var fileDetail = await GetFileDetailsAsync(fileId);
            if (string.IsNullOrWhiteSpace(fileDetail?.PhysicalFileId) || string.IsNullOrWhiteSpace(appearanceId))
                return false;

            // File detail contains previous appearances from file content. Check the file-scoped list if there is no match.
            if (fileDetail.Appearance?.Any(app => app?.AppearanceId == appearanceId) == true)
                return true;

            var appearances = await _filesClient.FilesCivilAppearancesAsync(
                _requestAgencyIdentifierId, _requestPartId, _applicationCode, FutureYN.Y, HistoryYN.Y, fileId);
            return appearances?.ApprDetail?.Any(app => app?.AppearanceId == appearanceId) == true;
        }

        private async Task<bool> HasAppearanceFileAssociationAsync(string appearanceId)
        {
            if (string.IsNullOrWhiteSpace(appearanceId))
                return false;

            var content = await _filesClient.FilesCivilFilecontentAsync(
                _requestAgencyIdentifierId, _requestPartId, _applicationCode, null, null, null, appearanceId, null);
            if (content?.CivilFile == null)
                return false;

            foreach (var file in content.CivilFile)
                CourtFileAccess.EnsureAllowed(CourtFileAccess.ToCourtLevel(file?.CourtLevelCd));

            return content.CivilFile.Any(file => !string.IsNullOrWhiteSpace(file?.PhysicalFileID));
        }

        private Task<CivilFileDetailResponse> GetFileDetailsAsync(string fileId)
        {
            async Task<CivilFileDetailResponse> FileDetails() => await _filesClient.FilesCivilGetAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, fileId);

            return CourtFileAccess.GetAuthorizedAsync(
                () => _cache.GetOrAddAsync($"CivilFileDetail-{fileId}-{_requestAgencyIdentifierId}", FileDetails),
                detail => CourtFileAccess.ToCourtLevel(detail.CourtLevelCd));
        }

        private Task<CivilFileContent> GetFileContentAsync(string fileId)
        {
            Task<CivilFileContent> FileContent() => _filesClient.FilesCivilFilecontentAsync(
                _requestAgencyIdentifierId, _requestPartId, _applicationCode, null, null, null, null, fileId);
            return _cache.GetOrAddAsync($"CivilFileContent-{fileId}-{_requestAgencyIdentifierId}", FileContent);
        }

        #endregion File Retrieval

        #region Civil Details

        private async Task<CivilAppearanceResponse> PopulateDetailAppearancesAsync(FutureYN? future, HistoryYN? history, string fileId)
        {
            var civilFileAppearancesResponse = await _filesClient.FilesCivilAppearancesAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, future, history,
                fileId);
            if (civilFileAppearancesResponse == null)
                return null;

            var civilAppearances = _mapper.Map<CivilAppearanceResponse>(civilFileAppearancesResponse);
            var tasks = new List<Task>();
            foreach (var appearance in civilAppearances.ApprDetail)
            {
                tasks.Add(Task.Run(async () =>
                {
                    appearance.AppearanceReasonDsc = await _lookupService.GetCivilAppearanceReasonsDescription(appearance.AppearanceReasonCd);
                    appearance.AppearanceResultDsc = await _lookupService.GetCivilAppearanceResultsDescription(appearance.AppearanceResultCd);
                    appearance.AppearanceStatusDsc = await _lookupService.GetCivilAppearanceStatusDescription(appearance.AppearanceStatusCd.ToString());
                    appearance.CourtLocationId = await _locationService.GetLocationAgencyIdentifier(appearance.CourtAgencyId);
                    appearance.CourtLocation = await _locationService.GetLocationName(appearance.CourtAgencyId);
                    appearance.LocationId = await _locationService.GetLocationId(appearance.CourtAgencyId);
                    appearance.DocumentTypeDsc = await _lookupService.GetDocumentDescriptionAsync(appearance.DocumentTypeCd);
                }));
            }
            await Task.WhenAll(tasks);
            return civilAppearances;
        }

        private static IEnumerable<CivilDocument> PopulateDetailCsrsDocuments(ICollection<CvfcAppearance> appearances)
        {
            //Add in CSRs.
            return appearances.Select(appearance => new CivilDocument()
            {
                Category = "CSR",
                DocumentTypeDescription = "Court Summary",
                CivilDocumentId = appearance.AppearanceId,
                ImageId = appearance.AppearanceId,
                DocumentTypeCd = "CSR",
                LastAppearanceDt = appearance.AppearanceDate,
                FiledDt = appearance.AppearanceDate,
            });
        }

        private async Task<RedactedCivilFileDetailResponse> PopulateBaseDetail(RedactedCivilFileDetailResponse detail)
        {
            var homeLocationAgencyCodeTask = _locationService.GetLocationAgencyIdentifier(detail.HomeLocationAgenId);
            var homeLocationAgencyNameTask = _locationService.GetLocationName(detail.HomeLocationAgenId);
            var courtClassDescriptionTask = _lookupService.GetCourtClassDescription(detail.CourtClassCd.ToString());
            var courtLevelDescriptionTask = _lookupService.GetCourtLevelDescription(detail.CourtLevelCd.ToString());
            var activityClassCdTask = _lookupService.GetActivityClassCdLong(detail.CourtClassCd.ToString());
            var activityClassDescTask = _lookupService.GetActivityClassCdShort(detail.CourtClassCd.ToString());
            var regionNameTask = _locationService.GetRegionName(detail.HomeLocationAgencyCode);

            await Task.WhenAll(homeLocationAgencyCodeTask, homeLocationAgencyNameTask, courtClassDescriptionTask, courtLevelDescriptionTask, activityClassCdTask, activityClassDescTask, regionNameTask);

            detail.HomeLocationAgencyCode = homeLocationAgencyCodeTask.Result;
            detail.HomeLocationAgencyName = homeLocationAgencyNameTask.Result;
            detail.HomeLocationRegionName = regionNameTask.Result;
            detail.CourtClassDescription = courtClassDescriptionTask.Result;
            detail.CourtLevelDescription = courtLevelDescriptionTask.Result;
            detail.ActivityClassCd = activityClassCdTask.Result;
            detail.ActivityClassDesc = activityClassDescTask.Result;
            //Some lookups have LongDesc and ShortDesc the same. 
            if (detail.ActivityClassCd == detail.ActivityClassDesc)
                detail.ActivityClassCd = detail?.CourtClassCd.ToString();
            return detail;
        }

        private async Task<IList<CivilDocument>> PopulateDetailDocuments(IList<CivilDocument> documents, RedactedCivilFileDetailResponse detail, CvfcCivilFile civilFileContent, bool isVcUser, bool isStaff)
        {
            //Populate extra fields for document.
            documents = documents.WhereToList(doc => !isVcUser || !_filterOutDocumentTypes.Contains(doc.DocumentTypeCd));
            // Precompute all needed lookups outside the foreach for performance
            var nonCsrDocuments = documents.Where(doc => doc.Category != "CSR").ToList();

            // Prepare lookup tasks for document categories and descriptions
            var categoryTasks = nonCsrDocuments.Select(doc => _lookupService.GetDocumentCategory(doc.DocumentTypeCd)).ToList();
            var descriptionTasks = nonCsrDocuments.Select(doc => _lookupService.GetDocumentDescriptionAsync(doc.DocumentTypeCd)).ToList();

            // Prepare lookup tasks for issues
            var issueTypeTasks = nonCsrDocuments
                .SelectMany(doc => doc.Issue)
                .Select(issue => _lookupService.GetCivilDocumentIssueType(issue.IssueTypeCd))
                .ToList();

            // Await all lookups in parallel
            var categories = await Task.WhenAll(categoryTasks);
            var descriptions = await Task.WhenAll(descriptionTasks);
            var issueTypeDescs = await Task.WhenAll(issueTypeTasks);

            // Map issueTypeDescs back to issues
            int issueIdx = 0;

            for (int i = 0; i < nonCsrDocuments.Count; i++)
            {
                var document = nonCsrDocuments[i];
                var documentFromFileContent = civilFileContent?.Document?.FirstOrDefault(doc => doc.DocumentId == document.CivilDocumentId);
                document.FiledBy = documentFromFileContent?.FiledBy;
                document.Category = categories[i];
                document.DocumentTypeDescription = descriptions[i];
                document.ImageId = (document.SealedYN == "Y" && isStaff) ? null : document.ImageId;
                document.NextAppearanceDt = document.Appearance?.FirstOrDefault(app => DateTime.TryParse(app?.AppearanceDate, out DateTime appearanceDate) && appearanceDate >= DateTime.Today)?.AppearanceDate;
                document.Appearance = null;
                document.SwornByNm = documentFromFileContent?.SwornByNm;
                document.AffidavitNo = documentFromFileContent?.AffidavitNo;

                foreach (var issue in document.Issue)
                {
                    issue.IssueTypeDesc = issueTypeDescs[issueIdx++];
                }
            }
            _logger.LogInformation("Mapped {DocumentCount} documents with categories and descriptions.", detail.Document.Count);

            // We add in reference documents alongside other documents since JASPER treats them the same
            var referenceDocuments = detail.ReferenceDocument?.Where(refDoc => refDoc != null)?.ToList() ?? [];

            foreach (var refDoc in referenceDocuments)
            {
                var referenceDoc = new CivilDocument
                {
                    Appearance = null,
                    CivilDocumentId = refDoc.ReferenceDocumentId,
                    DocumentTypeCd = refDoc.ReferenceDocumentTypeCd,
                    DocumentTypeDescription = "Reference", // TODO: temporary, requires future module to handle JASPER document category mapping.
                    Category = DocumentCategories.LITIGANT,
                    ImageId = refDoc.ObjectGuid,
                    FiledDt = refDoc.EnterDtm,
                    Issue = [],
                    FiledBy = refDoc.ReferenceDocumentInterest?.Select(p => new ClFiledBy { FiledByName = p.PartyName })?.ToList() ?? []
                };
                documents.Add(referenceDoc);
            }

            return documents;
        }

        private async Task<ICollection<CivilParty>> PopulateDetailParties(
            string fileId,
            ICollection<CivilParty> parties,
            ICollection<ClParty> courtListParties)
        {
            var pcssFileDetail = await GetPcssCivilFileDetailAsync(fileId);

            //Populate extra fields for party.
            foreach (var party in parties)
            {
                if (pcssFileDetail != null)
                {
                    party.Counsel = PopulatePartyCounsel(party, pcssFileDetail);
                }

                var courtListParty = courtListParties.FirstOrDefault(clp => clp.PartyId == party.PartyId);
                if (courtListParty != null)
                {
                    party.BirthDate = courtListParty.BirthDate;
                    party.Aliases = [.. courtListParty.PartyName.Where(p => p.NameTypeCd != "CUR")];
                }
            }

            var roleTypeDescTasks = parties.Select(p => _lookupService.GetCivilRoleTypeDescription(p.RoleTypeCd)).ToList();
            var roleTypeDescs = await Task.WhenAll(roleTypeDescTasks);

            for (int i = 0; i < parties.Count; i++)
            {
                parties.ElementAt(i).RoleTypeDescription = roleTypeDescs[i];
            }

            return parties;
        }

        private async Task<ICollection<CivilHearingRestriction>> PopulateDetailHearingRestrictions(ICollection<CvfcHearingRestriction2> hearingRestrictions)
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

            var restrictionTypeOrder = new List<CvfcHearingRestriction2HearingRestrictionTypeCd>
            {
                CvfcHearingRestriction2HearingRestrictionTypeCd.S,
                CvfcHearingRestriction2HearingRestrictionTypeCd.G,
                CvfcHearingRestriction2HearingRestrictionTypeCd.A,
                CvfcHearingRestriction2HearingRestrictionTypeCd.D,
            };

            var civilHearingRestrictions = _mapper.Map<ICollection<CivilHearingRestriction>>(
                hearingRestrictions.Where(r => includeAssigned
                    || r.HearingRestrictionTypeCd != CvfcHearingRestriction2HearingRestrictionTypeCd.G)
                .OrderBy(r => restrictionTypeOrder.IndexOf(r.HearingRestrictionTypeCd))
                .ThenBy(r => r.AdjFullNm));
            // Build a list of tasks for hearing restriction descriptions
            var hearingRestrictionDescTasks = civilHearingRestrictions
                .Select(h => _lookupService.GetHearingRestrictionDescription(h.HearingRestrictionTypeCd.ToString()));

            var hearingRestrictionDescs = await Task.WhenAll(hearingRestrictionDescTasks);

            int idx = 0;
            foreach (var hearing in civilHearingRestrictions)
            {
                hearing.HearingRestrictionTypeDsc = hearingRestrictionDescs[idx++];
            }
            return civilHearingRestrictions;
        }

        private static List<CvfcCounsel> PopulatePartyCounsel(CivilParty party, PCSSCommon.Models.CivilFileDetail pcssCivilFileDetail)
        {
            var pcssParty = pcssCivilFileDetail?
                .Party?
                .FirstOrDefault(p => p.PartyId == party.PartyId);
            if (pcssParty == null)
            {
                return [];
            }

            // Mirrors PCSS's logic for determining counsel name. JC's counsel is inaccurate, which can mislead users.
            if (CounselNameDescriptor.IsSelfRepresented(pcssParty.SelfRepresentedYn))
            {
                return [new CvfcCounsel { FullNm = CounselNameDescriptor.SELF_REPRESENTED }];
            }

            if (pcssParty.Counsel is { } pcssCounsel)
            {
                var fullNm = CounselNameDescriptor.FullName(pcssCounsel);

                return string.IsNullOrWhiteSpace(fullNm)
                    ? []
                    : [new CvfcCounsel { FullNm = fullNm }];
            }

            if (pcssParty.CeisCounsel is { } ceisCounsel)
            {
                return [.. ceisCounsel
                    .Where(c => c != null
                        && !string.IsNullOrWhiteSpace(c.FullNm))
                    .Select(c => new CvfcCounsel { FullNm = $"CEIS: {c.FullNm}" })];
            }

            return [];
        }

        private async Task<PCSSCommon.Models.CivilFileDetail> GetPcssCivilFileDetailAsync(string fileId)
        {
            if (!double.TryParse(fileId, out double physicalFileId))
            {
                return null;
            }
            async Task<PCSSCommon.Models.CivilFileDetail> PcssCivilFileDetailAsync() => await _pcssFileDetailClient.GetCivilFileDetailAsync(physicalFileId);
            return await _cache.GetOrAddAsync($"{nameof(PcssCivilFileDetailAsync)}-{physicalFileId}", PcssCivilFileDetailAsync);
        }

        #endregion Civil Details

        #region Civil Appearance Details

        private async Task<ICollection<CivilAppearanceMethod>> PopulateAppearanceMethods(ICollection<JCCommon.Clients.FileServices.CivilAppearanceMethod> baseAppearanceMethods)
        {
            var appearanceMethods = _mapper.Map<ICollection<CivilAppearanceMethod>>(baseAppearanceMethods);
            var tasks = new List<Task>();
            foreach (var appearanceMethod in appearanceMethods)
            {
                tasks.Add(Task.Run(async () =>
                {
                    appearanceMethod.AppearanceMethodDesc = await _lookupService.GetCivilAssetsDescription(appearanceMethod.AppearanceMethodCd);
                    appearanceMethod.RoleTypeDesc = await _lookupService.GetCivilRoleTypeDescription(appearanceMethod.RoleTypeCd);
                }));
            }

            await Task.WhenAll(tasks);
            return appearanceMethods;
        }

        /// <summary>
        /// This is mostly based off of getAppearanceCivilParty and expands by court list and FileContent.
        /// </summary>
        private async Task<ICollection<CivilAppearanceDetailParty>> PopulateDetailedAppearancePartiesAsync(ICollection<CivilAppearanceParty> parties,
            ICollection<ClParty> courtListParties)
        {
            var resultParties = new List<CivilAppearanceDetailParty>();
            var tasks = new List<Task>();
            foreach (var partyGroup in parties.GroupBy(a => a.PartyId))
            {
                //Map over our primary values from party group.
                var party = _mapper.Map<CivilAppearanceDetailParty>(partyGroup.First());

                //Get our roles from getAppearanceCivilParty. These should essentially be the same.
                tasks.Add(Task.Run(async () =>
                {
                    party.PartyRole = await partyGroup.Select(async pg => new ClPartyRole
                    {
                        RoleTypeCd = pg.PartyRoleTypeCd,
                        RoleTypeDsc = await _lookupService.GetCivilRoleTypeDescription(pg.PartyRoleTypeCd)
                    }).WhenAll();
                }));

                var courtListParty = courtListParties?.FirstOrDefault(clp => clp.PartyId == partyGroup.Key);
                if (courtListParty != null)
                {
                    party.Counsel = _mapper.Map<ICollection<CivilCounsel>>(courtListParty.Counsel);
                }

                resultParties.Add(party);
            }
            await Task.WhenAll(tasks);
            return resultParties;
        }

        private async Task<IEnumerable<CivilAppearanceDocument>> PopulateDetailedAppearanceDocuments(List<CvfcDocument3> fileDetailDocuments, bool isVcUser)
        {
            var documents = _mapper.Map<IEnumerable<CivilAppearanceDocument>>(fileDetailDocuments).ToList();
            documents = [.. documents.Where(doc => !isVcUser || !_filterOutDocumentTypes.Contains(doc.DocumentTypeCd))];

            if (documents.Count == 0)
                return documents;

            var uniqueDocumentTypeCds = documents.Select(d => d.DocumentTypeCd).Where(cd => !string.IsNullOrEmpty(cd)).Distinct();
            var categoryTasks = uniqueDocumentTypeCds.Select(async cd => new { Code = cd, Category = await _lookupService.GetDocumentCategory(cd) });
            var descriptionTasks = uniqueDocumentTypeCds.Select(async cd => new { Code = cd, Description = await _lookupService.GetDocumentDescriptionAsync(cd) });
            var categoryResults = await Task.WhenAll(categoryTasks);
            var descriptionResults = await Task.WhenAll(descriptionTasks);
            var categoryLookup = categoryResults.Where(r => !string.IsNullOrEmpty(r.Code)).ToDictionary(r => r.Code, r => r.Category ?? "");
            var descriptionLookup = descriptionResults.Where(r => !string.IsNullOrEmpty(r.Code)).ToDictionary(r => r.Code, r => r.Description ?? "");

            // Apply the results to each document
            foreach (var document in documents)
            {
                document.Category = !string.IsNullOrEmpty(document.DocumentTypeCd)
                    ? categoryLookup.GetValueOrDefault(document.DocumentTypeCd, "")
                    : "";
                document.DocumentTypeDescription = !string.IsNullOrEmpty(document.DocumentTypeCd)
                    ? descriptionLookup.GetValueOrDefault(document.DocumentTypeCd, "")
                    : "";
                document.ImageId = document.SealedYN != "N" ? null : document.ImageId;
            }

            return documents;
        }

        #endregion Civil Appearance Details

        #endregion Helpers
    }
}
