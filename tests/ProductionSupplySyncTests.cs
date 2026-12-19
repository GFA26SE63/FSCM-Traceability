using System.Security.Cryptography;
using System.Text.Json;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;

public sealed class ProductionSupplySyncTests
{
    // Cross-repository wire fixture, also exercised by ProductionSupplyCacheTests in FSCM.
    private static readonly ProductionSupply Sample = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Guid.Parse("33333333-3333-3333-3333-333333333333"), 37, new(2027, 1, 4),
        Guid.Parse("44444444-4444-4444-4444-444444444444"), 2, "Published", 40, 3);

    [Fact]
    public void Digests_are_stable_across_services_and_include_receipts_without_a_plan_revision()
    {
        var start = ProductionSupplySync.Compare([Sample], []);
        Assert.Equal("iFHDItdqa/vYWhHVFD1M73GoSg2sQePhl5emEapPvvw=", Convert.ToBase64String(start.Digest));
        var paidIn = Sample with { Quantity = 21, ReceivedQuantity = 19 };
        var next = ProductionSupplySync.Compare([paidIn], Cursor(start));
        Assert.Equal(paidIn, Assert.Single(next.Replacements[112]));
        Assert.Equal("9Y4cAq10qk5LcYvDfKGYv0AaPLvLcdmoiTspbnIskAw=", Convert.ToBase64String(next.Digest));
        var removed = ProductionSupplySync.Compare([], Cursor(next));
        Assert.Empty(removed.Replacements[112]);
        Assert.Equal("rX+sslhvxulmwATX0dFrAk9YBf98tHx6hdq9i0iJLKc=", Convert.ToBase64String(removed.Digest));
    }

    [Fact]
    public void Unchanged_year_sends_no_rows_and_moving_or_cancelling_one_release_sends_only_affected_weeks()
    {
        var year = Enumerable.Range(0, 365).Select(day => Sample with {
            Id = Guid.NewGuid(), ReadyAtWarehouseDate = Sample.ReadyAtWarehouseDate.AddDays(day)
        }).ToArray();
        var start = ProductionSupplySync.Compare(year, []);
        var current = Cursor(start);
        Assert.Empty(ProductionSupplySync.Compare(year.Reverse().ToArray(), current).Replacements);

        year[0] = year[0] with { Quantity = 0, Status = "Cancelled", Version = 3 };
        year[1] = year[1] with { ReadyAtWarehouseDate = Sample.ReadyAtWarehouseDate.AddDays(14) };
        var delta = ProductionSupplySync.Compare(year, current);
        Assert.Equal(2, delta.Replacements.Count);
        Assert.Contains(year[0], delta.Replacements[112]);
        Assert.DoesNotContain(delta.Replacements[112], row => row.Id == year[1].Id);
        Assert.Contains(year[1], delta.Replacements[114]);
        Assert.Equal(14, delta.Replacements.Values.Sum(week => week.Length));
        Assert.Equal(ProductionSupplySync.Compare(year, []).Digest, delta.Digest);
    }

    [Fact]
    public void Manufacturing_day_change_in_the_same_delivery_week_is_sent_once()
    {
        var first = Sample with { ProductionDate = new DateOnly(2027, 1, 2) };
        var changed = first with { ProductionDate = first.ProductionDate!.Value.AddDays(1) };
        var patch = ProductionSupplySync.Compare([changed], Cursor(ProductionSupplySync.Compare([first], [])));
        Assert.Equal("YP6O2lE+IhS2i/2+zpyDud8QAmcOYmZjslsrHrCHmhY=", Convert.ToBase64String(patch.Digest));
        Assert.Equal(changed, Assert.Single(patch.Replacements[112]));
        Assert.Empty(ProductionSupplySync.Compare([changed], Cursor(patch)).Replacements);
    }

    private static byte[] Cursor(ProductionSupplyChanges snapshot)
    {
        var hashes = new byte[4096];
        foreach (var (week, rows) in snapshot.Replacements)
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows, JsonSerializerOptions.Web)).CopyTo(hashes, 32 * week);
        return hashes;
    }
}
