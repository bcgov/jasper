#nullable enable

using System;
using FluentValidation;
using MongoDB.Bson;
using Scv.Api.Models;
using Scv.Models.Order;

namespace Scv.Api.Validators.Order;

public sealed class OrderSearchRequestValidator : AbstractValidator<OrderSearchRequest>
{
    public OrderSearchRequestValidator()
    {
        RuleFor(request => request.OrderId)
            .Must(id => id is null || ObjectId.TryParse(id, out _))
            .WithMessage("Invalid id.");

        RuleFor(request => request.OrderTypeCode)
            .Must(type => type is null || IsOrderType(type.ToUpperInvariant()))
            .WithMessage("Order type must be PFA, PFM, PSC or PSM.");

        RuleFor(request => request.PriorityCode)
            .Must(priority => priority is null || PriorityTypeDescriptor.IsPriority(priority)
                || string.Equals(priority, OrderSearchRequest.NoPriority, StringComparison.OrdinalIgnoreCase))
            .WithMessage("Priority must be OTHR, CRTD, PRO or NoPriority.");

        RuleFor(request => request.Status).IsInEnum();
        RuleFor(request => request.SubmitStatus).IsInEnum();
        RuleFor(request => request.SortField).IsInEnum();

        RuleFor(request => request.Page).GreaterThan(0);
        RuleFor(request => request.PageSize).GreaterThan(0);
        RuleFor(request => request.Page)
            .Must((request, page) => ((long)page - 1) * request.PageSize <= int.MaxValue)
            .When(request => request.Page > 0 && request.PageSize > 0)
            .WithMessage("The requested page and page size exceed the supported offset.");

        RuleFor(request => request.ReceivedFrom)
            .NotEqual(DateOnly.MaxValue)
            .When(request => request.ReceivedTo is null)
            .WithMessage("The day after ReceivedFrom must be representable when ReceivedTo is omitted.");

        RuleFor(request => request.ReceivedTo)
            .NotEqual(DateOnly.MaxValue)
            .WithMessage("The day after ReceivedTo must be representable.");
        RuleFor(request => request.ReceivedTo)
            .Must((request, receivedTo) => receivedTo is null || request.ReceivedFrom is null
                || receivedTo.Value >= request.ReceivedFrom.Value)
            .WithMessage("ReceivedTo must be on or after ReceivedFrom.");
    }

    private static bool IsOrderType(string type) =>
        CourtListTypeDescriptor.IsOrder(type) || CourtListTypeDescriptor.IsDeskOrder(type);
}
