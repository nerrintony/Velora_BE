using System.ComponentModel.DataAnnotations;

namespace Velora.Database.Entities
{
    public class CartItem
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public User User { get; set; }
        public int ProductId { get; set; }
        public Product Product { get; set; }
        [Range(1, 100)]
        public int Quantity { get; set; }
        public DateTime CreatedDttm { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedDttm { get; set; }
    }
}
