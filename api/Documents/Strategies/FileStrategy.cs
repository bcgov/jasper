using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.WebUtilities;
using Scv.Api.Services.Files;
using Scv.Models.Document;

namespace Scv.Api.Documents.Strategies;

public class FileStrategy(Func<FilesService> getFilesService) : IDocumentStrategy
{
    public DocumentType Type => DocumentType.File;

    public async Task<MemoryStream> Invoke(PdfDocumentRequestDetails documentRequest)
    {
        var documentResponseStreamCopy = new MemoryStream();
        var documentId = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(documentRequest.DocumentId));

        documentRequest.CorrelationId ??= Guid.NewGuid().ToString();

        using var response = await getFilesService().DocumentAsync(
            documentId,
            documentRequest.IsCriminal,
            documentRequest.FileId,
            documentRequest.CorrelationId,
            flatten: true,
            requireUserCredentials: true);

        if (response?.Stream == null)
        {
            throw new InvalidOperationException(
                $"File document response stream is null for DocumentId {documentId}, FileId {documentRequest.FileId}");
        }

        if (response.Stream.CanSeek)
        {
            response.Stream.Position = 0;
        }

        await response.Stream.CopyToAsync(documentResponseStreamCopy);
        documentResponseStreamCopy.Position = 0;

        if (documentResponseStreamCopy.Length == 0)
        {
            throw new InvalidOperationException(
                $"File document stream is empty for DocumentId {documentId}, FileId {documentRequest.FileId}");
        }

        return documentResponseStreamCopy;
    }
}
