using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentValidation;
using JCCommon.Clients.FileServices;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json.Serialization;
using Scv.Api.Services;
using Scv.Api.Services.Files;
using Scv.Core.ContractResolver;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Db.Contants;
using Scv.Models;

namespace Scv.Api.Processors;

public class JudicialBinderProcessor : BinderProcessorBase
{
    private readonly FileServicesClient _filesClient;
    private readonly IConfiguration _configuration;
    private readonly IDarsService _darsService;
    private readonly IMapper _mapper;
    private readonly CivilFilesService _civilFilesService;

    public JudicialBinderProcessor(
        FileServicesClient filesClient,
        ClaimsPrincipal currentUser,
        IValidator<BinderDto> basicValidator,
        BinderDto dto,
        IMapper mapper,
        IConfiguration configuration,
        IDarsService darsService,
        CivilFilesService civilFilesService) : base(currentUser, dto, basicValidator)
    {
        _filesClient = filesClient;
        _filesClient.JsonSerializerSettings.ContractResolver = new SafeContractResolver { NamingStrategy = new CamelCaseNamingStrategy() };
        _configuration = configuration;
        _darsService = darsService;
        _mapper = mapper;
        _civilFilesService = civilFilesService;
    }

    public override async Task PreProcessAsync()
    {
        await base.PreProcessAsync();

        var fileId = this.Binder.Labels.GetValue(LabelConstants.PHYSICAL_FILE_ID);
        var fileDetail = await GetAuthorizedFileDetailAsync(fileId);

        // Add labels specific to Judicial Binder
        Binder.Labels.Add(LabelConstants.COURT_CLASS_CD, fileDetail.CourtClassCd.ToString());
        Binder.Labels.Add(LabelConstants.JUDGE_ID, this.CurrentUser.UserId());
        Binder.Labels.Add(LabelConstants.IS_CRIMINAL, "false");
    }

    public override async Task<OperationResult> ProcessAsync()
    {
        if (this.Binder.Documents == null || this.Binder.Documents.Count == 0)
        {
            return OperationResult.Success();
        }

        try
        {
            var fileId = Binder.Labels.GetValue(LabelConstants.PHYSICAL_FILE_ID);
            var binderDocumentIds = this.Binder.Documents.Select(d => d.DocumentId).ToList();

            // Preserve the original ordering
            var documentOrder = this.Binder.Documents
                .Select((doc) => new { doc.DocumentId, doc.Order })
                .ToDictionary(x => x.DocumentId, x => x.Order);

            // Retrieve the full document details for the documents in the binder
            var fileDocuments = await _civilFilesService.GetDocumentsByIds(fileId, binderDocumentIds);
            var transcriptDocuments = this.Binder.Documents
                .Where(d => d.DocumentType == Scv.Models.Document.DocumentType.Transcript)
                .Select(d =>
                {
                    d.Category = Scv.Models.Document.DocumentType.Transcript.ToString();
                    return d;
                });

            var mappedDocuments = _mapper.Map<List<BinderDocumentDto>>(fileDocuments);

            // Apply the original ordering
            this.Binder.Documents = [.. mappedDocuments.OrderBy(d => documentOrder.TryGetValue(d.DocumentId, out var index) ? index : int.MaxValue), .. transcriptDocuments];

            return OperationResult.Success();
        }
        catch (Exception ex) when (ex is not CourtFileDeniedException)
        {
            return OperationResult.Failure($"Error processing binder: {ex.Message}");
        }
    }

    public override Task<OperationResult> ValidateAsync() => ValidateAsync(forDeletion: false);

    public override Task<OperationResult> ValidateForDeletionAsync() => ValidateAsync(forDeletion: true);

    private Task<CivilFileDetailResponse> GetAuthorizedFileDetailAsync(string fileId) =>
        CourtFileAccess.GetAuthorizedAsync(() => GetFileDetailAsync(fileId), detail => CourtFileAccess.ToCourtLevel(detail.CourtLevelCd));

