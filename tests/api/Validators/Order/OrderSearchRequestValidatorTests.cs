using System;
using Scv.Api.Models;
using Scv.Api.Validators.Order;
using Scv.Models.Order;
using Xunit;

namespace tests.api.Validators.Order;

public sealed class OrderSearchRequestValidatorTests
{
    private readonly OrderSearchRequestValidator _validator = new();

    [Fact]
    public void AcceptsOmittedFiltersAndEveryDefinedStatusAndSortField()
    {
        Assert.True(_validator.Validate(new OrderSearchRequest()).IsValid);
        foreach (var status in Enum.GetValues<OrderStatus>())
        {
            Assert.True(_validator.Validate(new OrderSearchRequest { Status = status }).IsValid, status.ToString());
        }

        foreach (var status in Enum.GetValues<SubmitStatus>())
        {
            Assert.True(_validator.Validate(new OrderSearchRequest { SubmitStatus = status }).IsValid, status.ToString());
        }

        foreach (var sortField in Enum.GetValues<OrderSearchSortField>())
        {
            Assert.True(_validator.Validate(new OrderSearchRequest { SortField = sortField }).IsValid, sortField.ToString());
        }
    }

    [Theory]
    [InlineData("PFA", "OTHR")]
    [InlineData("PFM", "CRTD")]
    [InlineData("PSC", "PRO")]
    [InlineData("PSM", OrderSearchRequest.NoPriority)]
    public void AcceptsAllApprovedOrderTypesAndPriorityCodes(string type, string priority)
    {
        var result = _validator.Validate(new OrderSearchRequest { OrderTypeCode = type, PriorityCode = priority, Signed = false });

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void AcceptsPageSizeAtEitherBoundary(int pageSize)
    {
        Assert.True(_validator.Validate(new OrderSearchRequest { PageSize = pageSize }).IsValid);
    }

    [Theory]
    [InlineData(101)]
    [InlineData(int.MaxValue)]
    public void RejectsPageSizeAboveMaximum(int pageSize)
    {
        var result = _validator.Validate(new OrderSearchRequest { PageSize = pageSize });

        Assert.Equal(nameof(OrderSearchRequest.PageSize), Assert.Single(result.Errors).PropertyName);
    }
}
