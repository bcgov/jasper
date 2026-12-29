using System;
using System.IO;
using System.Threading.Tasks;
using Scv.Api.Constants;
using Scv.Api.Services.Files;
using Scv.Core.Helpers;
using Scv.Models.Document;

namespace Scv.Api.Documents.Strategies;

public class CourtSummaryReportStrategy(Func<FilesService> getFilesService) : IDocumentStrategy
{
    public DocumentType Type => DocumentType.CourtSummary;

    public async Task<MemoryStream> Invoke(PdfDocumentRequestDetails documentRequest)
    {
        var documentResponse = await getFilesService().Civil.CourtSummaryReportAsync(
            documentRequest.AppearanceId,
            JustinReportName.CEISR035,
            documentRequest.FileId,
            requireUserCredentials: true);

        var reportContent = documentResponse?.ReportContent;
        if (!DocumentHelper.IsPdfOrWordDocumentBase64(reportContent))
            throw new InvalidOperationException(
                $"CourtSummary report for AppearanceId '{documentRequest.AppearanceId}' did not return a valid document.");

        return new MemoryStream(Convert.FromBase64String(reportContent));
    }
}
