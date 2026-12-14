using System.ComponentModel.DataAnnotations;

namespace Velora.Database.Entities
{
    public class Category
    {
        public int Id { get; set; }
        [MaxLength(100), Required]
        public string Name { get; set; } = string.Empty;
        [MaxLength(500)]
        public string? Description { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedDttm { get; set; } = DateTime.UtcNow;
        public ICollection<Product> Products {get; set;} = new List<Product>();
    }
}
