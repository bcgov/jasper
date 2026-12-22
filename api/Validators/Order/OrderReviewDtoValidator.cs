using System.Linq;
using FluentValidation;
using FluentValidation.Results;
using Scv.Core.Helpers;
using Scv.Models.Order;

namespace Scv.Api.Validators.Order;

public class OrderReviewDtoValidator : AbstractValidator<OrderReviewDto>
{
    private static readonly OrderStatus[] ValidReviewStatuses =
    {
        OrderStatus.Approved,
        OrderStatus.Unapproved,
        OrderStatus.AwaitingDocumentation,
        OrderStatus.OrderMade
    };

    public OrderReviewDtoValidator()
    {
        When(x => x.DeskOrderDetails is null, () =>
        {
            RuleFor(x => x.DocumentData)
                .Must(documentData => DocumentHelper.IsPdfOrWordDocumentBase64(documentData))
                .When(x => !string.IsNullOrWhiteSpace(x.DocumentData))
                .WithMessage("Signed document must be a valid PDF, Word Document (.doc or .docx).");

            RuleFor(x => x.SupportingDocumentData)
                .Must(supportingDoc => DocumentHelper.IsWordDocumentBase64(supportingDoc))
                .When(x => !string.IsNullOrWhiteSpace(x.SupportingDocumentData))
                .WithMessage("Supporting document must be a valid Word Document (.doc or .docx).");

            RuleFor(x => x.Status)
                .Must(status => ValidReviewStatuses.Contains(status))
                .WithMessage("Status must be a valid review OrderStatus value.");
        }).Otherwise(() =>
        {
            RuleFor(x => x.Status)
                .Equal(OrderStatus.OrderMade)
                .WithMessage("A structured Family Desk Order must have status OrderMade.");

            RuleFor(x => x.Signed)
                .Equal(false)
                .WithMessage("A structured Family Desk Order cannot be signed.");

            RuleFor(x => x.DocumentData)
                .Must(string.IsNullOrWhiteSpace)
                .WithMessage("A structured Family Desk Order cannot include signed document data.");

            RuleFor(x => x.SupportingDocumentData)
                .Must(string.IsNullOrWhiteSpace)
                .WithMessage("A structured Family Desk Order cannot include a supporting Word document.");

            RuleFor(x => x.DeskOrderDetails!.OrderTerms)
                .Cascade(CascadeMode.Stop)
                .NotNull()
                .WithMessage("Order terms must be an array of strings.")
                .Custom((terms, context) =>
                {
                    for (var index = 0; index < terms.Length; index++)
                    {
                        if (string.IsNullOrWhiteSpace(terms[index]))
                        {
                            var position = index + 1;
                            context.AddFailure($"DeskOrderDetails.OrderTerms[{position}]", $"Order term {position} cannot be empty.");
                        }
                    }
                });
        });
    }

    protected override bool PreValidate(ValidationContext<OrderReviewDto> context, ValidationResult result)
    {
        if (context.InstanceToValidate == null)
        {
            result.Errors.Add(new ValidationFailure(string.Empty, "Order review payload is required."));
            return false;
        }

        return true;
    }
}
