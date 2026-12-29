using System;
using System.Security.Claims;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using LazyCache;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Serialization;
using Scv.Api.Documents;
using Scv.Core.ContractResolver;
using Scv.Core.Exceptions;
using Scv.Core.Helpers.Extensions;
using PCSSFileDetailServices = PCSSCommon.Clients.FileDetailServices;

namespace Scv.Api.Services.Files
{
    /// <summary>
    /// This is meant to wrap our FileServicesClient. That way we can easily extend the information provided to us by the FileServicesClient.
    /// </summary>
    public class FilesService
    {
        #region Variables

        public readonly CivilFilesService Civil;
        public readonly CriminalFilesService Criminal;
        private readonly FileServicesClient _filesClient;
        private readonly string _applicationCode;
        private readonly string _requestAgencyIdentifierId;
        private readonly string _requestPartId;
        private readonly ClaimsPrincipal _claimsPrincipal;

        #endregion Variables

        #region Constructor

        public FilesService(IConfiguration configuration,
            FileServicesClient filesClient,
            IMapper mapper,
            LookupService lookupService,
            LocationService locationService,
            IAppCache cache,
            ClaimsPrincipal claimsPrincipal,
            ILoggerFactory factory,
            IDocumentConverter documentConverter,
            PCSSFileDetailServices.FileDetailClient pcssFileDetailClient)
        {
            _filesClient = filesClient;
            _filesClient.JsonSerializerSettings.ContractResolver = new SafeContractResolver { NamingStrategy = new CamelCaseNamingStrategy() };
            cache.DefaultCachePolicy.DefaultCacheDurationSeconds = int.Parse(configuration.GetNonEmptyValue("Caching:FileExpiryMinutes")) * 60;
            Civil = new CivilFilesService(
                configuration,
                filesClient,
                mapper,
                lookupService,
                locationService,
                cache,
                claimsPrincipal,
                factory.CreateLogger<CivilFilesService>(),
                pcssFileDetailClient);
            Criminal = new CriminalFilesService(configuration, filesClient, mapper, lookupService, locationService, cache, claimsPrincipal, documentConverter, pcssFileDetailClient);

            _applicationCode = configuration.GetNonEmptyValue("Request:ApplicationCd");
            _claimsPrincipal = claimsPrincipal;
            _requestAgencyIdentifierId = claimsPrincipal?.AgencyCode() ?? configuration.GetNonEmptyValue("Request:AgencyIdentifierId");
            _requestPartId = claimsPrincipal?.ParticipantId() ?? configuration.GetNonEmptyValue("Request:PartId");
        }

        #endregion Constructor

        #region Methods

        #region Courtlist & Document     

        public Task<FileResponse> DocumentAsync(string documentId, bool isCriminal, string physicalFileId, string correlationId = null, bool flatten = true)
            => DocumentAsync(documentId, isCriminal, physicalFileId, correlationId, flatten, requireUserCredentials: false);

        internal async Task<FileResponse> DocumentAsync(string documentId, bool isCriminal, string physicalFileId, string correlationId, bool flatten, bool requireUserCredentials)
        {
            correlationId ??= Guid.NewGuid().ToString();

            // PDF file retrieval has always required the caller's JC-Interface headers.
            if (requireUserCredentials)
                FileServiceCredentials.RequireUserCredentials(_claimsPrincipal);

            if (string.IsNullOrWhiteSpace(documentId) || string.IsNullOrWhiteSpace(physicalFileId))
                throw new NotFoundException("Document was not found.");

            var belongsToFile = isCriminal
                ? await Criminal.HasDocumentAsync(physicalFileId, documentId)
                : await Civil.HasDocumentAsync(physicalFileId, documentId);
            if (!belongsToFile)
                throw new NotFoundException("Document was not found.");

            return await _filesClient.FilesDocumentAsync(_requestAgencyIdentifierId, _requestPartId, _applicationCode, documentId, isCriminal ? "R" : "I", physicalFileId, flatten, correlationId);
        }

        #endregion Courtlist & Document

        #endregion Methods
    }
}
