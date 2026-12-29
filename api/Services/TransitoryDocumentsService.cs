using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LazyCache;
using MapsterMapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scv.Api.Infrastructure.Authentication;
using Scv.Api.Infrastructure.Options;
using Scv.Core.Exceptions;
using Scv.Models;
using Scv.Models.Document;
using TDCommon.Clients.DocumentsServices;

namespace Scv.Api.Services
{
    public partial class TransitoryDocumentsService(
        ILogger<TransitoryDocumentsService> logger,
        ITransitoryDocumentsClientService transitoryDocumentsClientWrapper,
        ILocationService locationService,
        IKeycloakTokenService keycloakTokenService,
        IOptions<TdKeycloakClientOptions> tdKeycloakOptions,
        IConfiguration configuration,
        IMapper mapper,
        IAppCache cache) : ITransitoryDocumentsService
    {
        private readonly ITransitoryDocumentsClientService _tdClient = transitoryDocumentsClientWrapper;
        private readonly ILocationService _locationService = locationService;
        private readonly IKeycloakTokenService _keycloakTokenService = keycloakTokenService;
        private readonly IOptions<TdKeycloakClientOptions> _tdKeycloakOptions = tdKeycloakOptions;
        private readonly IMapper _mapper = mapper;
        private readonly int _tdSearchExpiryMinutes = configuration.GetValue<int?>("Caching:TdSearchExpiryMinutes") ?? 480;
        private readonly Lazy<JsonSerializerOptions> _jsonSerializerOptions = new(() => CreateJsonSerializerOptions());
        private readonly ILogger<TransitoryDocumentsService> _logger = logger;
        private readonly IAppCache _cache = cache;

        [GeneratedRegex(@"filename\*?=[""']?(?:UTF-\d+'')?([^""';]+)", RegexOptions.IgnoreCase)]
        private static partial Regex FileNameRegex();

        private static JsonSerializerOptions CreateJsonSerializerOptions()
        {
            var options = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            };
            return options;
        }

        public JsonSerializerOptions JsonSerializerOptions => _jsonSerializerOptions.Value;

        /// <summary>
        /// Calls the Transitory Documents API to search for documents.
        /// </summary>
        /// <param name="locationId">The location to retrieve files.</param>
        /// <param name="roomCode">The room within the location.</param>
        /// <param name="date">The date to retrieve files.</param>
        /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
        /// <param name="forceRefresh">Force the cache to be ignored for this request.</param>
        /// <returns>The documents and metadata that identify when and whether the search result was cached.</returns>
        /// <exception cref="ApiException">A server-side error occurred.</exception>
        public async Task<TransitoryDocumentSearchResponse> ListSharedDocuments(
            string locationId,
            string roomCode,
            string date,
            CancellationToken cancellationToken = default,
            bool forceRefresh = false)
        {
            _logger.LogInformation("Searching for documents in location: {Location}, room: {Room}, date: {Date}", locationId, roomCode, date);

            var cacheKey = $"TdSearch::{locationId?.Trim()}::{roomCode?.Trim()}::{date?.Trim()}";

            try
            {
                if (forceRefresh)
                {
                    _cache.Remove(cacheKey);
                    _logger.LogInformation(
                        "Refreshing cached transitory document search - Location: {Location}, Room: {Room}, Date: {Date}",
                        locationId,
                        roomCode,
                        date);
                }

                var isCached = true;
                var cachedSearch = await _cache.GetOrAddAsync(
                    cacheKey,
                    async _ =>
                    {
                        isCached = false;
                        var bearer = await _keycloakTokenService.GetServiceAccountTokenAsync(_tdKeycloakOptions.Value, cancellationToken);
                        _tdClient.SetBearerToken(bearer);

                        var locations = await this._locationService.GetLocations();
                        var matchingLocation = locations.FirstOrDefault(location => location.LocationId == locationId);

                        var locationShortName = matchingLocation?.ShortName;
                        if (string.IsNullOrWhiteSpace(locationShortName))
                        {
                            _logger.LogError("Location not found for locationId: {LocationId}", locationId);
                            throw new BadRequestException("location not found.");
                        }
                        _logger.LogDebug("Location {LocationShortName} found for locationId: {LocationId}", locationShortName, locationId);

                        var region = await _locationService.GetRegion(matchingLocation.AgencyIdentifierCd);
                        if (string.IsNullOrWhiteSpace(region?.RegionName))
                        {
                            _logger.LogError("Region not found for locationId: {LocationId}", locationId);
                            throw new BadRequestException("Region not found.");
                        }
                        _logger.LogDebug("Region {Region} found for locationId: {LocationId}", region.RegionName, locationId);

                        if (!DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, out DateTimeOffset parsedDate))
                        {
                            _logger.LogError("Invalid date format: {Date}", date);
                            throw new BadRequestException("Invalid date format.");
                        }

                        _logger.LogDebug("Searching documents for Date: {Date}, Room: {Room}, AgencyIdentifierCd: {AgencyIdentifierCd}, LocationShortName: {LocationShortName}, RegionCode: {RegionCode}, RegionName: {RegionName}",
                            parsedDate, roomCode, matchingLocation.AgencyIdentifierCd, locationShortName, region.RegionId, region.RegionName);
                        var clientResult = await _tdClient.SearchAsync(
                            new TransitoryDocumentSearchRequest()
                            {
                                Date = parsedDate,
                                RoomCd = roomCode,
                                AgencyIdentifierCd = matchingLocation.AgencyIdentifierCd,
                                LocationShortName = locationShortName,
                                RegionCode = region.RegionId.ToString(),
                                RegionName = region.RegionName
                            },
                            cancellationToken);

                        // Use Mapster to map generated client DTOs to shared model DTOs.
                        return new CachedTransitoryDocumentSearch(
                            _mapper.Map<IEnumerable<Scv.Models.Document.FileMetadataDto>>(clientResult).ToList(),
                            DateTimeOffset.UtcNow);
                    },
                    new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(_tdSearchExpiryMinutes)
                    });

