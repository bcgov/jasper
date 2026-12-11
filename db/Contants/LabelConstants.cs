namespace Scv.Db.Contants;

/// <summary>
/// Labels to help relate objects (e.g. binder, user artifacts) to a given context such as case detail, court-list, notes and annotations
/// </summary>
public static class LabelConstants
{
    public const string PHYSICAL_FILE_ID = "physicalFileId";
    public const string COURT_CLASS_CD = "courtClassCd";
    public const string JUDGE_ID = "judgeId";
    public const string APPEARANCE_ID = "appearanceId";
    public const string PARTICIPANT_ID = "participantId";
    public const string PROF_SEQ_NUMBER = "profSeqNo";
    public const string COURT_LEVEL_CD = "courtLevelCd";
    public const string IS_CRIMINAL = "isCriminal";
    public const string DOCUMENT_ID = "documentId";
    public const string DIVISION = "division";
    public const string IMAGE_ID = "imageId";
    public const string ORDER_ID = "orderId";

    public static readonly string[] AllKeys =
    [
        PHYSICAL_FILE_ID,
        COURT_CLASS_CD,
        JUDGE_ID,
        APPEARANCE_ID,
        PARTICIPANT_ID,
        PROF_SEQ_NUMBER,
        COURT_LEVEL_CD,
        IS_CRIMINAL,
        DOCUMENT_ID,
        DIVISION,
        IMAGE_ID,
        ORDER_ID
    ];

    // Keys become Mongo field paths (Labels.<key>), so they must not be able to nest or start an operator.
    public static bool IsValidKey(string key) =>
        !string.IsNullOrWhiteSpace(key) && !key.Contains('.') && !key.StartsWith('$');
}
