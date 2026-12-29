using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentValidation;
using JCCommon.Clients.FileServices;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Scv.Api.Documents;
using Scv.Api.Services.Files;
using Scv.Core.Exceptions;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Db.Contants;
using Scv.Models;
using Scv.Models.Helpers.Extensions;

namespace Scv.Api.Processors;

public class KeyDocumentsBinderProcessor : BinderProcessorBase
{
    private readonly CriminalFilesService _criminalFilesService;
    private readonly ILogger _logger;
    private readonly IMapper _mapper;
    private readonly IDocumentConverter _documentConverter;
    private readonly IConfiguration _configuration;

    public KeyDocumentsBinderProcessor(
        CriminalFilesService criminalFilesService,
        ClaimsPrincipal currentUser,
        IValidator<BinderDto> basicValidator,
        BinderDto dto,
        ILogger logger,
        IConfiguration configuration,
        IDocumentConverter documentConverter,
        IMapper mapper) : base(currentUser, dto, basicValidator)
    {
        _criminalFilesService = criminalFilesService;
        _logger = logger;
        _configuration = configuration;
        _documentConverter = documentConverter;
        _mapper = mapper;
    }

    public override Task PreProcessAsync()
    {
        // Key Documents Binder are generated in the backend so we have full control
        Binder.Labels.TryAdd(LabelConstants.IS_CRIMINAL, "true");
        return Task.CompletedTask;
    }

    public override async Task<OperationResult> ValidateAsync()
    {
        var result = await base.ValidateAsync();
        if (!result.Succeeded)
        {
            return result;
        }

        var errors = new List<string>();

        var requiredKeys = new[]
        {
            LabelConstants.PARTICIPANT_ID,
            LabelConstants.COURT_CLASS_CD,
            LabelConstants.APPEARANCE_ID,
            LabelConstants.PHYSICAL_FILE_ID
        };

        var labels = this.Binder.Labels ?? [];

        errors.AddRange(requiredKeys
            .Where(key => !labels.ContainsKey(key))
            .Select(key => $"Missing label: {key}"));

        return errors.Count != 0
            ? OperationResult.Failure([.. errors])
            : OperationResult.Success();
    }

    public override async Task<OperationResult> ProcessAsync()
    {
        if (this.Binder.Id == null)
        {
            var documents = await GetDocuments();
            this.Binder.Documents = documents;
            return OperationResult.Success();
        }

        // For existing binders, check if we need to refresh the documents
        var refreshHoursConfig = _configuration.GetNonEmptyValue("KEY_DOCS_BINDER_REFRESH_HOURS");
        int.TryParse(refreshHoursConfig, out int refreshHours);

        var age = DateTime.UtcNow - this.Binder.UpdatedDate.GetValueOrDefault();
        if (age.TotalHours >= refreshHours)
        {
            this.Binder.Documents = await GetDocuments();
        }
        else
        {
            await AuthorizeExistingContentAsync();
        }
        return OperationResult.Success();
    }

    public override async Task AuthorizeExistingContentAsync()
    {
        if (await GetAccusedFileAsync() == null)
            throw new NotFoundException("Couldn't find accused file for this binder.");
    }

    private async Task<CfcAccusedFile> GetAccusedFileAsync()
    {
        var fileId = this.Binder.Labels.GetValue(LabelConstants.PHYSICAL_FILE_ID);
        var participantId = this.Binder.Labels.GetValue(LabelConstants.PARTICIPANT_ID);
        FileServiceCredentials.RequireUserCredentials(this.CurrentUser);
        var accusedFile = await _criminalFilesService.GetAuthorizedAccusedFileAsync(fileId, participantId);
        if (accusedFile == null)
        {
            _logger.LogWarning("No accused file found for fileId {FileId} and participantId {ParticipantId}.", fileId, participantId);
        }
        return accusedFile;
    }

    private async Task<List<BinderDocumentDto>> GetDocuments()
    {
        var accusedFile = await GetAccusedFileAsync();
        if (accusedFile == null)
            return [];

        // Prepare Key Documents
        var allDocuments = await _documentConverter.GetCriminalDocuments(accusedFile);
        var keyDocuments = _mapper.Map<List<BinderDocumentDto>>(KeyDocumentResolver.GetCriminalKeyDocuments(allDocuments));

        Binder.Labels.TryAdd(LabelConstants.PROF_SEQ_NUMBER, accusedFile.ProfSeqNo);
        Binder.Labels.TryAdd(LabelConstants.COURT_LEVEL_CD, accusedFile.CourtLevelCd);
        Binder.Labels.TryAdd(LabelConstants.COURT_CLASS_CD, accusedFile.CourtClassCd);
        Binder.Labels.TryAdd(LabelConstants.IS_CRIMINAL, "true");

        return keyDocuments;
    }

}
