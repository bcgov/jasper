using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LazyCache;
using MapsterMapper;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Newtonsoft.Json;
using Scv.Api.Documents;
using Scv.Api.Processors;
using Scv.Api.Services.Files;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Db.Contants;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models;
using Scv.Models.Binder;
using Scv.Models.Document;

namespace Scv.Api.Services;

public interface IBinderService : ICrudService<BinderDto>
{
    Task<OperationResult<List<BinderDto>>> GetByLabels(Dictionary<string, string> labels);
    Task<OperationResult<DocumentBundleResponse>> CreateDocumentBundle(List<Dictionary<string, string>> contexts, Dictionary<string, List<string>> filters = null);
    Task<OperationResult<DocumentBundleResponse>> ViewDocumentBundle(List<Dictionary<string, string>> contexts, Dictionary<string, List<string>> filters = null);
    Task<List<BinderDto>> SearchBinders(SearchBindersCriteria criteria = null);
    Task<OperationResult<BinderDto>> InternalUpdateAsync(BinderDto dto);
}

public class BinderService(
    IAppCache cache,
    IMapper mapper,
    ILogger<BinderService> logger,
    IRepositoryBase<Binder> binderRepo,
    IBinderFactory binderFactory,
    IDocumentMerger documentMerger) : CrudServiceBase<IRepositoryBase<Binder>, Binder, BinderDto>(
        cache,
        mapper,
        logger,
        binderRepo), IBinderService
{
    private readonly IBinderFactory _binderFactory = binderFactory;
    private readonly IDocumentMerger _documentMerger = documentMerger;

    public override string CacheName => nameof(BinderService);

    public Task<OperationResult<List<BinderDto>>> GetByLabels(Dictionary<string, string> labels) =>
        GetByLabels(labels, forBundleProcessing: false);

    private async Task<OperationResult<List<BinderDto>>> GetByLabels(Dictionary<string, string> labels, bool forBundleProcessing)
    {
        var binderProcessor = _binderFactory.Create(labels);

        var processorValidation = await binderProcessor.ValidateAsync();
        if (!processorValidation.Succeeded)
        {
            return OperationResult<List<BinderDto>>
                .Failure([.. processorValidation.Errors]);
        }

        await binderProcessor.PreProcessAsync();

        var filterBuilder = Builders<Binder>.Filter;
        var filter = FilterDefinition<Binder>.Empty;

        foreach (var label in labels)
        {
            var key = $"Labels.{label.Key}";
            filter &= filterBuilder.Eq(key, label.Value);
        }
        Logger.LogDebug("Getting binders with labels: {Labels}", JsonConvert.SerializeObject(filter));

        var entities = await this.Repo.FindAsync(CollectionNameConstants.BINDERS, filter);

        var data = this.Mapper.Map<List<BinderDto>>(entities);
        // Bundle processing authorizes fresh key documents and replaces stale documents before using them.
        if (data.Count > 0 && !(forBundleProcessing && binderProcessor is KeyDocumentsBinderProcessor))
            await binderProcessor.AuthorizeExistingContentAsync();

        return OperationResult<List<BinderDto>>.Success(data);
    }

    public override async Task<OperationResult<BinderDto>> AddAsync(BinderDto dto)
    {
        try
        {
            var binderProcessor = _binderFactory.Create(dto);

            await binderProcessor.PreProcessAsync();

            var processorValidation = await binderProcessor.ValidateAsync();
            if (!processorValidation.Succeeded)
            {
                return OperationResult<BinderDto>.Failure([.. processorValidation.Errors]);
            }

            var labels = binderProcessor.Binder?.Labels;
            if (labels == null || labels.Count == 0)
            {
                return OperationResult<BinderDto>.Failure("Binder labels are required.");
            }

            var existingBindersResult = await GetByLabels(labels);
            if (!existingBindersResult.Succeeded)
            {
                return OperationResult<BinderDto>.Failure([.. existingBindersResult.Errors]);
            }

            if (existingBindersResult.Payload.Count > 0)
            {
                return OperationResult<BinderDto>.Failure("A binder with the same labels already exists.");
            }

            var processResult = await binderProcessor.ProcessAsync();
            if (!processResult.Succeeded)
            {
                return OperationResult<BinderDto>.Failure([.. processResult.Errors]);
            }

            return await base.AddAsync(binderProcessor.Binder);
        }
        catch (Exception ex) when (ex is not CourtFileDeniedException)
        {
            this.Logger.LogError(ex, "Something went wrong while adding a binder: {Error}", ex.Message);
            return OperationResult<BinderDto>.Failure("Something went wrong while adding the binder.");
        }
    }

    public override async Task<OperationResult<BinderDto>> UpdateAsync(BinderDto dto)
    {
        try
        {
            var binderProcessor = _binderFactory.Create(dto);

            var processorValidation = await binderProcessor.ValidateAsync();
            if (!processorValidation.Succeeded)
            {
                return OperationResult<BinderDto>.Failure([.. processorValidation.Errors]);
            }

            // Since business rules passed, prep binder
            await binderProcessor.PreProcessAsync();

            var processResult = await binderProcessor.ProcessAsync();
            if (!processResult.Succeeded)
            {
                return OperationResult<BinderDto>.Failure([.. processResult.Errors]);
            }

            return await base.UpdateAsync(binderProcessor.Binder);
        }
        catch (Exception ex) when (ex is not CourtFileDeniedException)
        {
            this.Logger.LogError(ex, "Something went wrong while updating a binder: {Error}", ex.Message);
            return OperationResult<BinderDto>.Failure("Something went wrong while updating the binder.");
        }
    }

    public override async Task<OperationResult> DeleteAsync(string id)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return OperationResult.Failure("Invalid ID.");
        }

        var binderToDelete = await base.GetByIdAsync(id);
        var binderProcessor = _binderFactory.Create(binderToDelete);

        // Ensure that current user can only delete his own binder
        var processorValidation = await binderProcessor.ValidateForDeletionAsync();
        if (!processorValidation.Succeeded)
        {
            return OperationResult<BinderDto>.Failure([.. processorValidation.Errors]);
        }

        return await base.DeleteAsync(id);
    }

    public override Task<OperationResult<BinderDto>> ValidateAsync(BinderDto dto, bool isEdit = false)
    {
        throw new NotImplementedException("Binder validations are executed via BinderProcessors");
    }

    public async Task<OperationResult<DocumentBundleResponse>> ViewDocumentBundle(List<Dictionary<string, string>> contexts, Dictionary<string, List<string>> filters = null)
    {
        return await BuildDocumentBundle(contexts, ViewBinders, filters);
    }

    public async Task<OperationResult<DocumentBundleResponse>> CreateDocumentBundle(List<Dictionary<string, string>> contexts, Dictionary<string, List<string>> filters = null)
    {
        return await BuildDocumentBundle(contexts, InitializeBinders, filters);
    }

    private async Task<OperationResult<DocumentBundleResponse>> BuildDocumentBundle(
        List<Dictionary<string, string>> contexts,
        Func<List<Dictionary<string, string>>, Task<List<BinderDto>>> binderProvider,
        Dictionary<string, List<string>> filters = null)
    {
        var correlationId = Guid.NewGuid();
        Logger.LogInformation("Starting document bundling/merging process. CorrelationId: {CorrelationId}", correlationId);

        try
        {
            var binders = await binderProvider(contexts);

            if (binders.Count == 0)
            {
                Logger.LogWarning("No binders to process. CorrelationId: {CorrelationId}", correlationId);
                return OperationResult<DocumentBundleResponse>.Success(new DocumentBundleResponse
                {
                    Binders = [],
                    PdfResponse = null
                });
            }
            var requests = GeneratePdfDocumentRequests(binders, correlationId, filters);
            if (requests.Length == 0)
            {
                Logger.LogWarning("No binders to merge. CorrelationId: {CorrelationId}", correlationId);
                return OperationResult<DocumentBundleResponse>.Failure("No documents found to merge.");
            }

            var response = await _documentMerger.MergeDocuments(requests);

            // Apply filters and sort documents by category
            foreach (var binder in binders)
            {
                if (filters != null && filters.Count > 0)
                {
                    binder.Documents = ApplyDocumentFilters(binder.Documents, filters);
                }

                // Exclude documents that does not have ImageId because there is no document to view, and sort by category
                binder.Documents = [.. binder.Documents.Where(d => d.ImageId != null || d.OrderId != null).OrderBy(d => GetCategoryOrder(d.Category))];
            }

            return OperationResult<DocumentBundleResponse>.Success(new DocumentBundleResponse
            {
                Binders = binders,
                PdfResponse = response
            });
        }
        catch (Exception ex) when (ex is not CourtFileDeniedException)
        {
            this.Logger.LogError(ex, "Something went wrong during the document bundling/merging process: {Error}", ex.Message);
            return OperationResult<DocumentBundleResponse>.Failure("Something went wrong during the document bundling/merging process.");
        }
    }

    public async Task<List<BinderDto>> SearchBinders(SearchBindersCriteria criteria = null)
    {
        criteria ??= new SearchBindersCriteria();

        var filter = BuildSearchFilter(criteria);

        var entities = await this.Repo.FindAsync(
            CollectionNameConstants.BINDERS,
            filter,
            options: null,
            limit: criteria.Limit,
            skip: criteria.Skip);

        var binders = this.Mapper.Map<List<BinderDto>>(entities);

        this.Logger.LogInformation(
            "SearchBinders returned {Count} results. Criteria: LabelKeysExist={KeysExist}, LabelMatches={Matches}, UpdatedBefore={UpdatedBefore}",
            binders.Count,
            criteria.LabelKeysExist is { Count: > 0 } labelKeys ? string.Join(",", labelKeys) : string.Empty,
            criteria.LabelMatches?.Keys is { Count: > 0 } labelMatches ? string.Join(",", labelMatches) : string.Empty,
            criteria.UpdatedBefore.HasValue ? criteria.UpdatedBefore.Value.ToString("o") : "N/A");

        return binders;
    }

    /// <summary>
    /// Bypasses processor validation and directly updates the binder. For internal use by jobs and processors only.
    /// </summary>
    /// <param name="dto">The binder dto</param>
    /// <returns>Updated binder dto</returns>
    public Task<OperationResult<BinderDto>> InternalUpdateAsync(BinderDto dto)
    {
        return base.UpdateAsync(dto);
    }

    #region Helpers

    private static int GetCategoryOrder(string category) => category?.ToUpper() switch
    {
        DocumentCategories.INITIATING => 0,
        DocumentCategories.ROP => 1,
        DocumentCategories.BAIL => 2,
        DocumentCategories.REPORT => 3,
        _ => 4
    };

    private async Task<List<BinderDto>> ViewBinders(List<Dictionary<string, string>> contexts)
    {
        var binders = new List<BinderDto>();
        foreach (var context in contexts)
        {
            // See if binder(s) already exists for the given context
            var bindersResult = await GetByLabels(context, forBundleProcessing: true);
            if (!bindersResult.Succeeded)
            {
                Logger.LogWarning("Failed to get binder(s) for the current context: {Error}", string.Join(",", bindersResult.Errors));

                throw new InvalidOperationException("Failed to get binder(s) for the current context.");
            }

            if (bindersResult.Payload.Count == 0)
            {
                Logger.LogWarning("Binder missing for the current context: {Context}", string.Join(",", context));
                throw new InvalidOperationException("Binder missing for the current context.");
            }
            else
            {
                binders.AddRange(await this.ProcessExistingBinders(bindersResult.Payload));
            }
        }
        return binders;
    }

    private async Task<List<BinderDto>> InitializeBinders(List<Dictionary<string, string>> contexts)
    {
        var binders = new List<BinderDto>();
        foreach (var context in contexts)
        {
            // See if binder(s) already exists for the given context
            var bindersResult = await GetByLabels(context, forBundleProcessing: true);
            if (!bindersResult.Succeeded)
            {
                Logger.LogWarning("Failed to get binder(s) for the current context: {Error}", string.Join(",", bindersResult.Errors));

                continue;
            }

            if (bindersResult.Payload.Count == 0)
            {
                var binder = await ProcessNewBinder(context);
                if (binder != null)
                {
                    binders.Add(binder);
                }
            }
            else
            {
                binders.AddRange(await this.ProcessExistingBinders(bindersResult.Payload));
            }
        }
        return binders;
    }

    private async Task<BinderDto> ProcessNewBinder(Dictionary<string, string> context)
    {
        var processor = _binderFactory.Create(context);

        var result = await processor.ProcessAsync();
        if (!result.Succeeded)
        {
            this.Logger.LogWarning("Failed to process binder for the current context: {Error}", string.Join(",", result.Errors));

            return null;
        }

        var newBinderResult = await this.AddAsync(processor.Binder);
        if (!newBinderResult.Succeeded)
        {
            this.Logger.LogWarning("Failed to create binder for the current context: {Error}", string.Join(",", newBinderResult.Errors));

            return null;
        }

        return newBinderResult.Payload;
    }

    private async Task<List<BinderDto>> ProcessExistingBinders(List<BinderDto> existingBinders)
    {
        var binders = new List<BinderDto>();

        foreach (var binder in existingBinders)
        {
            var processor = _binderFactory.Create(binder);

            var result = await processor.ProcessAsync();
            if (!result.Succeeded)
            {
                this.Logger.LogWarning("Failed to process binder:{Id} - {Error}", binder.Id, string.Join(",", result.Errors));

                continue;
            }

            // Determine if the binder has changed
            if (JsonConvert.SerializeObject(binder) != JsonConvert.SerializeObject(processor.Binder))
            {
                this.Logger.LogInformation("Updating binder:{Id}", binder.Id);
                var updateResult = await this.UpdateAsync(processor.Binder);
                binders.Add(updateResult.Payload);
            }
            else
            {
                binders.Add(processor.Binder);
            }
        }

        return binders;
    }

    private static PdfDocumentRequest[] GeneratePdfDocumentRequests(List<BinderDto> binders, Guid correlationId, Dictionary<string, List<string>> filters = null)
    {
        var bundleRequests = new List<PdfDocumentRequest>();
        foreach (var binder in binders)
        {
            var isCriminal = bool.TryParse(binder.Labels.GetValue(LabelConstants.IS_CRIMINAL), out var result) && result;

            // Apply filters to get only the documents that should be included
            var documentsToInclude = filters != null && filters.Count > 0
                ? ApplyDocumentFilters(binder.Documents, filters)
                : binder.Documents;

            var binderDocRequests = documentsToInclude
                // Excludes DocumentType.File documents that does not have ImageId
                // This means that there is no document to view.
                .Where(d => d.DocumentType != DocumentType.File || d.ImageId != null)
                // Default ordering is dictated by category, then the document's Order property
                .OrderBy(d => GetCategoryOrder(d.Category))
                .Select(d =>
                {
                    var documentId = d.DocumentId;
                    if (d.DocumentType == DocumentType.File)
                    {
                        if (d.Category == "REF")
                        {
                            documentId = d.ImageId;
                        }
                        documentId = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(documentId));
                    }

                    return new PdfDocumentRequest
                    {
                        Type = d.DocumentType,
                        Data = new PdfDocumentRequestDetails
                        {
                            PartId = binder.Labels.GetValue(LabelConstants.PARTICIPANT_ID),
                            ProfSeqNo = binder.Labels.GetValue(LabelConstants.PROF_SEQ_NUMBER),
                            CourtLevelCd = binder.Labels.GetValue(LabelConstants.COURT_LEVEL_CD),
                            CourtClassCd = binder.Labels.GetValue(LabelConstants.COURT_CLASS_CD),
                            FileId = binder.Labels.GetValue(LabelConstants.PHYSICAL_FILE_ID),
                            AppearanceId = isCriminal
                                ? binder.Labels.GetValue(LabelConstants.APPEARANCE_ID)
                                : d.DocumentId,
                            IsCriminal = isCriminal,
                            CorrelationId = correlationId.ToString(),
                            DocumentId = documentId,
                            OrderId = d.OrderId
                        }
                    };
                });
            bundleRequests.AddRange(binderDocRequests);
        }
        return [.. bundleRequests];
    }

    private static List<BinderDocumentDto> ApplyDocumentFilters(List<BinderDocumentDto> documents, Dictionary<string, List<string>> filters)
    {
        var filteredDocs = documents.AsEnumerable();

        foreach (var filter in filters)
        {
            var filterKey = filter.Key.ToLowerInvariant();
            var filterValues = filter.Value;

            if (filterValues == null || filterValues.Count == 0)
                continue;

            filteredDocs = filterKey switch
            {
                "category" => filteredDocs.Where(d => filterValues.Contains(d.Category, StringComparer.OrdinalIgnoreCase)),
                // Add more filter types here as needed in the future
                _ => filteredDocs
            };
        }

        return [.. filteredDocs];
    }

    #endregion Helpers

    #region Search Filter Building

    private static FilterDefinition<Binder> BuildSearchFilter(SearchBindersCriteria criteria)
    {
        var filterBuilder = Builders<Binder>.Filter;
        var filter = FilterDefinition<Binder>.Empty;

        // Apply label existence filters
        if (criteria.LabelKeysExist?.Count > 0)
        {
            filter = criteria.LabelKeysExist.Aggregate(
                filter,
                (current, key) => current & filterBuilder.Exists($"Labels.{key}", true));
        }

        // Apply exact label match filters
        if (criteria.LabelMatches?.Count > 0)
        {
            filter = criteria.LabelMatches.Aggregate(
                filter,
                (current, label) => current & filterBuilder.Eq($"Labels.{label.Key}", label.Value));
        }

        // Apply date filter
        if (criteria.UpdatedBefore.HasValue)
        {
            filter &= filterBuilder.Lt(b => b.Upd_Dtm, criteria.UpdatedBefore.Value);
        }

        return filter;
    }

    #endregion Search Filter Building
}
