using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Velora.Api.Extensions;
using Velora.Database;
using Velora.Database.Entities;

namespace Velora.Api.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/[controller]")]
    public class OrderController : ControllerBase
    {
        private readonly VeloraDbContext _db;

        public OrderController(VeloraDbContext db)
        {
            _db = db;
        }

        public record CheckOrderRequest(string shippingAddress);

        [HttpPost("checkout")]
        public async Task<IActionResult> Checkout([FromBody] CheckOrderRequest request)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized();

            if (string.IsNullOrWhiteSpace(request.shippingAddress))
                return BadRequest("Shipping address is required.");

            var cart = await _db.CartItems
                .Include(c => c.Product)
                .Where(c => c.UserId == user_id.Value)
                .ToListAsync();

            if (cart.Count == 0)
                return BadRequest("Cart is empty.");

            foreach (var item in cart)
            {
                if (!item.Product.IsActive || item.Product.StockQuantity < item.Quantity)
                    return BadRequest(new
                    {
                        message = "Product " + item.Product.Title + " is not available in the requested quantity."
                    });
            }

            await using var transaction = await _db.Database.BeginTransactionAsync();

            var orderItmes = new List<OrderItem>();
            decimal totalAmount = 0;

            foreach (var item in cart)
            {
                item.Product.StockQuantity -= item.Quantity;

                var lineTotal = item.Quantity * item.Product.Price;
                totalAmount += lineTotal;

                orderItmes.Add(new OrderItem
                {
                    ProductId = item.ProductId,
                    ProductTitle = item.Product.Title,
                    UnitPrice = item.Product.Price,
                    Quantity = item.Quantity
                });
            }

            var order = new Order
            {
                OrderNumber = $"VLR-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToLowerInvariant()}",
                UserId = user_id.Value,
                TotalAmount = totalAmount,
                Status = "Confirmed",
                ShippingAddress = request.shippingAddress.Trim(),
                Items = orderItmes
            };

            _db.Orders.Add(order);
            _db.CartItems.RemoveRange(cart);

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();

            return Ok(new
            {
                order.Id,
                order.OrderNumber,
                order.TotalAmount,
                order.Status,
                order.ShippingAddress,
                order.CreatedDttm,
                Items = order.Items.Select(i => new
                {
                    i.ProductId,
                    i.ProductTitle,
                    i.UnitPrice,
                    i.Quantity,
                    SubTotal = i.UnitPrice * i.Quantity
                })
            });
        }

        [HttpGet]
        public async Task<IActionResult> GetMyOrders()
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized();

            var orders = await _db.Orders
                .Include(o => o.Items)
                .Where(o => o.UserId == user_id.Value)
                .OrderByDescending(o => o.CreatedDttm)
                .Select(o => new
                {
                    o.Id,
                    o.OrderNumber,
                    o.ShippingAddress,
                    o.TotalAmount,
                    o.Status,
                    o.CreatedDttm,
                    items = o.Items.Select(i => new
                    {
                        i.ProductId,
                        i.ProductTitle,
                        i.UnitPrice,
                        i.Quantity,
                        SubTotal = i.UnitPrice * i.Quantity
                    })
                })
                .ToListAsync();

            return Ok(orders);
        }
    }
}
