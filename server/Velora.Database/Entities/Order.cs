using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Velora.Database.Entities
{
    public class Order
    {
        public int Id { get; set; }
        [Required, MaxLength(50)]
        public string OrderNumber { get; set; }
        public int UserId { get; set; }
        public User User { get; set; }
        [Column(TypeName = "decimal(18,2)")]
        public decimal TotalAmount { get; set; }
        [Required, MaxLength(30)]
        public string Status { get; set; } = "Confirmed";
        [Required, MaxLength(50)]
        public string ShippingAddress { get; set; } = string.Empty;
        public DateTime CreatedDttm { get; set; } = DateTime.UtcNow;
        public ICollection<OrderItem> Items { get; set; } = [];
    }
}
