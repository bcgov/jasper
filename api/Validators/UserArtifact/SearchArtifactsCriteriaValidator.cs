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
            .WithMessage("LabelMatches contains unsupported label keys.")
            .Must(labels => labels.Values.All(value => value is not null))
            .WithMessage("LabelMatches cannot contain null values.");

        RuleFor(x => x.DocumentId)
            .Must(documentId => documentId is null || !string.IsNullOrWhiteSpace(documentId))
            .WithMessage("DocumentId cannot be empty or whitespace.");

        RuleFor(x => x.DocumentId)
            .Empty()
            .When(x => x.ArtifactType == ArtifactType.Note)
            .WithMessage("DocumentId can only be used when searching annotations.");

        RuleFor(x => x.DocumentKey)
            .Must(value => value == null || !string.IsNullOrWhiteSpace(value))
            .WithMessage("DocumentKey cannot be empty or whitespace.");

        RuleFor(x => x.DocumentKey)
            .Empty()
            .When(x => x.ArtifactType != ArtifactType.Annotation)
            .WithMessage("DocumentKey can only be used when searching annotations.");

        RuleFor(x => x.Content)
            .Must(content => content is null || !string.IsNullOrWhiteSpace(content))
            .WithMessage("Content cannot be empty or whitespace.");

        RuleFor(x => x.Content)
            .Empty()
            .When(x => x.ArtifactType == ArtifactType.Annotation)
            .WithMessage("Content can only be used when searching notes.");
    }
}
