using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using LazyCache;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Serialization;
using PCSSCommon.Clients.ReportServices;
using PCSSCommon.Clients.SearchDateServices;
using Scv.Core.ContractResolver;
using Scv.Core.Helpers;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Models.Civil.CourtList;
using Scv.Models.CourtList;
using Scv.Models.Criminal.CourtList;
using Scv.Models.Criminal.Detail;
using JasperRole = Scv.Db.Models.Role;

namespace Scv.Api.Services
{
    public class CourtListService
    {
        #region Variables

        private readonly ILogger<CourtListService> _logger;
        private readonly FileServicesClient _filesClient;
        private readonly LookupService _lookupService;
        private readonly LocationService _locationService;
        private readonly SearchDateClient _searchDateClient;
        private readonly ReportServicesClient _reportServiceClient;
        private readonly IAppCache _cache;
        private readonly int _cacheDurationSeconds;
        private readonly ClaimsPrincipal _user;
        private readonly IPcssConfigService _pcssConfigService;
        private readonly IMapper _mapper;
        private readonly string _applicationCode;
        private readonly string _requestAgencyIdentifierId;
        private readonly string _requestPartId;

        private DateTimeOffset CacheExpiresAt => DateTimeOffset.UtcNow.AddSeconds(_cacheDurationSeconds);

        #endregion Variables

        #region Constructor

        public CourtListService(
            IConfiguration configuration,
            ILogger<CourtListService> logger,
            FileServicesClient filesClient,
            IMapper mapper,
            LookupService lookupService,
            LocationService locationService,
            SearchDateClient searchDateClient,
            ReportServicesClient reportServiceClient,
            IAppCache cache,
            ClaimsPrincipal user,
            IPcssConfigService pcssConfigService)
        {
            _logger = logger;
            _filesClient = filesClient;
            _filesClient.JsonSerializerSettings.ContractResolver = new SafeContractResolver { NamingStrategy = new CamelCaseNamingStrategy() };
            _cache = cache;
            _user = user;
            _pcssConfigService = pcssConfigService;
            _cacheDurationSeconds = int.Parse(configuration.GetNonEmptyValue("Caching:FileExpiryMinutes")) * 60;
            _mapper = mapper;

            _lookupService = lookupService;
            _locationService = locationService;
            _searchDateClient = searchDateClient;
            _reportServiceClient = reportServiceClient;
            _applicationCode = configuration.GetNonEmptyValue("Request:ApplicationCd");
            _requestAgencyIdentifierId = user?.AgencyCode() ?? configuration.GetNonEmptyValue("Request:AgencyIdentifierId");
            _requestPartId = user?.ParticipantId() ?? configuration.GetNonEmptyValue("Request:PartId");

        }

        #endregion Constructor

        public async Task<Scv.Models.CourtList.CourtList> CourtListAsync(string agencyId, string roomCode, DateTime proceeding, string divisionCode, string fileNumber, string courtLevelCode)
        {
            var proceedingDateString = proceeding.ToString("yyyy-MM-dd");
            var agencyCode = await _locationService.GetLocationCodeFromId(agencyId);

            async Task<JCCommon.Clients.FileServices.CourtList> CourtList() => await _filesClient.FilesCourtlistAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, agencyId, roomCode, proceedingDateString, divisionCode, fileNumber);
            async Task<CourtCalendarDetailByDay> CourtCalendarDetailByDay() =>
                await _filesClient.FilesCourtCalendarDetailsByDayAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, agencyCode,
                    proceeding.ToString("yyyy-MM-dd HH:mm:ss.f"), roomCode);

            var courtCalendarDetailsTask = _cache.GetOrAdd($"CourtCalendarDetails-{agencyId}-{roomCode}-{proceedingDateString}-{fileNumber}-{_requestAgencyIdentifierId}",
                    CourtCalendarDetailByDay, CacheExpiresAt);
            var originalCourtListTask = _cache.GetOrAddAsync($"CourtList-{agencyId}-{roomCode}-{proceedingDateString}-{fileNumber}-{_requestAgencyIdentifierId}", CourtList, CacheExpiresAt);

            //Query by courtCalendarDetails, because it returns quite a bit faster than the courtList.
            var courtCalendarDetails = await courtCalendarDetailsTask;
            if (courtCalendarDetails.ResponseCd != "0")
                _logger.LogInformation("Court calendar details returned responseCd != 0");

