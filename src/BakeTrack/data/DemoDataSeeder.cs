using BakeTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BakeTrack.Data;

/// <summary>
/// Seeds sample bakery ingredients, products, recipes, and history for Development or when SEED_DEMO_DATA=true.
/// </summary>
public static class DemoDataSeeder
{
    public static bool ShouldSeed(IConfiguration configuration, IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
        {
            return true;
        }

        var flag = configuration["SEED_DEMO_DATA"];
        return bool.TryParse(flag, out var enabled) && enabled;
    }

    public static async Task SeedAsync(
        IDbContextFactory<BakeryDbContext> dbFactory,
        UserManager<ApplicationUser> userManager,
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        if (!ShouldSeed(configuration, environment))
        {
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        // Do not duplicate or overwrite existing inventory/product records.
        if (await db.Ingredients.AnyAsync(cancellationToken) ||
            await db.Products.AnyAsync(cancellationToken))
        {
            logger.LogInformation("Demo data skipped because ingredients or products already exist.");
            return;
        }

        var adminUser = (await userManager.GetUsersInRoleAsync(AppRoles.Admin))
            .FirstOrDefault(u => u.IsActive);
        var staffUser = (await userManager.GetUsersInRoleAsync(AppRoles.Staff))
            .FirstOrDefault(u => u.IsActive);

        var adminId = adminUser?.Id;
        var bakerId = staffUser?.Id ?? adminId;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var nowUtc = DateTime.UtcNow;

        var flour = new Ingredient
        {
            Name = "Bread Flour",
            Unit = "kg",
            QuantityInStock = 25m,
            LowStockThreshold = 10m,
            ExpiryDate = today.AddDays(45)
        };

        var sugar = new Ingredient
        {
            Name = "Granulated Sugar",
            Unit = "kg",
            QuantityInStock = 14m,
            LowStockThreshold = 5m,
            ExpiryDate = today.AddDays(90)
        };

        var butter = new Ingredient
        {
            Name = "Unsalted Butter",
            Unit = "kg",
            QuantityInStock = 3.5m,
            LowStockThreshold = 4m,
            ExpiryDate = today.AddDays(5)
        };

        var milk = new Ingredient
        {
            Name = "Whole Milk",
            Unit = "L",
            QuantityInStock = 6m,
            LowStockThreshold = 5m,
            ExpiryDate = today.AddDays(3)
        };

        var yeast = new Ingredient
        {
            Name = "Fresh Yeast",
            Unit = "g",
            QuantityInStock = 180m,
            LowStockThreshold = 250m,
            ExpiryDate = today.AddDays(6)
        };

        var eggs = new Ingredient
        {
            Name = "Large Eggs",
            Unit = "units",
            QuantityInStock = 48m,
            LowStockThreshold = 24m,
            ExpiryDate = today.AddDays(10)
        };

        var chocolate = new Ingredient
        {
            Name = "Dark Chocolate",
            Unit = "kg",
            QuantityInStock = 5m,
            LowStockThreshold = 2m,
            ExpiryDate = null
        };

        var salt = new Ingredient
        {
            Name = "Sea Salt",
            Unit = "kg",
            QuantityInStock = 2m,
            LowStockThreshold = 1m,
            ExpiryDate = null
        };

        var existingTransaction = db.Database.CurrentTransaction;
        await using var ownedTransaction = existingTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        try
        {
            db.Ingredients.AddRange(flour, sugar, butter, milk, yeast, eggs, chocolate, salt);
            await db.SaveChangesAsync(cancellationToken);

            var sourdough = new Product
            {
                Name = "Sourdough Loaf",
                Category = "Bread",
                BatchYield = 10,
                Price = 5.50m,
                Description = "Artisan crusty sourdough loaf.",
                RecipeIngredients = new List<RecipeIngredient>
                {
                    new() { IngredientId = flour.Id, QuantityRequired = 4m },
                    new() { IngredientId = salt.Id, QuantityRequired = 0.1m },
                    new() { IngredientId = yeast.Id, QuantityRequired = 30m }
                }
            };

            var croissant = new Product
            {
                Name = "Butter Croissant",
                Category = "Pastry",
                BatchYield = 12,
                Price = 3.75m,
                Description = "Flaky French-style butter croissants.",
                RecipeIngredients = new List<RecipeIngredient>
                {
                    new() { IngredientId = flour.Id, QuantityRequired = 2m },
                    new() { IngredientId = butter.Id, QuantityRequired = 1.2m },
                    new() { IngredientId = sugar.Id, QuantityRequired = 0.3m },
                    new() { IngredientId = milk.Id, QuantityRequired = 0.8m },
                    new() { IngredientId = yeast.Id, QuantityRequired = 25m }
                }
            };

            var cookie = new Product
            {
                Name = "Chocolate Chip Cookie",
                Category = "Cookies",
                BatchYield = 24,
                Price = 2.00m,
                Description = "Soft-baked cookies with dark chocolate chunks.",
                RecipeIngredients = new List<RecipeIngredient>
                {
                    new() { IngredientId = flour.Id, QuantityRequired = 1.5m },
                    new() { IngredientId = butter.Id, QuantityRequired = 0.8m },
                    new() { IngredientId = sugar.Id, QuantityRequired = 0.9m },
                    new() { IngredientId = chocolate.Id, QuantityRequired = 0.7m },
                    new() { IngredientId = eggs.Id, QuantityRequired = 6m }
                }
            };

            var cake = new Product
            {
                Name = "Vanilla Sponge Cake",
                Category = "Cake",
                BatchYield = 8,
                Price = 14.00m,
                Description = "Light sponge cake base for daily counter sales.",
                RecipeIngredients = new List<RecipeIngredient>
                {
                    new() { IngredientId = flour.Id, QuantityRequired = 1.2m },
                    new() { IngredientId = sugar.Id, QuantityRequired = 1m },
                    new() { IngredientId = butter.Id, QuantityRequired = 0.6m },
                    new() { IngredientId = eggs.Id, QuantityRequired = 12m },
                    new() { IngredientId = milk.Id, QuantityRequired = 0.5m }
                }
            };

            db.Products.AddRange(sourdough, croissant, cookie, cake);
            await db.SaveChangesAsync(cancellationToken);

            // Sample inventory movement history and production records.
            var twoDaysAgo = nowUtc.AddDays(-2);
            var yesterday = nowUtc.AddDays(-1);

            db.InventoryTransactions.AddRange(
                new InventoryTransaction { IngredientId = flour.Id, QuantityChange = 31m, Reason = TransactionReasons.Restock, Date = twoDaysAgo, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = sugar.Id, QuantityChange = 14.3m, Reason = TransactionReasons.Restock, Date = twoDaysAgo, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = butter.Id, QuantityChange = 4.7m, Reason = TransactionReasons.Restock, Date = twoDaysAgo, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = milk.Id, QuantityChange = 7.3m, Reason = TransactionReasons.Restock, Date = twoDaysAgo, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = yeast.Id, QuantityChange = 235m, Reason = TransactionReasons.Restock, Date = twoDaysAgo, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = eggs.Id, QuantityChange = 48m, Reason = TransactionReasons.Restock, Date = twoDaysAgo, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = chocolate.Id, QuantityChange = 5m, Reason = TransactionReasons.Restock, Date = twoDaysAgo, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = salt.Id, QuantityChange = 2.1m, Reason = TransactionReasons.Restock, Date = twoDaysAgo, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = flour.Id, QuantityChange = -2m, Reason = TransactionReasons.Production, Date = yesterday, RecordedByUserId = bakerId },
                new InventoryTransaction { IngredientId = butter.Id, QuantityChange = -1.2m, Reason = TransactionReasons.Production, Date = yesterday, RecordedByUserId = bakerId },
                new InventoryTransaction { IngredientId = sugar.Id, QuantityChange = -0.3m, Reason = TransactionReasons.Production, Date = yesterday, RecordedByUserId = bakerId },
                new InventoryTransaction { IngredientId = milk.Id, QuantityChange = -0.8m, Reason = TransactionReasons.Production, Date = yesterday, RecordedByUserId = bakerId },
                new InventoryTransaction { IngredientId = yeast.Id, QuantityChange = -25m, Reason = TransactionReasons.Production, Date = yesterday, RecordedByUserId = bakerId },
                new InventoryTransaction { IngredientId = milk.Id, QuantityChange = -0.5m, Reason = TransactionReasons.Waste, Date = yesterday, RecordedByUserId = adminId },
                new InventoryTransaction { IngredientId = flour.Id, QuantityChange = -4m, Reason = TransactionReasons.Production, Date = nowUtc, RecordedByUserId = bakerId },
                new InventoryTransaction { IngredientId = salt.Id, QuantityChange = -0.1m, Reason = TransactionReasons.Production, Date = nowUtc, RecordedByUserId = bakerId },
                new InventoryTransaction { IngredientId = yeast.Id, QuantityChange = -30m, Reason = TransactionReasons.Production, Date = nowUtc, RecordedByUserId = bakerId }
            );

            db.ProductionRecords.AddRange(
                new ProductionRecord
                {
                    ProductId = croissant.Id,
                    QuantityProduced = 12,
                    ProductionDate = yesterday,
                    RecordedByUserId = bakerId
                },
                new ProductionRecord
                {
                    ProductId = sourdough.Id,
                    QuantityProduced = 10,
                    ProductionDate = nowUtc,
                    RecordedByUserId = bakerId
                });

            await db.SaveChangesAsync(cancellationToken);

            if (ownedTransaction is not null)
            {
                await ownedTransaction.CommitAsync(cancellationToken);
            }

            logger.LogInformation("Seeded demo bakery ingredients, products, recipes, and history.");
        }
        catch (Exception ex)
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.RollbackAsync(CancellationToken.None);
            }

            logger.LogError(ex, "Failed to seed demo bakery data.");
            throw;
        }
    }
}
