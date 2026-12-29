using System;
using System.Threading.Tasks;
using FluentValidation.TestHelper;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;
using Scv.Api.Validators.Order;
using Scv.Core.ContractResolver;
using Scv.Models.Order;
using Xunit;

namespace tests.api.Validators.Order;

public class OrderReviewDtoValidatorTests
{
    private readonly OrderReviewDtoValidator _validator;

    // %PDF file signature.
    private static readonly string ValidPdfBase64 = Convert.ToBase64String([0x25, 0x50, 0x44, 0x46]);
    // PNG file signature (unsupported type).
    private static readonly string InvalidTypeBase64 = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]);
    // Word file signature.
    private static readonly string ValidWordBase64 = Convert.ToBase64String([0x50, 0x4B, 0x03, 0x04]);

    public OrderReviewDtoValidatorTests()
    {
        _validator = new OrderReviewDtoValidator();
    }

    #region DocumentData Validation Tests

    [Fact]
    public async Task Validate_ShouldHaveError_WhenDocumentDataIsInvalidType()
    {
        var dto = new OrderReviewDto { DocumentData = InvalidTypeBase64 };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldHaveValidationErrorFor(o => o.DocumentData)
            .WithErrorMessage("Signed document must be a valid PDF, Word Document (.doc or .docx).");
    }

    [Fact]
    public async Task Validate_ShouldNotHaveError_WhenDocumentDataIsValidType()
    {
        var dto = new OrderReviewDto { DocumentData = ValidPdfBase64 };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldNotHaveValidationErrorFor(o => o.DocumentData);
    }

    [Fact]
    public async Task Validate_ShouldNotHaveError_WhenDocumentDataIsEmpty()
    {
        var dto = new OrderReviewDto { DocumentData = null };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldNotHaveValidationErrorFor(o => o.DocumentData);
    }

    #endregion

    #region SupportingDocumentData Validation Tests

    [Fact]
    public async Task Validate_ShouldHaveError_WhenSupportingDocumentDataIsInvalidType()
    {
        var dto = new OrderReviewDto { SupportingDocumentData = InvalidTypeBase64 };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldHaveValidationErrorFor(o => o.SupportingDocumentData)
            .WithErrorMessage("Supporting document must be a valid Word Document (.doc or .docx).");
    }

    [Fact]
    public async Task Validate_ShouldHaveError_WhenSupportingDocumentDataIsPdf()
    {
        var dto = new OrderReviewDto { SupportingDocumentData = ValidPdfBase64 };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldHaveValidationErrorFor(o => o.SupportingDocumentData)
            .WithErrorMessage("Supporting document must be a valid Word Document (.doc or .docx).");
    }

    [Fact]
    public async Task Validate_ShouldNotHaveError_WhenSupportingDocumentDataIsValidType()
    {
        var dto = new OrderReviewDto { SupportingDocumentData = ValidWordBase64 };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldNotHaveValidationErrorFor(o => o.SupportingDocumentData);
    }

    [Fact]
    public async Task Validate_ShouldNotHaveError_WhenSupportingDocumentDataIsEmpty()
    {
        var dto = new OrderReviewDto { SupportingDocumentData = null };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldNotHaveValidationErrorFor(o => o.SupportingDocumentData);
    }

    #endregion

    #region Status Validation Tests

    [Theory]
    [InlineData(OrderStatus.Approved)]
    [InlineData(OrderStatus.Unapproved)]
    [InlineData(OrderStatus.AwaitingDocumentation)]
    [InlineData(OrderStatus.OrderMade)]
    public async Task Validate_ShouldNotHaveError_WhenStatusIsValidReviewStatus(OrderStatus status)
    {
        var dto = new OrderReviewDto { Status = status };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldNotHaveValidationErrorFor(o => o.Status);
    }

    [Fact]
    public async Task Validate_ShouldHaveError_WhenStatusIsPending()
    {
        var dto = new OrderReviewDto { Status = OrderStatus.Pending };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldHaveValidationErrorFor(o => o.Status)
            .WithErrorMessage("Status must be a valid review OrderStatus value.");
    }

    [Fact]
    public async Task Validate_ShouldHaveError_WhenStatusIsOutsideEnumRange()
    {
        var dto = new OrderReviewDto { Status = (OrderStatus)999 };

        var result = await _validator.TestValidateAsync(dto);

        result.ShouldHaveValidationErrorFor(o => o.Status)
            .WithErrorMessage("Status must be a valid review OrderStatus value.");
    }

    #endregion

    #region Null Payload Validation Tests

    [Fact]
    public async Task Validate_ShouldHaveError_WhenPayloadIsNull()
    {
        var result = await _validator.TestValidateAsync((OrderReviewDto)null);

        result.ShouldHaveValidationErrorFor(o => o)
            .WithErrorMessage("Order review payload is required.");
    }

    #endregion

    [Theory]
    [InlineData("""{"status":"Approved","signed":true}""")]
    [InlineData("""{"Status":"Approved","Signed":true,"DeskOrderDetails":null}""")]
    public void Deserialize_LegacyReviews_DoNotHaveStructuredDetails(string json)
    {
        var review = DeserializeReview(json);

        Assert.Equal(OrderStatus.Approved, review.Status);
        Assert.True(review.Signed);
        Assert.Null(review.DeskOrderDetails);
        Assert.True(_validator.Validate(review).IsValid);
    }

    [Fact]
    public void Deserialize_StructuredReview_PreservesPlainTextAndTermOrder()
    {
        var review = DeserializeReview("""
            {
                "status": "OrderMade",
                "signed": false,
                "comments": "Notify the applicant.",
                "deskOrderDetails": {
                    "reasons": "2026-01-12T10:00:00.000+01:00",
                    "directions": "Notify the parties.",
                    "orderTerms": ["Provide disclosure:\n1. Returns.\n2. Statements.", "2026-01-12T10:00:00.000+01:00"],
                    "isClerkToSign": true
                }
            }
            """);

        Assert.Equal(OrderStatus.OrderMade, review.Status);
        Assert.False(review.Signed);
        Assert.Equal("Notify the applicant.", review.Comments);
        Assert.Equal("2026-01-12T10:00:00.000+01:00", review.DeskOrderDetails!.Reasons);
        Assert.Equal("Notify the parties.", review.DeskOrderDetails.Directions);
        Assert.Equal(new[] { "Provide disclosure:\n1. Returns.\n2. Statements.", "2026-01-12T10:00:00.000+01:00" }, review.DeskOrderDetails.OrderTerms);
        Assert.True(review.DeskOrderDetails.IsClerkToSign);
        Assert.True(_validator.Validate(review).IsValid);
    }

    [Fact]
    public void Deserialize_StructuredReview_AcceptsSnakeCaseAndAnEmptyArray()
    {
        var review = DeserializeReview("""
            {"status":"OrderMade","desk_order_details":{"order_terms":[],"is_clerk_to_sign":false}}
            """);

        Assert.Empty(review.DeskOrderDetails!.OrderTerms);
        Assert.False(review.DeskOrderDetails.IsClerkToSign);
        Assert.True(_validator.Validate(review).IsValid);
    }

    [Theory]
    [InlineData("""{"reasons":"Reasons only."}""", null)]
    [InlineData("""{"directions":"Directions only."}""", null)]
    [InlineData("""{"orderTerms":["One term."]}""", null)]
    [InlineData("""{"orderTerms":["Same.\n1. Item.","Same.\n1. Item."]}""", null)]
    [InlineData("""{}""", null)]
    [InlineData("""{"orderTerms":[""]}""", "Order term 1 cannot be empty.")]
    [InlineData("""{"orderTerms":[null]}""", "Order term 1 cannot be empty.")]
    [InlineData("""{"orderTerms":["Valid."," \t\n","Also valid."]}""", "Order term 2 cannot be empty.")]
    public void Validate_StructuredReview_SeparatesOptionalSectionsFromBlankTerms(string details, string error)
    {
        var review = DeserializeReview($$"""{"status":"OrderMade","deskOrderDetails":{{details}}}""");

        var result = _validator.Validate(review);

        if (error == null)
        {
            Assert.True(result.IsValid);
        }
        else
        {
            Assert.Equal(error, Assert.Single(result.Errors).ErrorMessage);
        }
    }

    [Theory]
    [InlineData("""{"orderTerms":null}""", "Order terms must be an array of strings.")]
    [InlineData("""{"orderTerms":"not an array"}""", "Order terms must be an array of strings.")]
    [InlineData("""{"orderTerms":["Valid.",23]}""", "Order term 2 must be a string.")]
    [InlineData("""{"orderTerms":[{"text":"private wording","sequenceNumber":1}]}""", "Order term 1 must be a string.")]
    [InlineData("""{"orderTerms":[true]}""", "Order term 1 must be a string.")]
    public void Deserialize_StructuredReview_RejectsWrongTermJsonTypes(string details, string error)
    {
        var exception = Assert.Throws<JsonSerializationException>(() =>
            DeserializeReview($$"""{"status":"OrderMade","deskOrderDetails":{{details}}}"""));

        Assert.Contains(error, exception.Message);
        Assert.DoesNotContain("private wording", exception.Message);
    }

    [Theory]
    [InlineData(OrderStatus.Approved, false, false, false, nameof(OrderReviewDto.Status))]
    [InlineData(OrderStatus.Pending, false, false, false, nameof(OrderReviewDto.Status))]
    [InlineData(OrderStatus.OrderMade, true, false, false, nameof(OrderReviewDto.Signed))]
    [InlineData(OrderStatus.OrderMade, false, true, false, nameof(OrderReviewDto.DocumentData))]
    [InlineData(OrderStatus.OrderMade, false, false, true, nameof(OrderReviewDto.SupportingDocumentData))]
    public void Validate_StructuredReview_RejectsIncompatibleStatusOrRepresentation(
        OrderStatus status, bool signed, bool hasSignedDocument, bool hasSupportingDocument, string field)
    {
        var review = new OrderReviewDto
        {
            DeskOrderDetails = new(),
            Status = status,
            Signed = signed,
            DocumentData = hasSignedDocument ? ValidPdfBase64 : null,
            SupportingDocumentData = hasSupportingDocument ? ValidWordBase64 : null
        };

        var result = _validator.Validate(review);

        Assert.Equal(field, Assert.Single(result.Errors).PropertyName);
    }

    private static OrderReviewDto DeserializeReview(string json) =>
        JsonConvert.DeserializeObject<OrderReviewDto>(json, new JsonSerializerSettings
        {
            ContractResolver = new SafeContractResolver { NamingStrategy = new CamelCaseNamingStrategy() },
            Converters = { new StringEnumConverter() },
            NullValueHandling = NullValueHandling.Ignore
        });
}