                return new TransitoryDocumentSearchResponse
                {
                    Documents = cachedSearch.Documents,
                    RetrievedAtUtc = cachedSearch.RetrievedAtUtc,
                    IsCached = isCached
                };
            }
            catch (ApiException<string> apiEx)
            {
                _logger.LogError(apiEx, "API Exception when calling Transitory Documents API: {Message}, result: {Data}", apiEx.Message, apiEx.Result);
                throw new ApiException(apiEx.Message, apiEx.StatusCode, apiEx.Response, apiEx.Headers, apiEx);
            }
            catch (ApiException apiEx) when (apiEx.StatusCode == 400)
            {
                _logger.LogError("API Exception when calling Transitory Documents API. Status: {StatusCode}", apiEx.StatusCode);
                throw;
            }
        }

        /// <summary>
        /// Downloads a file from the Transitory Documents API using the generated client.
        /// </summary>
        /// <param name="path">The relative UNC path to the file (will be normalized to relative path).</param>
        /// <param name="cancellationToken">A cancellation token that can be used to cancel the operation.</param>
        /// <returns>A file stream response containing the stream, file name, and content type.</returns>
        public async Task<FileStreamResponse> DownloadFile(
            string path,
            CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Downloading file from path: {Path}", path);

            var bearer = await _keycloakTokenService.GetServiceAccountTokenAsync(_tdKeycloakOptions.Value, cancellationToken);
            _tdClient.SetBearerToken(bearer);

            try
            {
                var fileResponse = await _tdClient.ContentAsync(path, cancellationToken);

                var rawContentType = fileResponse.Headers.TryGetValue("Content-Type", out var contentTypeValues)
                    ? contentTypeValues.FirstOrDefault()
                    : null;
                var rawContentDisposition = fileResponse.Headers.TryGetValue("Content-Disposition", out var contentDispositionValues)
                    ? contentDispositionValues.FirstOrDefault()
                    : null;
                var rawContentLength = fileResponse.Headers.TryGetValue("Content-Length", out var contentLengthValues)
                    ? contentLengthValues.FirstOrDefault()
                    : null;
                var rawEfsFilePath = fileResponse.Headers.TryGetValue("X-EFS-File-Path", out var efsPathValues)
                    ? efsPathValues.FirstOrDefault()
                    : null;

                _logger.LogInformation(
                    "Transitory content response headers - Path: {Path}, ContentTypeHeader: {ContentTypeHeader}, ContentDispositionHeader: {ContentDispositionHeader}, ContentLengthHeader: {ContentLengthHeader}, EfsFilePathHeaderPresent: {EfsFilePathHeaderPresent}",
                    path,
                    rawContentType,
                    rawContentDisposition,
                    rawContentLength,
                    !string.IsNullOrWhiteSpace(rawEfsFilePath));

                var contentStream = ResolveResponseStream(fileResponse, rawEfsFilePath, path);

                var fileName = GetFileNameFromHeaders(fileResponse.Headers, path);

                var contentType = GetContentTypeFromHeaders(fileResponse.Headers);

                var response = new FileStreamResponse(contentStream, fileName, contentType);

                if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning(
                        "Transitory file path indicates PDF but returned content type is {ContentType}. Path: {Path}, FileName: {FileName}",
                        contentType,
                        path,
                        fileName);
                }

                _logger.LogInformation("File downloaded successfully: {FileName}, ContentType: {ContentType}, Size: {Size} bytes",
                    response.FileName, response.ContentType, response.SizeBytes);

                return response;
            }
            catch (ApiException<string> apiEx)
            {
                _logger.LogError(apiEx, "API Exception when downloading file from path: {Path}. Status: {StatusCode}, Message: {Message}, Data: {Data}", path, apiEx.StatusCode, apiEx.Message, apiEx.Result);

                throw apiEx.StatusCode switch
                {
                    400 => new BadRequestException($"Invalid file path: {apiEx.Result}"),
                    401 => new NotAuthorizedException("Unauthorized access to file."),
                    403 => new NotAuthorizedException("Access to file is forbidden."),
                    404 => new NotFoundException($"File not found: {path}"),
                    _ => new BadRequestException($"Failed to download file: {apiEx.Result}")
                };
            }
            catch (ApiException apiEx) when (apiEx.StatusCode == 400)
            {
                _logger.LogError("API Exception when downloading file from path: {Path}. Status: {StatusCode}", path, apiEx.StatusCode);
                throw new BadRequestException("Invalid file path.");
            }
        }

        private static string GetFileNameFromHeaders(
            IReadOnlyDictionary<string, IEnumerable<string>> headers,
            string fallbackPath)
        {
            if (headers.TryGetValue("Content-Disposition", out var dispositionValues))
            {
                var disposition = dispositionValues.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(disposition))
                {
                    var fileNameMatch = FileNameRegex().Match(disposition);

                    if (fileNameMatch.Success)
                    {
                        return Uri.UnescapeDataString(fileNameMatch.Groups[1].Value.Trim('"', '\''));
                    }
                }
            }

            return Path.GetFileName(fallbackPath);
        }

        private Stream ResolveResponseStream(FileResponse fileResponse, string efsFilePathHeader, string path)
        {
            if (string.IsNullOrWhiteSpace(efsFilePathHeader))
            {
                return fileResponse.Stream;
            }

            _logger.LogInformation(
                "Transitory file is stored in EFS; downloading from file path. Path: {Path}, EfsFilePath: {EfsFilePath}",
                path,
                efsFilePathHeader);

            if (!File.Exists(efsFilePathHeader))
            {
                _logger.LogError(
                    "EFS file path returned by transitory content endpoint does not exist. Path: {Path}, EfsFilePath: {EfsFilePath}",
                    path,
                    efsFilePathHeader);
                throw new NotFoundException($"File not found: {path}");
            }

            return new FileStream(
                efsFilePathHeader,
                FileMode.Open,
                FileAccess.Read,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        }

        private static string GetContentTypeFromHeaders(IReadOnlyDictionary<string, IEnumerable<string>> headers)
        {
            if (headers.TryGetValue("Content-Type", out var contentTypeValues))
            {
                var contentType = contentTypeValues.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(contentType))
                {
                    // Remove any charset or other parameters
                    var semicolonIndex = contentType.IndexOf(';');
                    return semicolonIndex > 0
                        ? contentType[..semicolonIndex].Trim()
                        : contentType.Trim();
                }
            }

            return "application/octet-stream";
        }

        private sealed record CachedTransitoryDocumentSearch(
            IReadOnlyList<Scv.Models.Document.FileMetadataDto> Documents,
            DateTimeOffset RetrievedAtUtc);


    }
}
