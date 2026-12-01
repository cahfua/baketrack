using BakeTrack.Data;
using BakeTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BakeTrack.Services;

public sealed record InventoryTransactionDto(
    int Id,
    int IngredientId,
    string IngredientName,
    string Unit,
    decimal QuantityChange,
    string Reason,
    DateTime Date,
    string? RecordedByUserId,
    string? RecordedByName);

/// <summary>
/// Manages ingredient stock movements and inventory transaction history.
/// </summary>
public class StockService
{
    private const decimal MaxQuantity = 999999999999.999m;
    private const decimal MinQuantity = 0.001m;

    private readonly IDbContextFactory<BakeryDbContext> _dbFactory;

    public StockService(
        IDbContextFactory<BakeryDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    /// <summary>
    /// Records a delivery and increases ingredient stock.
    /// </summary>
    public async Task<OperationResult> RestockAsync(
        int ingredientId,
        decimal quantity,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (quantity < MinQuantity)
        {
            return new OperationResult(
                false,
                "Delivery quantity must be at least 0.001.");
        }

        return await ApplyStockChangeAsync(
            ingredientId,
            quantity,
            TransactionReasons.Restock,
            userId,
            cancellationToken);
    }

    /// <summary>
    /// Applies a positive or negative inventory correction.
    /// </summary>
    public async Task<OperationResult> AdjustStockAsync(
        int ingredientId,
        decimal quantityChange,
        string userId,
        CancellationToken cancellationToken = default)
    {
        return await ApplyStockChangeAsync(
            ingredientId,
            quantityChange,
            TransactionReasons.Adjustment,
            userId,
            cancellationToken);
    }

    /// <summary>
    /// Removes damaged, spoiled, or wasted ingredients from stock.
    /// </summary>
    public async Task<OperationResult> RecordWasteAsync(
        int ingredientId,
        decimal quantity,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (quantity < MinQuantity)
        {
            return new OperationResult(
                false,
                "Waste quantity must be at least 0.001.");
        }

        return await ApplyStockChangeAsync(
            ingredientId,
            -quantity,
            TransactionReasons.Waste,
            userId,
            cancellationToken);
    }

    /// <summary>
    /// Applies a stock change and creates its corresponding
    /// inventory transaction within a single database transaction.
    /// </summary>
    private async Task<OperationResult> ApplyStockChangeAsync(
        int ingredientId,
        decimal quantityChange,
        string reason,
        string userId,
        CancellationToken cancellationToken)
    {
        if (ingredientId <= 0)
        {
            return new OperationResult(
                false,
                "Please select a valid ingredient.");
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return new OperationResult(
                false,
                "A valid user is required to record a transaction.");
        }

        if (quantityChange == 0)
        {
            return new OperationResult(
                false,
                "Quantity change cannot be zero.");
        }

        if (quantityChange > MaxQuantity ||
            quantityChange < -MaxQuantity)
        {
            return new OperationResult(
                false,
                "Quantity exceeds the supported inventory limit.");
        }

        if (decimal.Round(quantityChange, 3) != quantityChange)
        {
            return new OperationResult(
                false,
                "Quantity cannot have more than three decimal places.");
        }

        await using var db =
            await _dbFactory.CreateDbContextAsync(cancellationToken);

        var userExists = await db.Users
            .AnyAsync(
                u => u.Id == userId && u.IsActive,
                cancellationToken);

        if (!userExists)
        {
            return new OperationResult(
                false,
                "The user does not exist or is inactive.");
        }

        var existingTransaction = db.Database.CurrentTransaction;

        await using var ownedTransaction = existingTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        var transaction = existingTransaction ?? ownedTransaction!;

        var savepoint = $"stock_{Guid.NewGuid():N}";

        if (existingTransaction is not null)
        {
            await transaction.CreateSavepointAsync(
                savepoint, cancellationToken);
        }

        try
        {
            // Update the stock directly in the database.
            // The conditions prevent negative stock and overflow,
            // including when multiple users update stock concurrently.

            var affectedRows = await db.Ingredients
                .Where(i =>
                    i.Id == ingredientId &&
                    i.QuantityInStock + quantityChange >= 0 &&
                    i.QuantityInStock + quantityChange <= MaxQuantity)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        i => i.QuantityInStock,
                        i => i.QuantityInStock + quantityChange),
                    cancellationToken);

            if (affectedRows == 0)
            {
                var ingredientExists = await db.Ingredients
                    .AnyAsync(
                        i => i.Id == ingredientId,
                        cancellationToken);

                if (ownedTransaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }
                    else
                    {
                        await transaction.RollbackToSavepointAsync(
                            savepoint, cancellationToken);

                        await transaction.ReleaseSavepointAsync(
                            savepoint, cancellationToken);
                    }

                if (!ingredientExists)
                {
                    return new OperationResult(
                        false,
                        "The selected ingredient no longer exists.");
                }

                return new OperationResult(
                    false,
                    "The stock change would result in negative inventory " +
                    "or exceed the maximum stock quantity.");
            }

            var inventoryTransaction = new InventoryTransaction
            {
                IngredientId = ingredientId,
                QuantityChange = quantityChange,
                Reason = reason,
                Date = DateTime.UtcNow,
                RecordedByUserId = userId
            };

            db.InventoryTransactions.Add(inventoryTransaction);

            await db.SaveChangesAsync(cancellationToken);

            if (ownedTransaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
                else
                {
                    await transaction.ReleaseSavepointAsync(
                        savepoint, cancellationToken);
                }

            return new OperationResult(true);
        }
        catch (Exception ex)
        {
            if (ownedTransaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            else
            {
                await transaction.RollbackToSavepointAsync(
                    savepoint, CancellationToken.None);

                await transaction.ReleaseSavepointAsync(
                    savepoint, CancellationToken.None);
            }

            if (ex is not DbUpdateException)
            {
                throw;
            }

            Console.Error.WriteLine(ex);

            return new OperationResult(
                false,
                "Unable to record the inventory transaction.");
        }
    }

    /// <summary>
    /// Retrieves inventory transaction history for a specific ingredient.
    /// </summary>
    public async Task<List<InventoryTransactionDto>> GetTransactionsAsync(
        int ingredientId,
        CancellationToken cancellationToken = default)
    {
        await using var db =
            await _dbFactory.CreateDbContextAsync(cancellationToken);

        return await db.InventoryTransactions
            .AsNoTracking()
            .Where(t => t.IngredientId == ingredientId)
            .OrderByDescending(t => t.Date)
            .ThenByDescending(t => t.Id)
            .Select(t => new InventoryTransactionDto(
                t.Id,
                t.IngredientId,
                t.Ingredient.Name,
                t.Ingredient.Unit,
                t.QuantityChange,
                t.Reason,
                t.Date,
                t.RecordedByUserId,
                t.RecordedByUser != null
                    ? t.RecordedByUser.FullName
                    : null))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Retrieves recent inventory transactions across all ingredients.
    /// </summary>
    public async Task<List<InventoryTransactionDto>> GetRecentTransactionsAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 500);

        await using var db =
            await _dbFactory.CreateDbContextAsync(cancellationToken);

        return await db.InventoryTransactions
            .AsNoTracking()
            .OrderByDescending(t => t.Date)
            .ThenByDescending(t => t.Id)
            .Take(limit)
            .Select(t => new InventoryTransactionDto(
                t.Id,
                t.IngredientId,
                t.Ingredient.Name,
                t.Ingredient.Unit,
                t.QuantityChange,
                t.Reason,
                t.Date,
                t.RecordedByUserId,
                t.RecordedByUser != null
                    ? t.RecordedByUser.FullName
                    : null))
            .ToListAsync(cancellationToken);
    }
}