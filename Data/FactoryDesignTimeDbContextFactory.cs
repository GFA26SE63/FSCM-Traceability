using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Fscm.Traceability.Data;

public sealed class FactoryDesignTimeDbContextFactory : IDesignTimeDbContextFactory<FactoryDbContext>
{
    public FactoryDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<FactoryDbContext>()
        .UseNpgsql("Host=127.0.0.1;Database=fscm_factory_design;Username=fscm_design").Options);
}
