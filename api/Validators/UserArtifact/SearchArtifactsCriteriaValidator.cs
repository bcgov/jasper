using FluentValidation;
using Scv.Models.UserArtifacts;

namespace Scv.Api.Validators.UserArtifact;

public class SearchArtifactsCriteriaValidator : AbstractValidator<SearchArtifactsCriteria>
{
    public SearchArtifactsCriteriaValidator()
    {
        RuleFor(x => x.ArtifactType)
            .NotNull()
            .WithMessage("ArtifactType is required.")
            .Must(x => x == ArtifactType.Note || x == ArtifactType.Annotation)
            .WithMessage("ArtifactType must be either Note or Annotation.");

        RuleFor(x => x.LabelMatches)
            .NotEmpty()
            .WithMessage("LabelMatches must not be empty.");
    }
}
