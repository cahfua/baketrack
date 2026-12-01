using System.Security.Claims;
using BakeTrack.Models;
using BakeTrack.Services;
using BakeTrack.Tests.TestHelpers;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BakeTrack.Tests;

[Collection(PostgresDatabaseCollection.Name)]
public sealed class WasteServiceTests
{
    private readonly PostgresDatabaseFixture _fixture;

    public WasteServiceTests(PostgresDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData("Admin", true, true, true)]
    [InlineData("Staff", true, true, false)]
    [InlineData("Admin", false, true, false)]
    [InlineData("Admin", true, false, false)]
    [InlineData("Anonymous", true, true, false)]
    public async Task RecordAsync_ChecksCurrentUserBeforeChangingStock(
        string role,
        bool active,
        bool userExists,
        bool expectedSuccess)
    {
        await using var factory =
            await PostgresBakeryDbFactory.CreateAsync(
                _fixture.ConnectionString);

        var suffix = Guid.NewGuid().ToString("N");
        var userId = suffix;

        await using var db = await factory.CreateDbContextAsync();

        var ingredient = new Ingredient
        {
            Name = $"Waste authorization {suffix}",
            Unit = "kg",
            QuantityInStock = 5m,
            LowStockThreshold = 1m
        };

        db.Ingredients.Add(ingredient);

        if (userExists)
        {
            db.Users.Add(new ApplicationUser
            {
                Id = userId,
                UserName = $"waste-{suffix}@example.test",
                NormalizedUserName =
                    $"WASTE-{suffix.ToUpperInvariant()}@EXAMPLE.TEST",
                Email = $"waste-{suffix}@example.test",
                NormalizedEmail =
                    $"WASTE-{suffix.ToUpperInvariant()}@EXAMPLE.TEST",
                FullName = "Waste Authorization Test User",
                IsActive = active
            });

            if (role != "Anonymous")
            {
                var databaseRole = await db.Roles
                    .SingleOrDefaultAsync(r =>
                        r.NormalizedName == role.ToUpperInvariant());

                if (databaseRole is null)
                {
                    databaseRole = new IdentityRole(role)
                    {
                        NormalizedName = role.ToUpperInvariant()
                    };

                    db.Roles.Add(databaseRole);
                }

                db.UserRoles.Add(new IdentityUserRole<string>
                {
                    UserId = userId,
                    RoleId = databaseRole.Id
                });
            }
        }

        await db.SaveChangesAsync();

        using var userManager = new UserManager<ApplicationUser>(
            new UserStore<ApplicationUser>(db),
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            Array.Empty<IUserValidator<ApplicationUser>>(),
            Array.Empty<IPasswordValidator<ApplicationUser>>(),
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);

        // All authenticated principals claim Admin deliberately.
        // The service must check the actual database role rather
        // than trusting a stale role claim.
        var principal = role == "Anonymous"
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity(
                new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, userId),
                    new Claim(ClaimTypes.Role, AppRoles.Admin)
                },
                "TestAuthentication"));

        var service = new WasteService(
            new StockService(factory),
            new TestAuthenticationStateProvider(principal),
            userManager);

        var before = DateTime.UtcNow;
        var result = await service.RecordAsync(ingredient.Id, 0.5m);

        Assert.Equal(expectedSuccess, result.Success);

        await using var verification =
            await factory.CreateDbContextAsync();

        var savedIngredient = await verification.Ingredients
            .AsNoTracking()
            .SingleAsync(i => i.Id == ingredient.Id);

        var transactions = await verification.InventoryTransactions
            .AsNoTracking()
            .Where(t => t.IngredientId == ingredient.Id)
            .ToListAsync();

        if (expectedSuccess)
        {
            Assert.Equal(4.5m, savedIngredient.QuantityInStock);

            var transaction = Assert.Single(transactions);
            Assert.Equal(-0.5m, transaction.QuantityChange);
            Assert.Equal(TransactionReasons.Waste, transaction.Reason);
            Assert.Equal(userId, transaction.RecordedByUserId);
            Assert.InRange(
                transaction.Date,
                before.AddSeconds(-1),
                DateTime.UtcNow.AddSeconds(1));
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.Equal(5m, savedIngredient.QuantityInStock);
            Assert.Empty(transactions);
        }
    }

    private sealed class TestAuthenticationStateProvider
        : AuthenticationStateProvider
    {
        private readonly ClaimsPrincipal _principal;

        public TestAuthenticationStateProvider(
            ClaimsPrincipal principal)
        {
            _principal = principal;
        }

        public override Task<AuthenticationState>
            GetAuthenticationStateAsync()
        {
            return Task.FromResult(
                new AuthenticationState(_principal));
        }
    }
}