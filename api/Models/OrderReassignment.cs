#nullable enable

using System.ComponentModel.DataAnnotations;

namespace Scv.Api.Models;

public sealed record OrderReassignmentRequest(
    [Range(1, int.MaxValue)] int JudgeId);

public sealed record OrderReassignmentJudge(int JudgeId, string DisplayName, string? Email = null);

public sealed record OrderReassignmentResponse(int JudgeId, string JudgeName);
