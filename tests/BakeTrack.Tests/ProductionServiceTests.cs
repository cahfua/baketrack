using BakeTrack.Models;
using BakeTrack.Services;
using BakeTrack.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;

namespace BakeTrack.Tests;

[Collection(PostgresDatabaseCollection.Name)]
public sealed class ProductionServiceTests
{
    private readonly PostgresDatabaseFixture _fixture;

    public ProductionServiceTests(PostgresDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    private sealed record SeededBakeryData(
        string UserId,
        string BakerName,
        int ProductId,
        int FlourId,
        int SugarId);

    private static async Task<SeededBakeryData> SeedBakeryDataAsync(
        PostgresBakeryDbFactory factory,
        decimal flourStock = 10m,
        decimal sugarStock = 4m,
        int batchYield = 10,
        bool withRecipe = true,
        bool userActive = true)
    {
        await using var db = await factory.CreateDbContextAsync();

        var suffix = Guid.NewGuid().ToString("N");
        var bakerName = $"Baker {suffix[..8]}";

        var user = new ApplicationUser
        {
            Id = suffix,
            UserName = $"baker-{suffix}@example.test",
            NormalizedUserName = $"BAKER-{suffix.ToUpperInvariant()}@EXAMPLE.TEST",
            Email = $"baker-{suffix}@example.test",
            NormalizedEmail = $"BAKER-{suffix.ToUpperInvariant()}@EXAMPLE.TEST",
            FullName = bakerName,
            IsActive = userActive
        };

        var flour = new Ingredient
        {
            Name = $"QA Flour {suffix}",
            Unit = "kg",
            QuantityInStock = flourStock,
            LowStockThreshold = 1m
        };

        var sugar = new Ingredient
        {
            Name = $"QA Sugar {suffix}",
            Unit = "kg",
            QuantityInStock = sugarStock,
            LowStockThreshold = 1m
        };

        var product = new Product
        {
            Name = $"Integration Bread {suffix}",
            Category = "Bread",
            BatchYield = batchYield,
            Price = 2.50m,
            Description = "Sprint 3 production test product"
        };

        db.Users.Add(user);
        db.Ingredients.AddRange(flour, sugar);
        db.Products.Add(product);
        await db.SaveChangesAsync();

        if (withRecipe)
        {
            db.RecipeIngredients.AddRange(
                new RecipeIngredient
                {
                    ProductId = product.Id,
                    IngredientId = flour.Id,
                    QuantityRequired = 0.5m
                },
                new RecipeIngredient
                {
                    ProductId = product.Id,
                    IngredientId = sugar.Id,
                    QuantityRequired = 0.2m
                });

            await db.SaveChangesAsync();
        }

        return new SeededBakeryData(user.Id, bakerName, product.Id, flour.Id, sugar.Id);
    }

    [Fact]
    public async Task PreviewAsync_ValidBatches_CalculatesRequirementsWithoutModifyingDatabase()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory);

        var service = new ProductionService(factory);
        var result = await service.PreviewAsync(seeded.ProductId, 3);

        Assert.True(result.Success);
        var preview = Assert.IsType<ProductionPreview>(result.Value);
        Assert.Equal(seeded.ProductId, preview.ProductId);
        Assert.Equal(3, preview.Batches);
        Assert.Equal(10, preview.BatchYield);
        Assert.Equal(30, preview.TotalUnitsYielded);
        Assert.True(preview.HasRecipe);
        Assert.True(preview.CanProduce);
        Assert.Null(preview.BlockingReason);
        Assert.Equal(2, preview.Ingredients.Count);

        var flourReq = Assert.Single(preview.Ingredients, i => i.IngredientId == seeded.FlourId);
        Assert.Equal(0.5m, flourReq.QuantityPerBatch);
        Assert.Equal(1.5m, flourReq.RequiredQuantity);
        Assert.Equal(10m, flourReq.AvailableQuantity);
        Assert.Equal(0m, flourReq.ShortfallQuantity);
        Assert.True(flourReq.HasSufficientStock);

