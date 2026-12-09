using System.Collections.Generic;
using FluentValidation.TestHelper;
using Scv.Api.Validators.UserArtifact;
using Scv.Db.Contants;
using Scv.Models.UserArtifacts;
using Xunit;

namespace tests.api.Validators.UserArtifact;

public class SearchArtifactsCriteriaValidatorTests
{
    private readonly SearchArtifactsCriteriaValidator _validator = new();

    private static SearchArtifactsCriteria GetMockCriteria() => new()
    {
        ArtifactType = ArtifactType.Note,
        LabelMatches = new Dictionary<string, string> { [LabelConstants.PHYSICAL_FILE_ID] = "123" }
    };

    [Theory]
    [InlineData(ArtifactType.Note)]
    [InlineData(ArtifactType.Annotation)]
    public void Validate_WhenCriteriaIsValid_ShouldPass(ArtifactType artifactType)
    {
        var criteria = GetMockCriteria();
        criteria.ArtifactType = artifactType;

        var result = _validator.TestValidate(criteria);

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Validate_WhenArtifactTypeIsNull_ShouldHaveError()
    {
        var criteria = GetMockCriteria();
        criteria.ArtifactType = null;

        var result = _validator.TestValidate(criteria);

        result.ShouldHaveValidationErrorFor(x => x.ArtifactType)
            .WithErrorMessage("ArtifactType is required.");
    }

    [Fact]
    public void Validate_WhenArtifactTypeIsUndefined_ShouldHaveError()
    {
        var criteria = GetMockCriteria();
        criteria.ArtifactType = (ArtifactType)999;

        var result = _validator.TestValidate(criteria);

        result.ShouldHaveValidationErrorFor(x => x.ArtifactType)
            .WithErrorMessage("ArtifactType must be either Note or Annotation.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a.b")]
    [InlineData("$where")]
    [InlineData("unknownKey")]
    public void Validate_WhenLabelKeyIsInvalid_ShouldHaveError(string key)
    {
        var criteria = GetMockCriteria();
        criteria.LabelMatches = new Dictionary<string, string> { [key] = "value" };

        var result = _validator.TestValidate(criteria);

        result.ShouldHaveValidationErrorFor(x => x.LabelMatches)
            .WithErrorMessage("LabelMatches contains unsupported label keys.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Validate_WhenLabelMatchesIsNullOrEmpty_ShouldHaveError(bool useNull)
    {
        var criteria = GetMockCriteria();
        criteria.LabelMatches = useNull ? null : [];

        var result = _validator.TestValidate(criteria);

        result.ShouldHaveValidationErrorFor(x => x.LabelMatches)
            .WithErrorMessage("LabelMatches must not be empty.");
    }
}
