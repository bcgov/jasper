using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Mapster;
using MapsterMapper;
using Moq;
using Scv.Api.Services;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models;
using Xunit;

namespace tests.api.Services;

public class OrderTermTemplateServiceTests
{
    private static readonly DateOnly BusinessDate = new(2026, 12, 17);
    private readonly Mock<IRepositoryBase<OrderTermTemplate>> _repository = new(MockBehavior.Strict);

    [Theory]
    [InlineData(-1, null, true)]
    [InlineData(0, null, true)]
    [InlineData(1, null, false)]
    [InlineData(-1, -1, false)]
    [InlineData(-1, 0, true)]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, true)]
    [InlineData(1, 2, false)]
    public async Task GetAvailableTemplatesAsync_FiltersByInclusiveBusinessDate(
        int effectiveOffset, int? expiryOffset, bool expectedAvailable)
    {
        var template = CreateTemplate("D01");
        template.EffectiveDate = BusinessDate.AddDays(effectiveOffset);
        template.ExpiryDate = expiryOffset.HasValue ? BusinessDate.AddDays(expiryOffset.Value) : null;
        SetRepositoryResults(template);
        var service = CreateService(new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero));

        var result = await service.GetAvailableTemplatesAsync(CancellationToken.None);

        if (expectedAvailable)
        {
            Assert.Equal(template.Id, Assert.Single(result).Id);
        }
        else
        {
            Assert.Empty(result);
        }
    }

    [Theory]
    [InlineData(6, "D01")]
    [InlineData(7, "D02")]
    public async Task GetAvailableTemplatesAsync_ChangesAvailabilityAtMidnightInBc(int utcHour, string expectedCode)
    {
        var lastDay = CreateTemplate("D01");
        lastDay.ExpiryDate = BusinessDate;
        var firstDay = CreateTemplate("D02");
        firstDay.EffectiveDate = BusinessDate.AddDays(1);
        SetRepositoryResults(lastDay, firstDay);
        var service = CreateService(new DateTimeOffset(2026, 12, 18, utcHour, utcHour == 6 ? 59 : 0, 0, TimeSpan.Zero));

        var result = await service.GetAvailableTemplatesAsync(CancellationToken.None);

        Assert.Equal(expectedCode, Assert.Single(result).TermCode);
    }

    [Fact]
    public async Task GetAvailableTemplatesAsync_ReturnsMappedTermsInNaturalOrderWithoutDroppingDuplicateCodes()
    {
        var richText = CreateTemplate("D23A", "first");
        richText.TermText = "<div><strong>Judge\u2019s term</strong></div>\r\n<div>&nbsp;</div>";
        richText.TermTitle = "Remote attendance";
        SetRepositoryResults(
            CreateTemplate("D23B"), CreateTemplate("D2"), CreateTemplate("D10"),
            CreateTemplate("D23A", "second"), CreateTemplate("D23"), CreateTemplate("D02"),
            richText, CreateTemplate("D999999999999999999999"), CreateTemplate("D1000000000000000000000"),
            CreateTemplate("Multi2B10"), CreateTemplate("Multi2B2"));
        var service = CreateService(new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero));

        var result = await service.GetAvailableTemplatesAsync(CancellationToken.None);

        Assert.Equal(
            new[] { "D02", "D2", "D10", "D23", "D23A", "D23A", "D23B", "D999999999999999999999", "D1000000000000000000000", "Multi2B2", "Multi2B10" },
            result.Select(template => template.TermCode));
        Assert.Equal(new[] { "first", "second" }, result.Where(template => template.TermCode == "D23A").Select(template => template.Id));
        Assert.Equal(new OrderTermTemplateDto
        {
            Id = richText.Id,
            TermCode = richText.TermCode,
            TermPart = richText.TermPart,
            TermTopic = richText.TermTopic,
            TermTitle = richText.TermTitle,
            TermText = richText.TermText
        }, result[4]);
    }

    [Fact]
    public async Task GetAvailableTemplatesAsync_ReturnsEmptyForEmptyCollection()
    {
        SetRepositoryResults();
        var service = CreateService(new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero));

        Assert.Empty(await service.GetAvailableTemplatesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task GetAvailableTemplatesAsync_PropagatesRepositoryFailure()
    {
        var failure = new InvalidOperationException("Query failed");
        _repository.Setup(repo => repo.FindAsync(It.IsAny<Expression<Func<OrderTermTemplate, bool>>>()))
            .ThrowsAsync(failure);
        var service = CreateService(new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAvailableTemplatesAsync(CancellationToken.None));

        Assert.Same(failure, exception);
    }

    private void SetRepositoryResults(params OrderTermTemplate[] records) =>
        _repository.Setup(repo => repo.FindAsync(It.IsAny<Expression<Func<OrderTermTemplate, bool>>>()))
            .Returns((Expression<Func<OrderTermTemplate, bool>> predicate) =>
                Task.FromResult<IEnumerable<OrderTermTemplate>>(records.Where(predicate.Compile()).ToList()));

    private OrderTermTemplateService CreateService(DateTimeOffset utcNow) =>
        new(_repository.Object, new Mapper(new TypeAdapterConfig()), new FixedTimeProvider(utcNow));

    private static OrderTermTemplate CreateTemplate(string code, string id = null) => new()
    {
        Id = id ?? code,
        TermCode = code,
        TermPart = "Case management",
        TermTopic = "Attendance",
        TermTitle = "Term",
        TermText = "<div>Template text</div>",
        EffectiveDate = BusinessDate
    };

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
