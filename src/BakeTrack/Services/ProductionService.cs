using BakeTrack.Data;
using BakeTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace BakeTrack.Services;

public sealed record ProductionIngredientRequirement(
    int IngredientId,
    string IngredientName,
    string Unit,
    decimal QuantityPerBatch,
    decimal RequiredQuantity,
    decimal AvailableQuantity,
    decimal ShortfallQuantity,
    bool HasSufficientStock);

public sealed record ProductionPreview(
    int ProductId,
    string ProductName,
    string Category,
    int Batches,
    int BatchYield,
    int TotalUnitsYielded,
    bool HasRecipe,
    bool CanProduce,
    string? BlockingReason,
    IReadOnlyList<ProductionIngredientRequirement> Ingredients);

public sealed record ProductionRecordDto(
    int Id,
    int ProductId,
    string ProductName,
    string Category,
    int BatchYield,
    int QuantityProduced,
    int? Batches,
    DateTime ProductionDate,
    string? RecordedByUserId,
    string? RecordedByName);

/// <summary>
/// Calculates batch ingredient requirements and records daily bakery production atomically.
/// </summary>
public class ProductionService
{
    private const int MaxBatches = 100000;
    private const decimal MaxQuantity = 999999999999.999m;

    private readonly IDbContextFactory<BakeryDbContext> _dbFactory;

