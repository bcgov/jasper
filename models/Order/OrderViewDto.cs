namespace Scv.Models.Order;

public class OrderViewDto : BaseDto
{
    public int? PackageId { get; set; }
    public int? PackageDocumentId { get; set; }
    public string PackageName { get; set; } = string.Empty;
    public string ReceivedDate { get; set; }
    public string ProcessedDate { get; set; }
    public string Division { get; set; }
    public string CourtClass { get; set; }
    public string CourtFileNumber { get; set; }
    public string StyleOfCause { get; set; }
    public int PhysicalFileId { get; set; }
    public OrderStatus Status { get; set; }
    public string PriorityType { get; set; }
    public string PriorityTypeDesc => PriorityTypeDescriptor.Describe(PriorityType);
    public string CourtListType { get; set; }
    public string CourtListTypeDescription => CourtListTypeDescriptor.Describe(CourtListType);
    public string ReferralNotes { get; set; }
    public List<PackageDocumentDto> PackageDocuments { get; set; } = [];
    public List<RelevantCeisDocumentDto> RelevantCeisDocuments { get; set; } = [];
    public int SupportingDocsCount => ((this.PackageDocuments?.Count(pd => !pd.ReferredDocument) ?? 0) + (this.RelevantCeisDocuments?.Count ?? 0));
    public string? OriginalSentToName { get; set; }
}
