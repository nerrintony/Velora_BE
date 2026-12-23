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
    public class CartController : ControllerBase
    {
        private readonly VeloraDbContext _db;

        public CartController(VeloraDbContext db)
        {
            _db = db;
        }

        public record AddToCartRequest(int ProductId, int Quantity = 1);
        public record UpdateCartQuantityRequest(int Quantity);

        [HttpGet()]
        public async Task<IActionResult> GetCart()
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized();

            var items = await _db.CartItems
                .Include(c => c.Product)
                .Where(c => c.UserId == user_id.Value)
                .OrderByDescending(c => c.CreatedDttm)
                .Select(c => new
                {
                    c.Id,
                    c.ProductId,
                    c.Product.Title,
                    c.Product.Brand,
                    c.Product.Price,
                    c.Product.ImageUrl,
                    c.Product.StockQuantity,
                    c.Quantity,
                    SubTotal = c.Quantity * c.Product.Price
                })
                .ToListAsync();

            return Ok(new
            {
                items,
                totalItems = items.Sum(i => i.Quantity),
                totalAmount = items.Sum(i => i.SubTotal)
            });
        }

        [HttpPost]
        public async Task<IActionResult> AddToCart([FromBody] AddToCartRequest request)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized();

            if (request.Quantity <= 0)
                return BadRequest("Quantity must be greater than zero.");

            var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == request.ProductId && p.IsActive);
            if (product == null)
                return NotFound("Product not found.");

            var existing_cart_item = await _db.CartItems.FirstOrDefaultAsync(c => c.UserId == user_id.Value && c.ProductId == request.ProductId);

            var new_quantity = (existing_cart_item?.Quantity ?? 0) + request.Quantity;
            if (new_quantity > product.StockQuantity)
                return BadRequest($"Cannot add {request.Quantity} items to cart. Only {product.StockQuantity - (existing_cart_item?.Quantity ?? 0)} items left in stock.");

            if (existing_cart_item != null)
            {
                existing_cart_item.Quantity = new_quantity;
                existing_cart_item.UpdatedDttm = DateTime.UtcNow;
            }
            else
            {
                _db.CartItems.Add(new CartItem
                {
                    UserId = user_id.Value,
                    ProductId = request.ProductId,
                    Quantity = request.Quantity,
                });
            }

            await _db.SaveChangesAsync();
            return Ok(new
            {
                message = "Item added to cart successfully.",
                totalItems = await _db.CartItems.Where(c => c.UserId == user_id.Value).SumAsync(c => c.Quantity)
            });
        }

        [HttpPut("{productid:int}")]
        public async Task<IActionResult> UpdateQuantity(int productid, [FromBody] UpdateCartQuantityRequest request)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized();

            var cart_item = await _db.CartItems
                .Include(c => c.Product)
                .FirstOrDefaultAsync(c => c.UserId == user_id.Value && c.ProductId == productid);

            if (cart_item == null)
                return NotFound("Cart item not found.");

            if (request.Quantity <= 0)
            {
                _db.CartItems.Remove(cart_item);
                await _db.SaveChangesAsync();
                return Ok(new
                {
                    message = "Item removed from cart.",
                    totalItems = await _db.CartItems.Where(c => c.UserId == user_id.Value).SumAsync(c => c.Quantity)
                });
            }

            if (request.Quantity > cart_item.Product.StockQuantity)
                return BadRequest($"Cannot update quantity to {request.Quantity}. Only {cart_item.Product.StockQuantity} items left in stock.");

            cart_item.Quantity = request.Quantity;
            cart_item.UpdatedDttm = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            return Ok(new
            {
                message = "Cart item quantity updated successfully.",
                totalItems = await _db.CartItems.Where(c => c.UserId == user_id.Value).SumAsync(c => c.Quantity)
            });
        }

        [HttpDelete("{productid:int}")]
        public async Task<IActionResult> RemoveItems(int productId)
        {
            var user_id = User.GetUserId();
            if(!user_id.HasValue)
                return Unauthorized();

            var cart_item = await _db.CartItems.FirstOrDefaultAsync(c => c.UserId == user_id && c.ProductId == productId);

            if(cart_item == null)
                return NotFound("Cart item not found.");

            _db.CartItems.Remove(cart_item);
            await _db.SaveChangesAsync();

            return Ok(new
            {
                message = "Item removed from cart.",
                totalItems = await _db.CartItems.Where(c => c.UserId == user_id.Value).SumAsync(c => c.Quantity)
            });
        }
    }
}