    private Task<CivilFileDetailResponse> GetFileDetailAsync(string fileId) =>
        _filesClient.FilesCivilGetAsync(
            this.CurrentUser.AgencyCode(),
            this.CurrentUser.ParticipantId(),
            _configuration.GetNonEmptyValue("Request:ApplicationCd"),
            fileId);

    private async Task<OperationResult> ValidateAsync(bool forDeletion)
    {
        var result = await base.ValidateAsync();
        if (!result.Succeeded)
        {
            return result;
        }

        var errors = new List<string>();

        // Validate current user is accessing own binder
        var judgeId = this.Binder.Labels.GetValue(LabelConstants.JUDGE_ID);
        if (judgeId != this.CurrentUser.UserId())
        {
            errors.Add("Current user does not have access to this binder.");
            return OperationResult.Failure([.. errors]);
        }

        var fileId = this.Binder.Labels.GetValue(LabelConstants.PHYSICAL_FILE_ID);
        var fileDetail = forDeletion ? await GetFileDetailAsync(fileId) : await GetAuthorizedFileDetailAsync(fileId);
        var courtSummaryIds = fileDetail.Appearance.Select(a => a.AppearanceId);
        var civilDocIds = fileDetail.Document.Select(d => d.CivilDocumentId);
        var referenceDocIds = fileDetail.ReferenceDocument.Select(r => r.ReferenceDocumentId);

        var transcriptDocs = this.Binder.Documents
            .Where(d => d.DocumentType == Scv.Models.Document.DocumentType.Transcript)
            .ToList();
        if (transcriptDocs.Count > 0)
        {
            try
            {
                var parsedTranscripts = transcriptDocs.Select(ParseTranscriptId).ToList();
                var completedTranscripts = forDeletion
                    ? await _darsService.GetBinderTranscriptIdsForDeletion(fileId)
                    : await _darsService.GetAuthorizedBinderTranscriptIds(fileId, parsedTranscripts
                        .Where(transcript => transcript.Error == null).Select(transcript => transcript.Id).ToHashSet());
                if (completedTranscripts == null)
                {
                    errors.Add("Unable to retrieve transcripts for validation.");
                }
                else
                {
                    foreach (var (id, error) in parsedTranscripts)
                    {
                        if (error != null)
                            errors.Add(error);
                        else if (!completedTranscripts.Contains(id))
                            errors.Add($"Transcript with OrderId {id.OrderId} and DocumentId {id.DocumentId} not found in completed transcripts.");
                    }
                }
            }
            catch (DARSCommon.Clients.TranscriptsServices.ApiException ex)
            {
                errors.Add($"Error validating transcripts: {ex.Message}");
            }
        }

        // Get non-transcript document IDs
        var nonTranscriptDocIds = this.Binder.Documents
            .Where(d => d.DocumentType != Scv.Models.Document.DocumentType.Transcript)
            .Select(d => d.DocumentId);

        // Validate that all non-transcript document ids exist in Civil Case Detail documents or reference documents
        if (nonTranscriptDocIds.Any() &&
            !nonTranscriptDocIds.All(id => courtSummaryIds.Concat(civilDocIds).Concat(referenceDocIds).Contains(id)))
        {
            errors.Add("Found one or more invalid Document IDs.");
        }

        return errors.Count != 0
            ? OperationResult.Failure([.. errors])
            : OperationResult.Success();
    }

    private static ((int OrderId, int DocumentId) Id, string Error) ParseTranscriptId(BinderDocumentDto transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript.OrderId))
            return (default, $"Transcript document {transcript.DocumentId} is missing OrderId.");

        if (!int.TryParse(transcript.OrderId, out var orderId))
            return (default, $"Invalid OrderId format for transcript document {transcript.DocumentId}.");

        if (!int.TryParse(transcript.DocumentId, out var documentId))
            return (default, $"Invalid DocumentId format for transcript {transcript.DocumentId}.");

        return ((orderId, documentId), null);
    }
}
