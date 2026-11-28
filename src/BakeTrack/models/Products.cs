using System.ComponentModel.DataAnnotations;

namespace BakeTrack.Models;

public class Product
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Product name is required.")]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "Category is required.")]
    [StringLength(50)]
    public string Category { get; set; } = string.Empty;

    [StringLength(500)]
    public string Description { get; set; } = string.Empty;

    [Range(1, int.MaxValue,
        ErrorMessage = "Batch yield must be at least 1.")]
    public int BatchYield { get; set; } = 1;

    [Range(typeof(decimal), "0", "999999",
        ErrorMessage = "Enter a valid price.")]
    public decimal Price { get; set; }

    public List<RecipeIngredient> RecipeIngredients { get; set; } = new();

    public List<ProductionRecord> ProductionRecords { get; set; } = new();
}