            ValidUserHelper.CheckIfValidUser(courtCalendarDetails.ResponseMessageTxt);

            var civilCourtCalendarAppearances = courtCalendarDetails?.Appearance
                .WhereToList(app => app.CourtDivisionCd == CourtCalendarDetailAppearanceCourtDivisionCd.I);
            var criminalCourtCalendarAppearances = courtCalendarDetails?.Appearance
                .WhereToList(app => app.CourtDivisionCd == CourtCalendarDetailAppearanceCourtDivisionCd.R);

            var civilFileIds = civilCourtCalendarAppearances.SelectToList(ccl => ccl.PhysicalFileId);
            var criminalFileIds = criminalCourtCalendarAppearances.SelectToList(ccl => ccl.MdocJustinNo);

            if (civilFileIds.Count == 0 && criminalFileIds.Count == 0)
                return new Scv.Models.CourtList.CourtList();

            //Start file details tasks.
            var civilFileDetailTasks = CivilFileDetailTasks(civilFileIds);
            var criminalFileDetailTasks = CriminalFileDetailTasks(criminalFileIds);

            //Start appearances tasks.
            var civilAppearanceTasks = CivilAppearancesTasks(proceeding, civilFileIds);
            var criminalAppearanceTasks = CriminalAppearancesTasks(proceeding, criminalFileIds);

            //Await our asynchronous requests.
            var civilFileDetails = (await civilFileDetailTasks.WhenAll()).ToList();
            var criminalFileDetails = (await criminalFileDetailTasks.WhenAll()).ToList();
            var civilAppearances = (await civilAppearanceTasks.WhenAll()).ToList();
            var criminalAppearances = (await criminalAppearanceTasks.WhenAll()).ToList();
            var originalCourtList = await originalCourtListTask;

            //Note, there is test data that doesn't have a CourtList, but may have CourtCalendarDetails. 
            //If this is the case with real data, or becomes an issue with testing, I'll have to 
            //create a blank courtList object and overlay CourtCalendarDetails on top of it.
            //Some overlap happens already, but some of the fields aren't passed over (they already exist in CourtList). 
            //PCSS for example isn't aware of CourtList, it only uses CourtCalendarDetails where as SCV uses the CourtList + CourtCalendarDetails. 
            var courtList = _mapper.Map<Scv.Models.CourtList.CourtList>(originalCourtList);

            courtList.CivilCourtList = await PopulateCivilCourtListFromFileDetails(courtList.CivilCourtList, civilFileDetails);
            courtList.CriminalCourtList = await PopulateCriminalCourtListFromFileDetails(courtList.CriminalCourtList, criminalFileDetails);

            //Filter by court level.
            courtList.CivilCourtList = courtList.CivilCourtList.WhereToList(cl => cl.CourtLevelCd == courtLevelCode);
            courtList.CriminalCourtList = courtList.CriminalCourtList.WhereToList(cl => cl.CourtLevelCd == courtLevelCode);

            courtList.CivilCourtList = await PopulateCivilCourtListFromAppearances(courtList.CivilCourtList, civilAppearances);
            courtList.CriminalCourtList = await PopulateCriminalCourtListFromAppearances(courtList.CriminalCourtList, criminalAppearances);

            courtList.CivilCourtList = PopulateCivilCourtListFromCourtCalendarDetails(courtList.CivilCourtList, civilCourtCalendarAppearances);
            courtList.CriminalCourtList = PopulateCriminalCourtListFromCourtCalendarDetails(courtList.CriminalCourtList, criminalCourtCalendarAppearances);

