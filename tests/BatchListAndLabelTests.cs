using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;
using Microsoft.EntityFrameworkCore;

public sealed class BatchListAndLabelTests
{
    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(1000001, 10)]
    public void Batch_paging_rejects_invalid_bounds(int page, int size) =>
        Assert.Throws<FactoryException>(() => ProductionService.ValidateBatchPage(page, size));

    [Fact]
    public void Batch_search_and_line_filters_translate_to_PostgreSql_before_paging()
    {
        using var db = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>()
            .UseNpgsql("Host=localhost;Database=translation_only;Username=postgres").Options);
        var service = new ProductionService(db, null!, TimeProvider.System, null!);
        var sql = service.BatchListQuery(" sku001 ", " A ")
            .OrderByDescending(x => x.ProductionDate).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(120).Take(20).ToQueryString();
        Assert.Contains("WHERE", sql);
        Assert.Contains("ProductionLine", sql);
        Assert.Contains("SKU001", sql);
        Assert.Contains("upper", sql);
        Assert.Contains("ProductName", sql);
        Assert.Contains("LIMIT", sql);
        Assert.Contains("OFFSET", sql);
        ProductionService.ValidateBatchPage(7, 20);
    }

    [Fact]
    public void Carton_print_renders_only_the_existing_carton_QR()
    {
        var batch = new FactoryProductionBatch { Code = "BID-EXISTING", UnitsPerCarton = 12,
            ProductionDate = new(2026, 12, 31), ExpirationDate = new(2027, 12, 31) };
        var carton = new FactoryCarton { Code = "CID-EXISTING" };
        var trace = new SourceTrace(batch, "SKU001", null, carton, null,
            [new FactoryProductUnit { Code = "UID-NOT-TO-PRINT" }], [carton.Code], []);
        var html = FactoryLabels.Carton(trace);
        Assert.Contains("CID-EXISTING", html);
        Assert.Contains("CARTON", html);
        Assert.Equal(1, html.Split("<article>").Length - 1);
        Assert.DoesNotContain("UID-NOT-TO-PRINT", html);
        Assert.Throws<FactoryException>(() => FactoryLabels.Carton(trace with { Carton = null }));
    }
}
