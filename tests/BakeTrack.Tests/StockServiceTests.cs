using BakeTrack.Models;
using BakeTrack.Services;
using BakeTrack.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;

namespace BakeTrack.Tests;

[Collection(PostgresDatabaseCollection.Name)]
public sealed class StockServiceTests
{
    private const decimal MaxQuantity = 999999999999.999m;
    private readonly PostgresDatabaseFixture _fixture;

    public StockServiceTests(PostgresDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    private static async Task<(int IngredientId, string UserId)> SeedAsync(
        PostgresBakeryDbFactory factory, decimal quantity = 10m, bool active = true)
    {
        await using var db = await factory.CreateDbContextAsync();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new ApplicationUser
        {
            Id = suffix,
            UserName = $"stock-{suffix}@example.test",
            NormalizedUserName = $"STOCK-{suffix.ToUpperInvariant()}@EXAMPLE.TEST",
            Email = $"stock-{suffix}@example.test",
            NormalizedEmail = $"STOCK-{suffix.ToUpperInvariant()}@EXAMPLE.TEST",
            FullName = "Stock Test User",
            IsActive = active
        };
        var ingredient = new Ingredient
        {
            Name = $"Stock test {suffix}",
            Unit = "kg",
            QuantityInStock = quantity,
            LowStockThreshold = 1m
        };
        db.Users.Add(user);
        db.Ingredients.Add(ingredient);
        await db.SaveChangesAsync();
        return (ingredient.Id, user.Id);
    }

    private static async Task AssertStateAsync(PostgresBakeryDbFactory factory,
        int id, decimal expectedQuantity, int expectedTransactions)
    {
        await using var db = await factory.CreateDbContextAsync();
        var ingredient = await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == id);
        Assert.Equal(expectedQuantity, ingredient.QuantityInStock);
        Assert.Equal(expectedTransactions, await db.InventoryTransactions.CountAsync(t => t.IngredientId == id));
    }

