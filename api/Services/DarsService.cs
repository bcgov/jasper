using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using DARSCommon.Clients.LogNotesServices;
using DARSCommon.Models;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Scv.Api.Models.Dars;
using Scv.Api.Services.Files;
using Scv.Core.Exceptions;
using Scv.Core.Helpers.Extensions;
using Scv.Models.Dars;
using Transcripts = DARSCommon.Clients.TranscriptsServices;

namespace Scv.Api.Services
{
    public interface IDarsService
    {
        Task<DarsClientSearchResult> DarsApiSearch(DateTime date, string agencyIdentifierCd, string courtRoomCd);
        Task<IEnumerable<TranscriptDocument>> GetCompletedDocuments(string physicalFileId, string mdocJustinNo, bool returnChildRecords);
        Task<IReadOnlySet<(int OrderId, int DocumentId)>> GetAuthorizedBinderTranscriptIds(
            string physicalFileId, IReadOnlySet<(int OrderId, int DocumentId)> selectedTranscripts);
        Task<IReadOnlySet<(int OrderId, int DocumentId)>> GetBinderTranscriptIdsForDeletion(string physicalFileId);
        Task AuthorizeTranscriptAttachmentAsync(string orderId, string documentId);
    }

    public class DarsService(
        IConfiguration configuration,
        ILogger<DarsService> logger,
        LogNotesServicesClient logNotesServicesClient,
        DARSCommon.Clients.TranscriptsServices.TranscriptsServicesClient transcriptsServicesClient,
        IMapper mapper) : IDarsService
    {

        #region Variables
        private readonly string _logsheetBaseUrl = configuration.GetNonEmptyValue("DARS:LogsheetUrl");

        #endregion Variables

        public async Task<DarsClientSearchResult> DarsApiSearch(DateTime date, string agencyIdentifierCd, string courtRoomCd)
        {
            logger.LogInformation("DarsApiSearch called for AgencyIdentifierCd: {AgencyIdentifierCd}, CourtRoomCd: {CourtRoomCd}, Date: {Date}", agencyIdentifierCd, courtRoomCd, date.ToString("yyyy-MM-dd"));

            if (agencyIdentifierCd == null)
            {
                logger.LogWarning("Location not found for AgencyIdentifierCd: {AgencyIdentifierCd}", agencyIdentifierCd);
                return new DarsClientSearchResult() { Results = [], Cookies = [] };
            }

            if (!int.TryParse(agencyIdentifierCd, out var agencyIdentifier))
            {
                logger.LogWarning("Unable to parse agencyIdentifierCd '{AgencyIdentifierCd}'", agencyIdentifierCd);
                return new DarsClientSearchResult() { Results = [], Cookies = [] };
            }

            var darsResult = await logNotesServicesClient.GetBaseAsync(room: courtRoomCd, datetime: date, location: agencyIdentifier, region: "all");
            logger.LogInformation("DarsApiSearch returned {ResultCount} results for AgencyIdentifier: {AgencyIdentifier}, CourtRoomCd: {CourtRoomCd}, Date: {Date}",
                darsResult?.Result?.Count ?? 0, agencyIdentifier, courtRoomCd, date.ToString("yyyy-MM-dd"));

            var mappedResults = mapper.Map<IEnumerable<DarsSearchResults>>(darsResult?.Result).ToList();

            // Use LINQ's Select to append the base URL to each result's Url property
            var resultsWithUrl = mappedResults
                .Select(result =>
                {
                    if (!string.IsNullOrWhiteSpace(result.Url) && !string.IsNullOrWhiteSpace(_logsheetBaseUrl))
                    {
                        result.Url = $"{_logsheetBaseUrl.TrimEnd('/')}/{result.Url.TrimStart('/')}";
                    }
                    return result;
                })
                .ToList();

            var darsResultsPerRoom = GetResultPerRoom(resultsWithUrl);
            List<SetCookieHeaderValue> cookies = [];

            if (darsResult?.Headers.TryGetValue("Set-Cookie", out var setCookieValues) == true)
            {
                cookies = ConvertSetCookieHeadersToCookieHeaderValues(setCookieValues);
                logger.LogDebug("Received {CookieCount} cookies from DARS API", cookies.Count);
            }


            return new DarsClientSearchResult() { Results = darsResultsPerRoom, Cookies = cookies };
        }

        // only return result for each room, preferring CCD json, then FLS, then CCD html.
        // Note: multiple logsheets should be returned if there are multiple (FLS only) logsheets. CODE ORIGINALLY FROM PCSS.
        private static List<DarsSearchResults> GetResultPerRoom(List<DarsSearchResults> allResults)
        {
            var resultsForRoom = allResults.GroupBy(result => result.CourtRoomCd);
            List<DarsSearchResults> filteredResults = [];
            foreach (IGrouping<string, DarsSearchResults> roomResults in resultsForRoom)
            {
                var actualResult = roomResults.FirstOrDefault(roomResult => roomResult.FileName != null && roomResult.FileName.Contains("json", StringComparison.InvariantCultureIgnoreCase));
                if (actualResult != null)
                {
                    filteredResults.Add(actualResult);
                }
                var flsResults = roomResults.Where(roomResult => roomResult.FileName != null && roomResult.FileName.Contains("fls", StringComparison.InvariantCultureIgnoreCase)).ToList();
                if (flsResults.Count >= 1)
                {
                    filteredResults.AddRange(flsResults);
                    continue;
                }
                if (actualResult == null)
                {
                    filteredResults.Add(roomResults.FirstOrDefault());
                }

            }
            return filteredResults;
        }

        private static List<SetCookieHeaderValue> ConvertSetCookieHeadersToCookieHeaderValues(IEnumerable<string> setCookieHeaders)
        {
            var cookieHeaderValues = new List<SetCookieHeaderValue>();

            foreach (var setCookieHeader in setCookieHeaders)
            {
                if (SetCookieHeaderValue.TryParse(setCookieHeader, out var cookieHeaderValue))
                {
                    cookieHeaderValues.Add(cookieHeaderValue);
                }
            }

            return cookieHeaderValues;
        }

        public async Task<IEnumerable<TranscriptDocument>> GetCompletedDocuments(
            string physicalFileId,
            string mdocJustinNo,
            bool returnChildRecords)
        {
            var documents = await FetchCompletedDocuments(physicalFileId, mdocJustinNo, returnChildRecords);
            if (documents.Count == 0)
                return [];

            var rejected = await CheckCompletedDocumentAccess(documents, physicalFileId, mdocJustinNo);

            var allowed = documents.Where(document => !rejected.ContainsKey(document)).ToList();
            return mapper.Map<IEnumerable<TranscriptDocument>>(allowed) ?? [];
        }

        public async Task<IReadOnlySet<(int OrderId, int DocumentId)>> GetAuthorizedBinderTranscriptIds(
            string physicalFileId, IReadOnlySet<(int OrderId, int DocumentId)> selectedTranscripts)
        {
            var documents = await FetchCompletedDocuments(physicalFileId, null, true);
            var selected = documents.Where(document => document.OrderId.HasValue && document.Id.HasValue &&
                selectedTranscripts.Contains((document.OrderId.Value, document.Id.Value))).ToList();

            var rejected = await CheckCompletedDocumentAccess(selected, physicalFileId, null);
            var failure = rejected.Values.OfType<CourtFileDeniedException>().FirstOrDefault() ?? rejected.Values.FirstOrDefault();
            if (failure != null)
                ExceptionDispatchInfo.Throw(failure);

            return GetTranscriptIds(selected);
        }

        public async Task<IReadOnlySet<(int OrderId, int DocumentId)>> GetBinderTranscriptIdsForDeletion(string physicalFileId) =>
            GetTranscriptIds(await FetchCompletedDocuments(physicalFileId, null, true));

        private static IReadOnlySet<(int OrderId, int DocumentId)> GetTranscriptIds(IEnumerable<Transcripts.Documents> documents) =>
            documents.Where(document => document.OrderId.HasValue && document.Id.HasValue)
                .Select(document => (document.OrderId.Value, document.Id.Value))
                .ToHashSet();

        private async Task<ICollection<Transcripts.Documents>> FetchCompletedDocuments(
            string physicalFileId, string mdocJustinNo, bool returnChildRecords)
        {
            logger.LogInformation(
                "GetCompletedDocuments called - PhysicalFileId: {PhysicalFileId}, MdocJustinNo: {MdocJustinNo}, ReturnChildRecords: {ReturnChildRecords}",
                physicalFileId,
                mdocJustinNo,
                returnChildRecords);

            var result = await transcriptsServicesClient.GetCompletedDocumentsBaseAsync(
                mdocJustinNo: mdocJustinNo,
                physicalFileId: physicalFileId,
                returnchildrecords: returnChildRecords);

            logger.LogInformation(
                "GetCompletedDocuments returned {ResultCount} documents",
                result?.Result?.Count ?? 0);

            return result?.Result ?? [];
        }

        private async Task<Dictionary<Transcripts.Documents, Exception>>
            CheckCompletedDocumentAccess(ICollection<Transcripts.Documents> documents, string physicalFileId, string mdocJustinNo)
        {
            var rejected = new Dictionary<Transcripts.Documents, Exception>();

            foreach (var group in documents.GroupBy(document => document.OrderId))
            {
                string orderId;
                Transcripts.TranscriptsOrdersOrderIdGetOKResponseContent order;
                try
                {
                    orderId = GetRequiredId(group.Key);
                    order = await GetTranscriptOrder(orderId);
                }
                catch (Exception ex) when (ex is NotFoundException or Transcripts.ApiException { StatusCode: 404 })
                {
                    foreach (var document in group)
                        rejected[document] = ex;
                    continue;
                }

                // Honor explicit classification on the requested file when DARS supplies it, even for child orders.
                foreach (var file in order.Files ?? [])
                {
                    var matchesCivilFile = !string.IsNullOrWhiteSpace(physicalFileId) && file.PhysicalFileId == physicalFileId;
                    var matchesCriminalFile = !string.IsNullOrWhiteSpace(mdocJustinNo) && file.MDocJustinNo == mdocJustinNo;
                    if (matchesCivilFile || matchesCriminalFile)
                        CourtFileAccess.EnsureAllowed(CourtFileAccess.ToCourtLevel(file.CourtLevelCd));
                }

                foreach (var document in group)
                {
                    try
                    {
                        var appearances = await GetDocumentAppearances(order, orderId, GetRequiredId(document.Id), document.Appearances);
                        AuthorizeAssociatedFiles(appearances, order.Files);
                    }
                    catch (Exception ex) when (ex is CourtFileDeniedException or NotFoundException or
                        Transcripts.ApiException { StatusCode: 404 })
                    {
                        rejected[document] = ex;
                    }
                }
            }

            return rejected;
        }

        public async Task AuthorizeTranscriptAttachmentAsync(string orderId, string documentId)
        {
            var order = await GetTranscriptOrder(orderId);
            var appearances = await GetDocumentAppearances(order, orderId, documentId);
            if (appearances.Count == 0)
                throw new NotFoundException("Transcript attachment file association was not found.");

            AuthorizeAssociatedFiles(appearances, order.Files);
        }

        private async Task<Transcripts.TranscriptsOrdersOrderIdGetOKResponseContent> GetTranscriptOrder(string orderId) =>
            (await transcriptsServicesClient.GetByOrderIdBaseAsync(orderId, returnchildrecords: true))?.Result
            ?? throw new NotFoundException("Transcript order was not found.");

        private async Task<ICollection<Transcripts.Appearances>> GetDocumentAppearances(
            Transcripts.TranscriptsOrdersOrderIdGetOKResponseContent order,
            string orderId,
            string documentId,
            ICollection<Transcripts.Appearances> appearances = null)
        {
            ICollection<Transcripts.Appearances> orderAppearances = null;
            if (int.TryParse(documentId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                orderAppearances = order.Documents?.FirstOrDefault(document => document.Id == id)?.Appearances;

            if (appearances?.Count > 0 || orderAppearances?.Count > 0)
                return [.. (appearances ?? []), .. (orderAppearances ?? [])];

            return (await transcriptsServicesClient.GetAppearancesBaseAsync(orderId, documentId))?.Result ?? [];
        }

        private static void AuthorizeAssociatedFiles(
            ICollection<Transcripts.Appearances> appearances, ICollection<Transcripts.Files> orderFiles)
        {
            // Appearance FileId is internal to DARS and refers to an order-file record.
            var fileIds = appearances.Select(appearance => appearance.FileId).ToHashSet();
            var matchedIds = new HashSet<int?>();
            foreach (var file in orderFiles ?? [])
            {
                if (file.Id.HasValue && fileIds.Contains(file.Id))
                {
                    CourtFileAccess.EnsureAllowed(CourtFileAccess.ToCourtLevel(file.CourtLevelCd));
                    matchedIds.Add(file.Id);
                }
            }

            if (fileIds.Count == 0 || !fileIds.SetEquals(matchedIds))
                throw new NotFoundException("Transcript file association was not found.");
        }

        private static string GetRequiredId(int? id) =>
            id?.ToString(CultureInfo.InvariantCulture) ?? throw new NotFoundException("Transcript order or document was not found.");
    }
}
