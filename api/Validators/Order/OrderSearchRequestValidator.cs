#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using FluentValidation;
using MongoDB.Bson;
using Scv.Api.Models;
using Scv.Models.Order;

namespace Scv.Api.Validators.Order;

public sealed class OrderSearchRequestValidator : AbstractValidator<OrderSearchRequest>
{
    internal const string ExportContextKey = "OrderSearchExport";

    public OrderSearchRequestValidator()
    {
        RuleFor(request => request.OrderId)
            .Must(id => id is null || ObjectId.TryParse(id, out _))
            .WithMessage("Invalid id.");

        RuleFor(request => request.OrderTypeCode)
            .Must(type => type is null || IsOrderType(type.ToUpperInvariant()))
            .WithMessage($"Order type must be {ListCodes(CourtListTypeDescriptor.ReportingTypes.Select(type => type.Code))}.");

        RuleFor(request => request.PriorityCode)
            .Must(priority => priority is null || OrderSearchRequest.PriorityCodes.Contains(priority, StringComparer.OrdinalIgnoreCase))
            .WithMessage($"Priority must be {ListCodes(OrderSearchRequest.PriorityCodes)}.");

        RuleFor(request => request.Status).IsInEnum();
        RuleFor(request => request.SubmitStatus).IsInEnum();
        RuleFor(request => request.SortField).IsInEnum();

        RuleFor(request => request.Page).GreaterThan(0);
        RuleFor(request => request.PageSize).GreaterThan(0)
            .LessThanOrEqualTo(100)
            .When((_, context) => !context.RootContextData.ContainsKey(ExportContextKey), ApplyConditionTo.CurrentValidator);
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
        CourtListTypeDescriptor.ReportingTypes.Any(option => option.Code == type);

    private static string ListCodes(IEnumerable<string> codes)
    {
        var values = codes.ToArray();
        return $"{string.Join(", ", values[..^1])} or {values[^1]}";
    }
}