    [Fact]
    public async Task RestockAsync_ValidDeliveries_PersistStockAndUserTraceability()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory);
        var service = new StockService(factory);
        var before = DateTime.UtcNow;
        Assert.True((await service.RestockAsync(id, 5.125m, userId)).Success);
        Assert.True((await service.RestockAsync(id, 2m, userId)).Success);
        await AssertStateAsync(factory, id, 17.125m, 2);
        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.InventoryTransactions.AsNoTracking()
            .Where(t => t.IngredientId == id).OrderBy(t => t.Id).ToListAsync();
        Assert.Equal(new[] { 5.125m, 2m }, rows.Select(t => t.QuantityChange).ToArray());
        Assert.All(rows, t =>
        {
            Assert.Equal(TransactionReasons.Restock, t.Reason);
            Assert.Equal(userId, t.RecordedByUserId);
            Assert.InRange(t.Date, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
        });
        var history = await service.GetTransactionsAsync(id);
        Assert.Equal(2, history.Count);
        Assert.All(history, t => Assert.Equal("Stock Test User", t.RecordedByName));
    }

    [Fact]
    public async Task RestockAsync_MinimumAndMaximum_Accepted()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory, 0m);
        var service = new StockService(factory);
        Assert.True((await service.RestockAsync(id, 0.001m, userId)).Success);
        Assert.True((await service.RestockAsync(id, MaxQuantity - 0.001m, userId)).Success);
        await AssertStateAsync(factory, id, MaxQuantity, 2);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("0.0001")]
    [InlineData("1.0001")]
    [InlineData("1000000000000")]
    public async Task RestockAsync_InvalidQuantity_DoesNotPersist(string value)
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory);
        var service = new StockService(factory);
        var quantity = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        var result = await service.RestockAsync(id, quantity, userId);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        await AssertStateAsync(factory, id, 10m, 0);
    }

    [Fact]
    public async Task RestockAsync_Overflow_DoesNotPersist()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory, MaxQuantity);
        var result = await new StockService(factory).RestockAsync(id, 0.001m, userId);
        Assert.False(result.Success);
        await AssertStateAsync(factory, id, MaxQuantity, 0);
    }

    [Fact]
    public async Task AdjustStockAsync_PositiveAndNegative_CanReachExactlyZero()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory);
        var service = new StockService(factory);
        Assert.True((await service.AdjustStockAsync(id, 2m, userId)).Success);
        Assert.True((await service.AdjustStockAsync(id, -12m, userId)).Success);
        await AssertStateAsync(factory, id, 0m, 2);
        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.InventoryTransactions.AsNoTracking().Where(t => t.IngredientId == id)
            .OrderBy(t => t.Id).ToListAsync();
        Assert.Equal(new[] { 2m, -12m }, rows.Select(t => t.QuantityChange).ToArray());
        Assert.All(rows, t =>
        {
            Assert.Equal(TransactionReasons.Adjustment, t.Reason);
            Assert.Equal(userId, t.RecordedByUserId);
        });
    }

    [Theory]
    [InlineData("-10.001")]
    [InlineData("0")]
    [InlineData("-0.0001")]
    public async Task AdjustStockAsync_InvalidChange_DoesNotPersist(string value)
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory);
        var result = await new StockService(factory).AdjustStockAsync(id,
            decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), userId);
        Assert.False(result.Success);
        await AssertStateAsync(factory, id, 10m, 0);
    }

    [Fact]
    public async Task RestockAsync_InvalidOrInactiveUser_DoesNotPersist()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, inactiveUserId) = await SeedAsync(factory, active: false);
        var service = new StockService(factory);
        Assert.False((await service.RestockAsync(id, 1m, "")).Success);
        Assert.False((await service.RestockAsync(id, 1m, Guid.NewGuid().ToString("N"))).Success);
        Assert.False((await service.RestockAsync(id, 1m, inactiveUserId)).Success);
        await AssertStateAsync(factory, id, 10m, 0);
    }

    [Fact]
    public async Task RestockAsync_MissingIngredient_DoesNotPersist()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory);
        var service = new StockService(factory);
        Assert.False((await service.RestockAsync(0, 1m, userId)).Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var missing = new Ingredient { Name = $"Deleted {Guid.NewGuid():N}", Unit = "kg" };
            db.Ingredients.Add(missing);
            await db.SaveChangesAsync();
            db.Ingredients.Remove(missing);
            await db.SaveChangesAsync();
            var missingId = missing.Id;
            Assert.False((await service.RestockAsync(missingId, 1m, userId)).Success);
            Assert.False(await db.InventoryTransactions.AnyAsync(t => t.IngredientId == missingId));
        }
        await AssertStateAsync(factory, id, 10m, 0);
    }

    [Fact]
    public async Task RecordWasteAsync_ValidWaste_RecordsNegativeChange()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory);
        var service = new StockService(factory);
        Assert.False((await service.RecordWasteAsync(id, -1m, userId)).Success);
        Assert.True((await service.RecordWasteAsync(id, 2m, userId)).Success);
        await AssertStateAsync(factory, id, 8m, 1);
        var row = Assert.Single(await service.GetTransactionsAsync(id));
        Assert.Equal(-2m, row.QuantityChange);
        Assert.Equal(TransactionReasons.Waste, row.Reason);
        Assert.Equal(userId, row.RecordedByUserId);
    }

    [Fact]
    public async Task UpdateDetailsAsync_StaleForm_DoesNotOverwriteNewStock()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var (id, userId) = await SeedAsync(factory);
        var ingredients = new IngredientService(factory);
        var stale = await ingredients.GetByIdAsync(id);
        Assert.NotNull(stale);
        Assert.True((await new StockService(factory).RestockAsync(id, 5m, userId)).Success);
        stale.Name += " updated";
        stale.ExpiryDate = new DateOnly(2027, 1, 15);
        Assert.True((await ingredients.UpdateDetailsAsync(stale)).Success);
        await AssertStateAsync(factory, id, 15m, 1);
        var updated = await ingredients.GetByIdAsync(id);
        Assert.NotNull(updated);
        Assert.Equal(stale.Name, updated.Name);
        Assert.Equal(stale.ExpiryDate, updated.ExpiryDate);
    }
}
