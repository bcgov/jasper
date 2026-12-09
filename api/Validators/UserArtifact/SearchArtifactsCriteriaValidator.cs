using System.Linq;
using FluentValidation;
using Scv.Db.Contants;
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
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .WithMessage("LabelMatches must not be empty.")
            .Must(labels => labels.Keys.All(LabelConstants.AllKeys.Contains))
            .WithMessage("LabelMatches contains unsupported label keys.");
    }
}
