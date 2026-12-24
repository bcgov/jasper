using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scv.Db.Contexts;

namespace Scv.Db.Seeders;

public class OrderTermTemplateSeeder(ILogger<OrderTermTemplateSeeder> logger) : SeederBase<JasperDbContext>(logger)
{
    public override int Order => 10;

    protected override async Task ExecuteAsync(JasperDbContext context)
    {
        if (await context.OrderTermTemplates.AsNoTracking().FirstOrDefaultAsync() != null)
        {
            return;
        }

        Logger.LogInformation("\tAdding order term templates...");
        await context.OrderTermTemplates.AddRangeAsync(OrderTermTemplateSeedData.CreateTemplates());
        await context.SaveChangesAsync();
    }
}