    public ProductionService(IDbContextFactory<BakeryDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    /// <summary>
    /// Previews ingredient requirements and stock availability for producing whole batches of a product.
    /// Does not modify inventory or database state.
    /// </summary>
    public async Task<OperationResult<ProductionPreview>> PreviewAsync(
        int productId,
        int batches,
        CancellationToken cancellationToken = default)
    {
        var batchError = ValidateInputs(productId, batches);
        if (batchError is not null)
        {
            return new OperationResult<ProductionPreview>(false, ErrorMessage: batchError);
        }

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var product = await db.Products
            .AsNoTracking()
            .Where(p => p.Id == productId)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Category,
                p.BatchYield,
                Recipe = p.RecipeIngredients
                    .OrderBy(r => r.Ingredient.Name)
                    .Select(r => new
                    {
                        r.IngredientId,
                        IngredientName = r.Ingredient.Name,
                        r.Ingredient.Unit,
                        r.QuantityRequired,
                        AvailableQuantity = r.Ingredient.QuantityInStock
                    })
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (product is null)
        {
            return new OperationResult<ProductionPreview>(
                false,
                ErrorMessage: "The selected product no longer exists.");
        }

        if (product.BatchYield < 1)
        {
            return new OperationResult<ProductionPreview>(
                false,
                ErrorMessage: "Product batch yield must be at least 1.");
        }

        var totalUnitsLong = (long)batches * product.BatchYield;
        if (totalUnitsLong > int.MaxValue)
        {
            return new OperationResult<ProductionPreview>(
                false,
                ErrorMessage: "Total units produced exceeds the supported maximum.");
        }

        var requirements = new List<ProductionIngredientRequirement>(product.Recipe.Count);
        foreach (var item in product.Recipe)
        {
            if (!TryCalculateRequiredQuantity(item.QuantityRequired, batches, out var required))
            {
                return new OperationResult<ProductionPreview>(
                    false,
                    ErrorMessage: $"Required quantity for '{item.IngredientName}' exceeds the supported inventory limit.");
            }

            var sufficient = item.AvailableQuantity >= required;
            var shortfall = sufficient ? 0m : required - item.AvailableQuantity;

            requirements.Add(new ProductionIngredientRequirement(
                item.IngredientId,
                item.IngredientName,
                item.Unit,
                item.QuantityRequired,
                required,
                item.AvailableQuantity,
                shortfall,
                sufficient));
        }

        var hasRecipe = requirements.Count > 0;
        var canProduce = hasRecipe && requirements.All(r => r.HasSufficientStock);

        string? blockingReason = null;
        if (!hasRecipe)
        {
            blockingReason = "This product does not have a recipe configured yet.";
        }
        else if (!canProduce)
        {
            blockingReason = "Insufficient stock for one or more required ingredients.";
        }

        var preview = new ProductionPreview(
            product.Id,
            product.Name,
            product.Category,
            batches,
            product.BatchYield,
            (int)totalUnitsLong,
            hasRecipe,
            canProduce,
            blockingReason,
            requirements);

        return new OperationResult<ProductionPreview>(true, preview);
    }

    /// <summary>
    /// Atomically deducts recipe ingredients, logs inventory transactions, and saves a production record.
    /// Aborts with zero partial changes if any ingredient has insufficient stock or saving fails.
    /// </summary>
    public async Task<OperationResult<ProductionRecordDto>> RecordProductionAsync(
        int productId,
        int batches,
        string userId,
        DateTime? productionDate = null,
        CancellationToken cancellationToken = default)
    {
        var inputError = ValidateInputs(productId, batches);
        if (inputError is not null)
        {
            return new OperationResult<ProductionRecordDto>(false, ErrorMessage: inputError);
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return new OperationResult<ProductionRecordDto>(
                false,
                ErrorMessage: "A valid user is required to record production.");
        }

        var nowUtc = DateTime.UtcNow;
        var normalizedProductionDate = NormalizeUtcDate(productionDate, nowUtc);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var user = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => new
            {
                u.Id,
                Name = !string.IsNullOrWhiteSpace(u.FullName)
                    ? u.FullName
                    : (u.Email ?? u.UserName ?? u.Id)
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (user is null)
        {
            return new OperationResult<ProductionRecordDto>(
                false,
                ErrorMessage: "The user does not exist or is inactive.");
        }

        var product = await db.Products
            .AsNoTracking()
            .Where(p => p.Id == productId)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Category,
                p.BatchYield,
                Recipe = p.RecipeIngredients
                    .OrderBy(r => r.IngredientId)
                    .Select(r => new
                    {
                        r.IngredientId,
                        IngredientName = r.Ingredient.Name,
                        r.Ingredient.Unit,
                        r.QuantityRequired
                    })
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (product is null)
        {
            return new OperationResult<ProductionRecordDto>(
                false,
                ErrorMessage: "The selected product no longer exists.");
        }

        if (product.BatchYield < 1)
        {
            return new OperationResult<ProductionRecordDto>(
                false,
                ErrorMessage: "Product batch yield must be at least 1.");
        }

        if (product.Recipe.Count == 0)
        {
            return new OperationResult<ProductionRecordDto>(
                false,
                ErrorMessage: "Cannot record production for a product without a recipe.");
        }

        var totalUnitsLong = (long)batches * product.BatchYield;
        if (totalUnitsLong > int.MaxValue)
        {
            return new OperationResult<ProductionRecordDto>(
                false,
                ErrorMessage: "Total units produced exceeds the supported maximum.");
        }

        var deductions = new List<(int IngredientId, string IngredientName, string Unit, decimal RequiredQuantity)>(product.Recipe.Count);
        foreach (var item in product.Recipe)
        {
            if (item.QuantityRequired <= 0)
            {
                return new OperationResult<ProductionRecordDto>(
                    false,
                    ErrorMessage: $"Recipe quantity for '{item.IngredientName}' must be positive.");
            }

            if (!TryCalculateRequiredQuantity(item.QuantityRequired, batches, out var required))
            {
                return new OperationResult<ProductionRecordDto>(
                    false,
                    ErrorMessage: $"Required quantity for '{item.IngredientName}' exceeds the supported inventory limit.");
            }

            deductions.Add((item.IngredientId, item.IngredientName, item.Unit, required));
        }

        var totalUnits = (int)totalUnitsLong;

        var existingTransaction = db.Database.CurrentTransaction;
        await using var ownedTransaction = existingTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        var transaction = existingTransaction ?? ownedTransaction!;
        var savepoint = $"prod_{Guid.NewGuid():N}";

        if (existingTransaction is not null)
        {
            await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        }

        try
        {
            foreach (var deduction in deductions)
            {
                var affectedRows = await db.Ingredients
                    .Where(i =>
                        i.Id == deduction.IngredientId &&
                        i.QuantityInStock >= deduction.RequiredQuantity)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(
                            i => i.QuantityInStock,
                            i => i.QuantityInStock - deduction.RequiredQuantity),
                        cancellationToken);

                if (affectedRows == 0)
                {
                    if (ownedTransaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }
                    else
                    {
                        await transaction.RollbackToSavepointAsync(savepoint, cancellationToken);
                        await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
                    }

                    var currentIngredient = await db.Ingredients
                        .AsNoTracking()
                        .Where(i => i.Id == deduction.IngredientId)
                        .Select(i => new { i.QuantityInStock, i.Unit, i.Name })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (currentIngredient is null)
                    {
                        return new OperationResult<ProductionRecordDto>(
                            false,
                            ErrorMessage: $"Ingredient '{deduction.IngredientName}' no longer exists.");
                    }

                    return new OperationResult<ProductionRecordDto>(
                        false,
                        ErrorMessage:
                            $"Insufficient stock for '{currentIngredient.Name}': " +
                            $"requires {deduction.RequiredQuantity:0.###} {currentIngredient.Unit}, " +
                            $"available {currentIngredient.QuantityInStock:0.###} {currentIngredient.Unit}.");
                }
            }

            var record = new ProductionRecord
            {
                ProductId = product.Id,
                QuantityProduced = totalUnits,
                ProductionDate = normalizedProductionDate,
                RecordedByUserId = user.Id
            };

            db.ProductionRecords.Add(record);

            foreach (var deduction in deductions)
            {
                db.InventoryTransactions.Add(new InventoryTransaction
                {
                    IngredientId = deduction.IngredientId,
                    QuantityChange = -deduction.RequiredQuantity,
                    Reason = TransactionReasons.Production,
                    Date = nowUtc,
                    RecordedByUserId = user.Id
                });
            }

            await db.SaveChangesAsync(cancellationToken);

            if (ownedTransaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
            else
            {
                await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
            }

            var dto = new ProductionRecordDto(
                record.Id,
                product.Id,
                product.Name,
                product.Category,
                product.BatchYield,
                record.QuantityProduced,
                batches,
                record.ProductionDate,
                user.Id,
                user.Name);

            return new OperationResult<ProductionRecordDto>(true, dto);
        }
        catch (Exception ex)
        {
            if (ownedTransaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }

            if (ex is not DbUpdateException)
            {
                throw;
            }

            Console.Error.WriteLine(ex);

            return new OperationResult<ProductionRecordDto>(
                false,
                ErrorMessage: "Unable to record production.");
        }
    }

    /// <summary>
    /// Retrieves recent production records with optional search text and UTC date-range filters.
    /// </summary>
    public async Task<List<ProductionRecordDto>> GetHistoryAsync(
        string? searchTerm = null,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 500);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var query = db.ProductionRecords.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim().ToLower();
            query = query.Where(r =>
                r.Product.Name.ToLower().Contains(term) ||
                r.Product.Category.ToLower().Contains(term) ||
                (r.RecordedByUser != null &&
                 (r.RecordedByUser.FullName.ToLower().Contains(term) ||
                  (r.RecordedByUser.Email != null && r.RecordedByUser.Email.ToLower().Contains(term)))));
        }

        if (fromDate.HasValue)
        {
            var fromUtc = DateTime.SpecifyKind(fromDate.Value.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
            query = query.Where(r => r.ProductionDate >= fromUtc);
        }

        if (toDate.HasValue)
        {
            var toExclusiveUtc = DateTime.SpecifyKind(
                toDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue),
                DateTimeKind.Utc);
            query = query.Where(r => r.ProductionDate < toExclusiveUtc);
        }

        return await ProjectHistory(query, limit).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Retrieves recent production records for a specific product.
    /// </summary>
    public async Task<List<ProductionRecordDto>> GetHistoryByProductAsync(
        int productId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (productId <= 0)
        {
            return [];
        }

        limit = Math.Clamp(limit, 1, 500);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var query = db.ProductionRecords
            .AsNoTracking()
            .Where(r => r.ProductId == productId);

        return await ProjectHistory(query, limit).ToListAsync(cancellationToken);
    }

    private static IQueryable<ProductionRecordDto> ProjectHistory(
        IQueryable<ProductionRecord> query,
        int limit)
    {
        return query
            .OrderByDescending(r => r.ProductionDate)
            .ThenByDescending(r => r.Id)
            .Take(limit)
            .Select(r => new ProductionRecordDto(
                r.Id,
                r.ProductId,
                r.Product.Name,
                r.Product.Category,
                r.Product.BatchYield,
                r.QuantityProduced,
                r.Product.BatchYield > 0 && r.QuantityProduced % r.Product.BatchYield == 0
                    ? r.QuantityProduced / r.Product.BatchYield
                    : null,
                r.ProductionDate,
                r.RecordedByUserId,
                r.RecordedByUser != null
                    ? (!string.IsNullOrWhiteSpace(r.RecordedByUser.FullName)
                        ? r.RecordedByUser.FullName
                        : r.RecordedByUser.Email)
                    : null));
    }

    private static string? ValidateInputs(int productId, int batches)
    {
        if (productId <= 0)
        {
            return "Please select a valid product.";
        }

        if (batches < 1)
        {
            return "Batch count must be at least 1 whole batch.";
        }

        if (batches > MaxBatches)
        {
            return $"Batch count cannot exceed {MaxBatches}.";
        }

        return null;
    }

    private static bool TryCalculateRequiredQuantity(
        decimal quantityPerBatch,
        int batches,
        out decimal requiredQuantity)
    {
        try
        {
            var raw = checked(quantityPerBatch * batches);
            requiredQuantity = decimal.Round(raw, 3, MidpointRounding.AwayFromZero);
            return requiredQuantity <= MaxQuantity;
        }
        catch (OverflowException)
        {
            requiredQuantity = 0m;
            return false;
        }
    }

    private static DateTime NormalizeUtcDate(DateTime? productionDate, DateTime fallbackUtc)
    {
        if (!productionDate.HasValue)
        {
            return fallbackUtc;
        }

        var value = productionDate.Value;
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }
}
