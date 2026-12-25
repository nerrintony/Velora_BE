using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Velora.Database.Entities
{
    public class Product
    {
        public int Id { get; set; }
        public int? SellerId { get; set; }
        public User? Seller { get; set; }
        [MaxLength(100), Required]
        public string Title { get; set; } = string.Empty;
        [MaxLength(100), Required]
        public string Brand { get; set; } = string.Empty;
        [MaxLength(2000)]
        public string Description { get; set; }
        [Column(TypeName = "decimal(18,2)")]
        public decimal Price { get; set; }
        public int StockQuantity { get; set; }
        [MaxLength(500)]
        public string? ImageUrl { get; set; }

        // Summary review metrics for fast sorting/filtering in search
        public double AverageRating { get; set; } = 0;
        public int ReviewCount { get; set; } = 0;
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdateAt { get; set; }
        public DateTime? ExpireDttm { get; set; }

        // Foreign Key to Category
        public int CategoryId { get; set; }
        public Category Category { get; set; } = null!;

        public ICollection<ProductReview> Reviews { get; set; } = new List<ProductReview>();
    }
}
