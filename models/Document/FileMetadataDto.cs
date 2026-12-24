namespace Scv.Models.Document;

public class FileMetadataDto
{
    public required string FileName { get; set; }
    public required string Extension { get; set; }
    public long SizeBytes { get; set; }
    public DateTime CreatedUtc { get; set; }
    public required string RelativePath { get; set; }
    public string? MatchedRoomFolder { get; set; } // e.g., "CTR001" when file found under that folder; null for top-level day folder

#nullable enable annotations
    /// <summary>
    /// The complete directory hierarchy beneath the resolved date folder, excluding the filename.
    /// Uses backslashes between directories. An empty string denotes the date folder itself.
    /// A null value indicates that this metadata is unavailable.
    /// </summary>
    public string? RelativeDirectory { get; set; }
#nullable restore annotations
}

