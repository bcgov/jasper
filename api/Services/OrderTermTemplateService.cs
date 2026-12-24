using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MapsterMapper;
using Scv.Core.Helpers;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models;

namespace Scv.Api.Services;

public interface IOrderTermTemplateService
{
    Task<IReadOnlyList<OrderTermTemplateDto>> GetAvailableTemplatesAsync(CancellationToken cancellationToken);
}

public sealed class OrderTermTemplateService(
    IRepositoryBase<OrderTermTemplate> repository,
    IMapper mapper,
    TimeProvider timeProvider = null) : IOrderTermTemplateService
{
    private static readonly IComparer<string> TermCodeComparer = Comparer<string>.Create((left, right) =>
        CultureInfo.InvariantCulture.CompareInfo.Compare(left, right, CompareOptions.NumericOrdering));

    public async Task<IReadOnlyList<OrderTermTemplateDto>> GetAvailableTemplatesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(
            (timeProvider ?? TimeProvider.System).GetUtcNow(), BcTimeZone.Instance).DateTime);
        var templates = await repository.FindAsync(template =>
            template.EffectiveDate <= today &&
            (template.ExpiryDate == null || template.ExpiryDate >= today));
        cancellationToken.ThrowIfCancellationRequested();

        return templates
            .OrderBy(template => template.TermCode, TermCodeComparer)
            .ThenBy(template => template.TermCode, StringComparer.Ordinal)
            .ThenBy(template => template.Id, StringComparer.Ordinal)
            .Select(template => mapper.Map<OrderTermTemplateDto>(template))
            .ToList();
    }
}