        var sugarReq = Assert.Single(preview.Ingredients, i => i.IngredientId == seeded.SugarId);
        Assert.Equal(0.2m, sugarReq.QuantityPerBatch);
        Assert.Equal(0.6m, sugarReq.RequiredQuantity);
        Assert.Equal(4m, sugarReq.AvailableQuantity);
        Assert.Equal(0m, sugarReq.ShortfallQuantity);
        Assert.True(sugarReq.HasSufficientStock);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(10m, (await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.FlourId)).QuantityInStock);
        Assert.Equal(4m, (await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.SugarId)).QuantityInStock);
        Assert.Equal(0, await db.ProductionRecords.CountAsync(r => r.ProductId == seeded.ProductId));
        Assert.Equal(0, await db.InventoryTransactions.CountAsync(t => t.IngredientId == seeded.FlourId || t.IngredientId == seeded.SugarId));
    }

    [Fact]
    public async Task PreviewAsync_InsufficientStock_MarksShortfallAndCanProduceFalse()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory, flourStock: 8.5m, sugarStock: 3.4m);

        var service = new ProductionService(factory);
        var result = await service.PreviewAsync(seeded.ProductId, 18);

        Assert.True(result.Success);
        var preview = Assert.IsType<ProductionPreview>(result.Value);
        Assert.False(preview.CanProduce);
        Assert.True(preview.HasRecipe);
        Assert.False(string.IsNullOrWhiteSpace(preview.BlockingReason));
        Assert.Equal(180, preview.TotalUnitsYielded);

        var flourReq = Assert.Single(preview.Ingredients, i => i.IngredientId == seeded.FlourId);
        Assert.Equal(9.0m, flourReq.RequiredQuantity);
        Assert.Equal(8.5m, flourReq.AvailableQuantity);
        Assert.Equal(0.5m, flourReq.ShortfallQuantity);
        Assert.False(flourReq.HasSufficientStock);

        var sugarReq = Assert.Single(preview.Ingredients, i => i.IngredientId == seeded.SugarId);
        Assert.Equal(3.6m, sugarReq.RequiredQuantity);
        Assert.Equal(3.4m, sugarReq.AvailableQuantity);
        Assert.Equal(0.2m, sugarReq.ShortfallQuantity);
        Assert.False(sugarReq.HasSufficientStock);
    }

    [Fact]
    public async Task PreviewAsync_ProductWithoutRecipe_SetsHasRecipeFalse()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory, withRecipe: false);

        var service = new ProductionService(factory);
        var result = await service.PreviewAsync(seeded.ProductId, 2);

        Assert.True(result.Success);
        var preview = Assert.IsType<ProductionPreview>(result.Value);
        Assert.False(preview.HasRecipe);
        Assert.False(preview.CanProduce);
        Assert.Empty(preview.Ingredients);
        Assert.False(string.IsNullOrWhiteSpace(preview.BlockingReason));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100001)]
    public async Task PreviewAsync_InvalidBatchCount_ReturnsFailure(int batches)
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory);

        var result = await new ProductionService(factory).PreviewAsync(seeded.ProductId, batches);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task PreviewAsync_InvalidOrMissingProduct_ReturnsFailure()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var service = new ProductionService(factory);

        var invalidResult = await service.PreviewAsync(0, 1);
        Assert.False(invalidResult.Success);

        var missingResult = await service.PreviewAsync(int.MaxValue, 1);
        Assert.False(missingResult.Success);
    }

    [Fact]
    public async Task RecordProductionAsync_ValidBatches_DeductsStockLogsRecordsAndUpdatesDashboard()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory, flourStock: 10m, sugarStock: 4m, batchYield: 10);

        var dashboardService = new DashboardService(factory);
        var baselineToday = (await dashboardService.GetSummaryAsync()).TodayProductionCount;

        var productionService = new ProductionService(factory);
        var before = DateTime.UtcNow;

        var result = await productionService.RecordProductionAsync(seeded.ProductId, 3, seeded.UserId);

        Assert.True(result.Success);
        var dto = Assert.IsType<ProductionRecordDto>(result.Value);
        Assert.Equal(seeded.ProductId, dto.ProductId);
        Assert.Equal(30, dto.QuantityProduced);
        Assert.Equal(3, dto.Batches);
        Assert.Equal(seeded.UserId, dto.RecordedByUserId);
        Assert.Equal(seeded.BakerName, dto.RecordedByName);
        Assert.Equal(DateTimeKind.Utc, dto.ProductionDate.Kind);
        Assert.InRange(dto.ProductionDate, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));

        await using var db = await factory.CreateDbContextAsync();

        var flour = await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.FlourId);
        var sugar = await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.SugarId);
        Assert.Equal(8.5m, flour.QuantityInStock);
        Assert.Equal(3.4m, sugar.QuantityInStock);

        var savedRecord = await db.ProductionRecords
            .AsNoTracking()
            .SingleAsync(r => r.Id == dto.Id);
        Assert.Equal(30, savedRecord.QuantityProduced);
        Assert.Equal(seeded.UserId, savedRecord.RecordedByUserId);

        var transactions = await db.InventoryTransactions
            .AsNoTracking()
            .Where(t => t.IngredientId == seeded.FlourId || t.IngredientId == seeded.SugarId)
            .ToListAsync();
        Assert.Equal(2, transactions.Count);
        Assert.All(transactions, t =>
        {
            Assert.Equal(TransactionReasons.Production, t.Reason);
            Assert.Equal(seeded.UserId, t.RecordedByUserId);
            Assert.InRange(t.Date, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
        });
        Assert.Equal(-1.5m, transactions.Single(t => t.IngredientId == seeded.FlourId).QuantityChange);
        Assert.Equal(-0.6m, transactions.Single(t => t.IngredientId == seeded.SugarId).QuantityChange);

        var afterToday = (await dashboardService.GetSummaryAsync()).TodayProductionCount;
        Assert.Equal(baselineToday + 30, afterToday);
    }

    [Fact]
    public async Task RecordProductionAsync_SecondIngredientInsufficient_RollsBackFirstDeductionAtomically()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        // FlourId < SugarId by insertion order; Flour has enough (10 >= 1.5), Sugar is short (0.5 < 0.6).
        var seeded = await SeedBakeryDataAsync(factory, flourStock: 10m, sugarStock: 0.5m);

        var service = new ProductionService(factory);
        var result = await service.RecordProductionAsync(seeded.ProductId, 3, seeded.UserId);

        Assert.False(result.Success);
        Assert.Contains("Insufficient stock", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        await using var db = await factory.CreateDbContextAsync();
        var flour = await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.FlourId);
        var sugar = await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.SugarId);

        Assert.Equal(10m, flour.QuantityInStock);
        Assert.Equal(0.5m, sugar.QuantityInStock);
        Assert.Equal(0, await db.ProductionRecords.CountAsync(r => r.ProductId == seeded.ProductId));
        Assert.Equal(0, await db.InventoryTransactions.CountAsync(t =>
            t.IngredientId == seeded.FlourId || t.IngredientId == seeded.SugarId));
    }

    [Fact]
    public async Task RecordProductionAsync_ExactRemainingStock_SucceedsLeavingZero()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory, flourStock: 1.5m, sugarStock: 0.6m);

        var result = await new ProductionService(factory).RecordProductionAsync(seeded.ProductId, 3, seeded.UserId);

        Assert.True(result.Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0m, (await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.FlourId)).QuantityInStock);
        Assert.Equal(0m, (await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.SugarId)).QuantityInStock);
    }

    [Fact]
    public async Task RecordProductionAsync_InactiveOrMissingUser_RejectsWithoutPersisting()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory, userActive: false);
        var service = new ProductionService(factory);

        var inactiveResult = await service.RecordProductionAsync(seeded.ProductId, 1, seeded.UserId);
        Assert.False(inactiveResult.Success);

        var blankResult = await service.RecordProductionAsync(seeded.ProductId, 1, " ");
        Assert.False(blankResult.Success);

        var missingUserResult = await service.RecordProductionAsync(seeded.ProductId, 1, Guid.NewGuid().ToString("N"));
        Assert.False(missingUserResult.Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(10m, (await db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == seeded.FlourId)).QuantityInStock);
        Assert.Equal(0, await db.ProductionRecords.CountAsync(r => r.ProductId == seeded.ProductId));
    }

    [Fact]
    public async Task RecordProductionAsync_MissingRecipeOrInvalidBatches_RejectsWithoutPersisting()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var noRecipe = await SeedBakeryDataAsync(factory, withRecipe: false);
        var service = new ProductionService(factory);

        var noRecipeResult = await service.RecordProductionAsync(noRecipe.ProductId, 1, noRecipe.UserId);
        Assert.False(noRecipeResult.Success);

        var withRecipe = await SeedBakeryDataAsync(factory, withRecipe: true);
        Assert.False((await service.RecordProductionAsync(withRecipe.ProductId, 0, withRecipe.UserId)).Success);
        Assert.False((await service.RecordProductionAsync(withRecipe.ProductId, -2, withRecipe.UserId)).Success);
        Assert.False((await service.RecordProductionAsync(withRecipe.ProductId, 100001, withRecipe.UserId)).Success);
        Assert.False((await service.RecordProductionAsync(0, 1, withRecipe.UserId)).Success);
        Assert.False((await service.RecordProductionAsync(int.MaxValue, 1, withRecipe.UserId)).Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0, await db.ProductionRecords.CountAsync(r =>
            r.ProductId == noRecipe.ProductId || r.ProductId == withRecipe.ProductId));
    }

    [Fact]
    public async Task RecordProductionAsync_UnspecifiedAndLocalDates_NormalizeToUtc()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory);
        var service = new ProductionService(factory);

        var unspecifiedDate = new DateTime(2026, 11, 20, 8, 30, 0, DateTimeKind.Unspecified);
        var first = await service.RecordProductionAsync(seeded.ProductId, 1, seeded.UserId, unspecifiedDate);
        Assert.True(first.Success);
        Assert.Equal(DateTimeKind.Utc, first.Value!.ProductionDate.Kind);
        Assert.Equal(DateTime.SpecifyKind(unspecifiedDate, DateTimeKind.Utc), first.Value.ProductionDate);

        var localDate = new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Local);
        var second = await service.RecordProductionAsync(seeded.ProductId, 1, seeded.UserId, localDate);
        Assert.True(second.Success);
        Assert.Equal(DateTimeKind.Utc, second.Value!.ProductionDate.Kind);
        Assert.Equal(localDate.ToUniversalTime(), second.Value.ProductionDate);
    }

    [Fact]
    public async Task GetHistoryAsync_FiltersBySearchTermAndDateRange()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        var seeded = await SeedBakeryDataAsync(factory, flourStock: 20m, sugarStock: 10m, batchYield: 10);
        var service = new ProductionService(factory);

        var nov25 = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);
        var nov30 = new DateTime(2026, 11, 30, 14, 0, 0, DateTimeKind.Utc);

        var r1 = await service.RecordProductionAsync(seeded.ProductId, 2, seeded.UserId, nov25);
        var r2 = await service.RecordProductionAsync(seeded.ProductId, 4, seeded.UserId, nov30);
        Assert.True(r1.Success && r2.Success);

        var byProduct = await service.GetHistoryByProductAsync(seeded.ProductId);
        Assert.Equal(2, byProduct.Count);
        Assert.Equal(r2.Value!.Id, byProduct[0].Id);
        Assert.Equal(4, byProduct[0].Batches);
        Assert.Equal(40, byProduct[0].QuantityProduced);
        Assert.Equal(2, byProduct[1].Batches);
        Assert.Equal(20, byProduct[1].QuantityProduced);

        var byBaker = await service.GetHistoryAsync(searchTerm: seeded.BakerName);
        Assert.Equal(2, byBaker.Count);

        var ranged = await service.GetHistoryAsync(
            searchTerm: seeded.BakerName,
            fromDate: new DateOnly(2026, 11, 28),
            toDate: new DateOnly(2026, 11, 30));
        var onlyNov30 = Assert.Single(ranged);
        Assert.Equal(r2.Value.Id, onlyNov30.Id);
    }
}
