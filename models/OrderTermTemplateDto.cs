namespace Scv.Models;

/// <summary>A predefined Family Desk Order term with its original drafting text and formatting.</summary>
public sealed record OrderTermTemplateDto
{
    public required string Id { get; init; }
    public required string TermCode { get; init; }
    public required string TermPart { get; init; }
    public required string TermTopic { get; init; }
    public required string TermTitle { get; init; }
    public required string TermText { get; init; }
}
