namespace Scv.Models.Order;

public class OrderDto : BaseDto
{
    public OrderRequestDto OrderRequest { get; set; }
    public string StyleOfCause { get; set; }
    public int JudgeId { get; set; }
    public DateTime? CreatedDate { get; set; }
    public DateTime? UpdatedDate { get; set; }
    public DateTime? ProcessedDate { get; set; }
    public OrderStatus Status { get; set; }
    public SubmitStatus SubmitStatus { get; set; }
    public int SubmitAttempts { get; set; }
    public bool Signed { get; set; } = false;
    public string Comments { get; set; }
    public string DocumentData { get; set; }
    public string SupportingDocumentData { get; set; }

    [Newtonsoft.Json.JsonIgnore]
    [System.Text.Json.Serialization.JsonIgnore]
    public DeskOrderDetailsDto? DeskOrderDetails { get; set; }
}