            return courtList;
        }

        public async virtual Task<(Stream, string)> GenerateReportAsync(CourtListReportRequest request)
        {
            return await _reportServiceClient.GetCourtListReportAsync(
                request.CourtDivision,
                request.Date.GetValueOrDefault(),
                request.LocationId.GetValueOrDefault(),
                request.CourtClass,
                request.RoomCode,
                request.AdditionsList,
                request.ReportType);
        }

        public virtual async Task<OperationResult<PCSSCommon.Models.ActivityClassUsage.ActivityAppearanceResultsCollection>> GetCourtListAsync(
            DateTime proceeding,
            int judgeId,
            string agencyId = null,
            string roomCode = null)
        {
            try
            {
                var today = BcTimeZone.Today;
                var lookAheadWindow = await _pcssConfigService.GetLookAheadWindowAsync(today, agencyId);
                var isOutsideLookAheadWindow = proceeding.Date > today.AddDays(lookAheadWindow);
                if (!_user.HasRoles([JasperRole.ADMIN]) && isOutsideLookAheadWindow)
                {
                    return OperationResult<PCSSCommon.Models.ActivityClassUsage.ActivityAppearanceResultsCollection>.Failure(
                        "The court list is not available at this time.");
                }

                var result = (agencyId == null && roomCode == null)
                    ? await this.GetJudgeCourtListAppearances(judgeId, proceeding)
                    : await this.GetCourtListAppearances(agencyId, judgeId, roomCode, proceeding);

                return OperationResult<PCSSCommon.Models.ActivityClassUsage.ActivityAppearanceResultsCollection>.Success(result);
            }
            catch (Exception ex)
            {
                var safeAgencyId = agencyId?.Replace("\r", string.Empty).Replace("\n", string.Empty);
                var safeRoomCode = roomCode?.Replace("\r", string.Empty).Replace("\n", string.Empty);
                _logger.LogError(ex, "Error retrieving court list appearances for JudgeId: {JudgeId}, AgencyId: {AgencyId}, RoomCode: {RoomCode}, Proceeding: {Proceeding}",
                    judgeId, safeAgencyId, safeRoomCode, proceeding);
                return OperationResult<PCSSCommon.Models.ActivityClassUsage.ActivityAppearanceResultsCollection>.Failure("Something went wrong when retrieving court list appearances.");
            }
        }

        public virtual async Task<PCSSCommon.Models.ActivityClassUsage.ActivityAppearanceResultsCollection> GetCourtListAppearances(string locationId, int judgeId, string roomCode, DateTime date)
        {
            var results = await _searchDateClient.GetCourtListAppearancesAsync(int.Parse(locationId), date.ToString("dd-MMM-yyyy"), judgeId, roomCode, null);
            return results;
        }

        public virtual async Task<PCSSCommon.Models.ActivityClassUsage.ActivityAppearanceResultsCollection> GetJudgeCourtListAppearances(int judgeId, DateTime date)
        {
            var results = await _searchDateClient.GetJudgeCourtListAppearancesAsync(judgeId, date.ToString("dd-MMM-yyyy"));
            if (results?.Items is null)
            {
                return results;
            }

            var filteredItems = new List<PCSSCommon.Models.ActivityClassUsage.ActivityAppearanceResults>();

            foreach (var item in results.Items)
            {
                // Find a matching judgeId in the adjudicator details
                var adjudicator = item.CourtRoomDetails
                    ?.SelectMany(crd => crd.AdjudicatorDetails)
                    .FirstOrDefault(ad => ad.AdjudicatorId == judgeId);
                if (adjudicator == null)
                {
                    continue;
                }

                // Filter CourtActivityDetails for the judge's session (AM/PM)
                item.CourtActivityDetails = item.CourtActivityDetails
                    ?.Where(cad => cad.CourtSittingCd == adjudicator.AmPm)
                    .ToArray() ?? [];

                // Filter adjudicator details to only include the matching judge
                foreach (var courtRoom in item.CourtRoomDetails)
                {
                    courtRoom.AdjudicatorDetails = [.. courtRoom.AdjudicatorDetails.Where(adjud => adjud.AdjudicatorId == judgeId)];
                }

                // Filter matching appearances for the judge's session (AM/PM)
                item.Appearances = item.Appearances
                    ?.Where(app => app.AppearanceTm.EndsWith(adjudicator.AmPm))
                    .ToArray() ?? [];

                filteredItems.Add(item);
            }

            results.Items = [.. filteredItems];
            return results;
        }

        #region Helpers

        #region Fetching Methods

        #region Civil
        private List<Task<CivilFileDetailResponse>> CivilFileDetailTasks(List<string> fileIds)
        {
            var fileDetailTasks = new List<Task<CivilFileDetailResponse>>();
            foreach (var fileId in fileIds)
            {
                async Task<CivilFileDetailResponse> FileDetails() => await _filesClient.FilesCivilGetAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, fileId);
                fileDetailTasks.Add(_cache.GetOrAddAsync($"CivilFileDetail-{fileId}-{_requestAgencyIdentifierId}", FileDetails, CacheExpiresAt));
            }

            return fileDetailTasks;
        }

        private List<Task<CivilFileAppearancesResponse>> CivilAppearancesTasks(DateTime? proceeding, List<string> fileIds)
        {
            var targetDateInPast = BcTimeZone.Now > proceeding;
            var lookForPastAppearances = targetDateInPast ? HistoryYN.Y : HistoryYN.N;
            var lookForFutureAppearances = targetDateInPast ? FutureYN.N : FutureYN.Y;

            var appearanceTasks = new List<Task<CivilFileAppearancesResponse>>();
            foreach (var fileId in fileIds)
            {
                async Task<CivilFileAppearancesResponse> Appearances() => await _filesClient.FilesCivilAppearancesAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, lookForFutureAppearances,
                    lookForPastAppearances, fileId);
                appearanceTasks.Add(_cache.GetOrAddAsync($"CivilAppearances-{fileId}-InPast-{targetDateInPast}-{_requestAgencyIdentifierId}", Appearances, CacheExpiresAt));
            }

            return appearanceTasks;
        }

        #endregion Civil

        #region Criminal 
        private List<Task<CriminalFileDetailResponse>> CriminalFileDetailTasks(List<string> fileIds)
        {
            var fileDetailTasks = new List<Task<CriminalFileDetailResponse>>();
            foreach (var fileId in fileIds)
            {
                async Task<CriminalFileDetailResponse> FileDetails() =>
                    await _filesClient.FilesCriminalGetAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode,
                        fileId);
                fileDetailTasks.Add(_cache.GetOrAddAsync($"CriminalFileDetail-{fileId}-{_requestAgencyIdentifierId}", FileDetails, CacheExpiresAt));
            }

            return fileDetailTasks;
        }

        private List<Task<CriminalFileAppearancesResponse>> CriminalAppearancesTasks(DateTime? proceeding, List<string> fileIds)
        {
            var targetDateInPast = BcTimeZone.Now > proceeding;
            var lookForPastAppearances = targetDateInPast ? HistoryYN.Y : HistoryYN.N;
            var lookForFutureAppearances = targetDateInPast ? FutureYN.N : FutureYN.Y;

            var appearanceTasks = new List<Task<CriminalFileAppearancesResponse>>();
            foreach (var fileId in fileIds)
            {
                async Task<CriminalFileAppearancesResponse> Appearances() => await _filesClient.FilesCriminalAppearancesAsync(
                    _requestAgencyIdentifierId, _requestPartId, _applicationCode, lookForFutureAppearances,
                    lookForPastAppearances, fileId);
                appearanceTasks.Add(_cache.GetOrAddAsync($"CriminalAppearances-{fileId}-InPast-{targetDateInPast}-{_requestAgencyIdentifierId}", Appearances, CacheExpiresAt));
            }

            return appearanceTasks;
        }
        #endregion Criminal

        #endregion Fetching Methods

        #region Populating Methods

        #region Civil
        private async Task<ICollection<CivilCourtList>> PopulateCivilCourtListFromFileDetails(ICollection<CivilCourtList> courtList, ICollection<CivilFileDetailResponse> fileDetails)
        {
            foreach (var courtListFile in courtList)
            {
                var fileId = courtListFile.PhysicalFile.PhysicalFileID;
                var fileDetail = fileDetails.FirstOrDefault(x => x.PhysicalFileId == fileId);
                courtListFile.ActivityClassCd = await _lookupService.GetActivityClassCdLong(fileDetail?.CourtClassCd.ToString());
                courtListFile.ActivityClassDesc = await _lookupService.GetActivityClassCdShort(fileDetail?.CourtClassCd.ToString());
                //Some lookups have LongDesc and ShortDesc the same. 
                if (courtListFile.ActivityClassCd == courtListFile.ActivityClassDesc)
                    courtListFile.ActivityClassCd = fileDetail?.CourtClassCd.ToString();

                courtListFile.CfcsaFile = fileDetail?.CfcsaFileYN == "Y";

                foreach (var hearingRestriction in courtListFile.HearingRestriction)
                {
                    hearingRestriction.HearingRestrictionTypeDesc = await _lookupService.GetHearingRestrictionDescription(hearingRestriction.HearingRestrictiontype);
                }
                courtListFile.Document = await PopulateCivilDocuments(courtListFile.Document);
            }

            return courtList;
        }
        private async Task<ICollection<CivilCourtList>> PopulateCivilCourtListFromAppearances(ICollection<CivilCourtList> courtList, ICollection<CivilFileAppearancesResponse> civilAppearances)
        {
            foreach (var courtListFile in courtList)
            {
                var targetAppearanceResponse = civilAppearances.FirstOrDefault(ca => ca.ApprDetail.Any(ad => ad.AppearanceId == courtListFile.AppearanceId));
                var targetAppearance = targetAppearanceResponse?.ApprDetail.FirstOrDefault(ad => ad.AppearanceId == courtListFile.AppearanceId);
                if (targetAppearance != null)
                {
                    courtListFile.AppearanceReasonCd = targetAppearance?.AppearanceReasonCd;
                    courtListFile.AppearanceReasonDesc =
                        await _lookupService.GetCivilAppearanceReasonsDescription(targetAppearance?.AppearanceReasonCd);

                    courtListFile.AppearanceStatusCd = targetAppearance?.AppearanceStatusCd.ToString();
                    courtListFile.JudgeInitials = targetAppearance.JudgeInitials;
                    courtListFile.EstimatedTimeHour = targetAppearance.EstimatedTimeHour?.ReturnNullIfEmpty();
                    courtListFile.EstimatedTimeMin = targetAppearance.EstimatedTimeMin?.ReturnNullIfEmpty();
                }
            }

            return courtList;
        }


        private async Task<ICollection<CivilClDocument>> PopulateCivilDocuments(ICollection<CivilClDocument> documents)
        {
            foreach (var document in documents)
            {
                document.Category = await _lookupService.GetDocumentCategory(document.DocumentTypeCd);
            }
            return documents;
        }


        private ICollection<CivilCourtList> PopulateCivilCourtListFromCourtCalendarDetails(ICollection<CivilCourtList> courtList,
            ICollection<CourtCalendarDetailAppearance> courtCalendarDetailAppearances)
        {
            foreach (var courtListFile in courtList)
            {
                var courtCalendarDetailAppearance = courtCalendarDetailAppearances.FirstOrDefault(cda => cda.AppearanceId == courtListFile.AppearanceId);
                courtListFile.Video = courtCalendarDetailAppearance?.VideoYn == CourtCalendarDetailAppearanceVideoYn.Y;
                courtListFile.RemoteVideo = courtCalendarDetailAppearance?.RemoteVideoYn == CourtCalendarDetailAppearanceRemoteVideoYn.Y;
                courtListFile.StyleOfCause = courtCalendarDetailAppearance?.StyleOfCause;
            }

            return courtList;
        }
        #endregion

        #region Criminal

        private async Task<ICollection<CriminalCourtList>> PopulateCriminalCourtListFromFileDetails(ICollection<CriminalCourtList> courtList,
        ICollection<CriminalFileDetailResponse> fileDetails)
        {
            foreach (var courtListFile in courtList)
            {
                var fileDetail = fileDetails.FirstOrDefault(x => x.JustinNo == courtListFile.FileInformation.MdocJustinNo);
                courtListFile.ActivityClassCd = await _lookupService.GetActivityClassCdLong(fileDetail?.CourtClassCd.ToString());
                courtListFile.ActivityClassDesc = await _lookupService.GetActivityClassCdShort(fileDetail?.CourtClassCd.ToString());
                //Some lookups have LongDesc and ShortDesc the same. 
                if (courtListFile.ActivityClassCd == courtListFile.ActivityClassDesc)
                    courtListFile.ActivityClassCd = fileDetail?.CourtClassCd.ToString();
                courtListFile.Crown = PopulateCrown(fileDetail);
                //courtListFile.TrialRemark = fileDetail?.TrialRemark; This hide Crown Notes to JCM.
                //courtListFile.TrialRemarkTxt = fileDetail?.TrialRemarkTxt;
                var participant = fileDetail?.Participant.FirstOrDefault(p => p.PartId == courtListFile.FileInformation.PartId);
                if (participant != null)
                {
                    courtListFile.InCustody = participant.InCustodyYN.HasValue && participant.InCustodyYN == CriminalParticipantInCustodyYN.Y;
                    courtListFile.Detained = participant.DetainedYN.HasValue && participant.DetainedYN == CriminalParticipantDetainedYN.Y;
                }

                foreach (var hearingRestriction in courtListFile.HearingRestriction)
                {
                    hearingRestriction.HearingRestrictionTypeDesc = await _lookupService.GetHearingRestrictionDescription(hearingRestriction.HearingRestrictiontype);
                }
                courtListFile.CourtLevelCd = fileDetail.CourtLevelCd.ToString();
            }

            return courtList;
        }

        private async Task<ICollection<CriminalCourtList>> PopulateCriminalCourtListFromAppearances(ICollection<CriminalCourtList> courtList, ICollection<CriminalFileAppearancesResponse> criminalAppearances)
        {
            foreach (var courtListFile in courtList)
            {
                var targetAppearanceResponse = criminalAppearances.FirstOrDefault(ca =>
                    ca.ApprDetail.Any(ad => ad.AppearanceId == courtListFile.CriminalAppearanceID));
                var targetAppearance =
                    targetAppearanceResponse?.ApprDetail.FirstOrDefault(ad => ad.AppearanceId == courtListFile.CriminalAppearanceID);
                if (targetAppearance != null)
                {
                    courtListFile.AppearanceReasonCd = targetAppearance?.AppearanceReasonCd;
                    courtListFile.AppearanceReasonDesc = await _lookupService.GetCriminalAppearanceReasonsDescription(targetAppearance?.AppearanceReasonCd);
                    courtListFile.AppearanceStatusCd = targetAppearance?.AppearanceStatusCd.ToString();
                    //courtListFile.OutOfTownJudge = targetAppearance.OutOfTownJudgeTxt;
                    //courtListFile.SecurityRestriction = targetAppearance.SecurityRestrictionTxt;
                    //courtListFile.SupplementalEquipment = targetAppearance.SupplementalEquipmentTxt;
                    courtListFile.JudgeInitials = targetAppearance.JudgeInitials;
                    courtListFile.EstimatedTimeHour = targetAppearance.EstimatedTimeHour?.ReturnNullIfEmpty();
                    courtListFile.EstimatedTimeMin = targetAppearance.EstimatedTimeMin?.ReturnNullIfEmpty();
                }
            }

            return courtList;
        }

        private ICollection<CrownWitness> PopulateCrown(CriminalFileDetailResponse fileDetail)
        {
            if (fileDetail == null)
                return null;

            var crown =
                _mapper.Map<ICollection<CrownWitness>>(fileDetail.Witness.Where(w => w.RoleTypeCd == CriminalWitnessRoleTypeCd.CRN)
                    .ToList());
            foreach (var crownWitness in crown)
            {
                crownWitness.Assigned = crownWitness.IsAssigned(fileDetail.AssignedPartNm);
            }

            return crown;
        }

        private ICollection<CriminalCourtList> PopulateCriminalCourtListFromCourtCalendarDetails(ICollection<CriminalCourtList> courtList,
            ICollection<CourtCalendarDetailAppearance> courtCalendarDetailAppearances)
        {
            foreach (var courtListFile in courtList)
            {
                var courtCalendarDetailAppearance = courtCalendarDetailAppearances.FirstOrDefault(cda => cda.ApprId == courtListFile.CriminalAppearanceID);
                courtListFile.Video = courtCalendarDetailAppearance?.VideoYn == CourtCalendarDetailAppearanceVideoYn.Y;
                courtListFile.RemoteVideo = courtCalendarDetailAppearance?.RemoteVideoYn == CourtCalendarDetailAppearanceRemoteVideoYn.Y;
                courtListFile.CaseAgeDaysNumber = courtCalendarDetailAppearance?.CaseAgeDays;
                courtListFile.AdjudicatorNm = courtCalendarDetailAppearance?.AdjudicatorNm;
                courtListFile.StyleOfCause = courtCalendarDetailAppearance?.StyleOfCause;
            }

            return courtList;
        }

        #endregion

        #endregion

        #endregion Helpers
    }
}
