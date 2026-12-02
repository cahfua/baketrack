using BakeTrack.Data;
using BakeTrack.Models;
using BakeTrack.Tests.TestHelpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BakeTrack.Tests;

[Collection(PostgresDatabaseCollection.Name)]
public sealed class DemoDataSeederTests
{
    private readonly PostgresDatabaseFixture _fixture;

    public DemoDataSeederTests(PostgresDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void ShouldSeed_ReturnsExpectedResult_ForEnvironmentAndFlag()
    {
        var emptyConfig = new ConfigurationBuilder().Build();
        var enabledConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SEED_DEMO_DATA"] = "true" })
            .Build();
        var disabledConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SEED_DEMO_DATA"] = "false" })
            .Build();

        Assert.True(DemoDataSeeder.ShouldSeed(emptyConfig, new FakeHostEnvironment("Development")));
        Assert.False(DemoDataSeeder.ShouldSeed(emptyConfig, new FakeHostEnvironment("Production")));
        Assert.False(DemoDataSeeder.ShouldSeed(disabledConfig, new FakeHostEnvironment("Production")));
        Assert.True(DemoDataSeeder.ShouldSeed(enabledConfig, new FakeHostEnvironment("Production")));
    }

    [Fact]
    public async Task SeedAsync_Development_SeedsRealisticDataAndIsIdempotent()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        await ClearTablesInsideTransactionAsync(factory);

        await using var userDb = await factory.CreateDbContextAsync();
        using var userManager = CreateUserManager(userDb);
        var config = new ConfigurationBuilder().Build();
        var env = new FakeHostEnvironment("Development");

        await DemoDataSeeder.SeedAsync(factory, userManager, config, env, NullLogger.Instance);

        await using var checkDb = await factory.CreateDbContextAsync();
        var ingredientCount = await checkDb.Ingredients.CountAsync();
        var productCount = await checkDb.Products.CountAsync();
        var recipeCount = await checkDb.RecipeIngredients.CountAsync();
        var transactionCount = await checkDb.InventoryTransactions.CountAsync();
        var productionCount = await checkDb.ProductionRecords.CountAsync();

        Assert.Equal(8, ingredientCount);
        Assert.Equal(4, productCount);
        Assert.True(recipeCount > 0);
        Assert.True(transactionCount > 0);
        Assert.Equal(2, productionCount);

        // Running the seeder a second time must not duplicate records.
        await DemoDataSeeder.SeedAsync(factory, userManager, config, env, NullLogger.Instance);

        Assert.Equal(ingredientCount, await checkDb.Ingredients.CountAsync());
        Assert.Equal(productCount, await checkDb.Products.CountAsync());
        Assert.Equal(recipeCount, await checkDb.RecipeIngredients.CountAsync());
        Assert.Equal(transactionCount, await checkDb.InventoryTransactions.CountAsync());
        Assert.Equal(productionCount, await checkDb.ProductionRecords.CountAsync());
    }

    [Fact]
    public async Task SeedAsync_ProductionWithoutFlag_SkipsSeeding()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        await ClearTablesInsideTransactionAsync(factory);

        await using var userDb = await factory.CreateDbContextAsync();
        using var userManager = CreateUserManager(userDb);
        var config = new ConfigurationBuilder().Build();
        var env = new FakeHostEnvironment("Production");

        await DemoDataSeeder.SeedAsync(factory, userManager, config, env, NullLogger.Instance);

        await using var checkDb = await factory.CreateDbContextAsync();
        Assert.Equal(0, await checkDb.Ingredients.CountAsync());
        Assert.Equal(0, await checkDb.Products.CountAsync());
    }

    [Fact]
    public async Task SeedAsync_ProductionWithFlagTrue_SeedsData()
    {
        await using var factory = await PostgresBakeryDbFactory.CreateAsync(_fixture.ConnectionString);
        await ClearTablesInsideTransactionAsync(factory);

        await using var userDb = await factory.CreateDbContextAsync();
        using var userManager = CreateUserManager(userDb);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SEED_DEMO_DATA"] = "true" })
            .Build();
        var env = new FakeHostEnvironment("Production");

        await DemoDataSeeder.SeedAsync(factory, userManager, config, env, NullLogger.Instance);

        await using var checkDb = await factory.CreateDbContextAsync();
        Assert.Equal(8, await checkDb.Ingredients.CountAsync());
        Assert.Equal(4, await checkDb.Products.CountAsync());
    }

    private static async Task ClearTablesInsideTransactionAsync(PostgresBakeryDbFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.InventoryTransactions.ExecuteDeleteAsync();
        await db.ProductionRecords.ExecuteDeleteAsync();
        await db.RecipeIngredients.ExecuteDeleteAsync();
        await db.Products.ExecuteDeleteAsync();
        await db.Ingredients.ExecuteDeleteAsync();
    }

    private static UserManager<ApplicationUser> CreateUserManager(BakeryDbContext db)
    {
        return new UserManager<ApplicationUser>(
            new UserStore<ApplicationUser>(db),
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            Array.Empty<IUserValidator<ApplicationUser>>(),
            Array.Empty<IPasswordValidator<ApplicationUser>>(),
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);
    }

    private sealed class FakeHostEnvironment : IHostEnvironment
    {
        public FakeHostEnvironment(string environmentName)
        {
            EnvironmentName = environmentName;
        }

        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "BakeTrack";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
