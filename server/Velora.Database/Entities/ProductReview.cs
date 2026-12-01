using System.ComponentModel.DataAnnotations;

namespace Velora.Database.Entities
{
    public class ProductReview
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public Product Product { get; set; } = null;
        public int UserId { get; set; }
        public User User { get; set; } = null;
        [Range(1,5)]
        public int Rating { get; set; }
        [MaxLength(1000)]
        public string Comment { get; set; }
        public DateTime CreatedDttm { get; set; } = DateTime.Now;
    }
}
