using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Velora.Api.Extensions;
using Velora.Api.Models;
using Velora.Api.Services;
using Velora.Database;
using Velora.Database.Entities;

namespace Velora.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ProductController : Controller
    {
        private readonly VeloraDbContext _db;
        private readonly IFileStorageService _fileStorage;
        private readonly IHostEnvironment _env;
        private const long MaxMultipartRequestBytes = 6 * 1024 * 1024; // headroom for multipart headers around a 5 MB file

        public ProductController(VeloraDbContext db, IFileStorageService fileStorage, IHostEnvironment env)
        {
            _db = db;
            _fileStorage = fileStorage;
            _env = env;
        }

        [HttpGet("categories")]
        public async Task<IActionResult> GetCategories()
        {
            var categories = await _db.Categorys
                .AsNoTracking()
                .Where(c => c.IsActive)
                .Select(c => new
                {
                    c.Id,
                    c.Name,
                    c.Description
                })
                .ToListAsync();

            return Ok(categories);
        }

        [HttpGet()]
        public async Task<IActionResult> GetProducts(
            [FromQuery] int? categoryId,
            [FromQuery] decimal? maxPrice,
            [FromQuery] string? search)
        {
            var now = DateTime.UtcNow;

            var query = _db.Products
                .AsNoTracking()
                .Where(p => p.IsActive && (p.ExpireDttm == null || p.ExpireDttm > now));

            if (categoryId.HasValue)
                query = query.Where(q => q.CategoryId == categoryId.Value);

            if (maxPrice.HasValue)
                query = query.Where(q => q.Price <= maxPrice.Value);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(p =>
                    p.Title.Contains(term) ||
                    p.Brand.Contains(term) ||
                    (p.Description != null && p.Description.Contains(term)));
            }

            var products = await query
                .OrderByDescending(p => p.AverageRating)
                .Select(p => new
                {
                    p.Id,
                    p.Title,
                    p.Brand,
                    p.Description,
                    p.Price,
                    p.StockQuantity,
                    p.AverageRating,
                    p.ReviewCount,
                    p.ImageUrl,
                    Category = p.Category.Name
                })
                .ToListAsync();

            return Ok(products);
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetProductById(int id)
        {
            var product = await _db.Products
                .AsNoTracking()
                .Where(p => p.Id == id && p.IsActive)
                .Select(p => new
                {
                    p.Id,
                    p.Title,
                    p.Brand,
                    p.Description,
                    p.Price,
                    p.StockQuantity,
                    p.AverageRating,
                    p.ReviewCount,
                    p.ImageUrl,
                    Category = p.Category.Name,
                    Reviews = p.Reviews
                        .Select(r => new
                        {
                            r.Id,
                            r.Rating,
                            r.Comment,
                            r.CreatedDttm
                        })
                })
                .FirstOrDefaultAsync();

            return product == null ? NotFound() : Ok(product);
        }

        // POST: api/product
        [Authorize(Roles = UserRoles.Seller)]
        [HttpPost]
        public async Task<IActionResult> AddProduct([FromBody] CreateProductRequest request)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Brand))
                return BadRequest(new { message = "Title and brand are required." });

            if (request.Price <= 0)
                return BadRequest(new { message = "Price must be greater than 0." });

            if (request.StockQuantity < 0)
                return BadRequest(new { message = "Stock quantity cannot be negative." });

            var categoryExists = await _db.Categorys
                .AnyAsync(c => c.Id == request.CategoryId && c.IsActive);

            if (!categoryExists)
                return BadRequest(new { message = "Invalid or inactive category." });

            var product = new Product
            {
                Title = request.Title.Trim(),
                Brand = request.Brand.Trim(),
                Description = request.Description?.Trim() ?? string.Empty,
                Price = request.Price,
                StockQuantity = request.StockQuantity,
                CategoryId = request.CategoryId,
                ImageUrl = request.ImageUrl?.Trim() ?? string.Empty,
                SellerId = user_id.Value,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };

            _db.Products.Add(product);
            await _db.SaveChangesAsync();

            return StatusCode(StatusCodes.Status201Created, new
            {
                message = "Product added successfully.",
                productId = product.Id
            });
        }

        // PUT: api/product/5
        [Authorize(Roles = UserRoles.Seller)]
        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdateProduct(int id, [FromBody] CreateProductRequest request)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            var product = await _db.Products
                .FirstOrDefaultAsync(p => p.Id == id && p.IsActive);

            if (product == null)
                return NotFound(new { message = "Product not found." });

            if (product.SellerId != user_id.Value)
                return Forbid();

            if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Brand))
                return BadRequest(new { message = "Title and brand are required." });

            if (request.Price <= 0)
                return BadRequest(new { message = "Price must be greater than 0." });

            if (request.StockQuantity < 0)
                return BadRequest(new { message = "Stock quantity cannot be negative." });

            var categoryExists = await _db.Categorys
                .AnyAsync(c => c.Id == request.CategoryId && c.IsActive);

            if (!categoryExists)
                return BadRequest(new { message = "Invalid or inactive category." });

            product.Title = request.Title.Trim();
            product.Brand = request.Brand.Trim();
            product.Description = request.Description?.Trim() ?? string.Empty;
            product.Price = request.Price;
            product.StockQuantity = request.StockQuantity;
            product.CategoryId = request.CategoryId;
            product.UpdateAt = DateTime.UtcNow;

            // Preserve existing image URL if omitted or blank
            if (!string.IsNullOrWhiteSpace(request.ImageUrl))
                product.ImageUrl = request.ImageUrl.Trim();

            await _db.SaveChangesAsync();

            return Ok(new
            {
                message = "Product updated successfully.",
                productId = product.Id
            });
        }

        // DELETE: api/product/5 (hard delete — only for products without order history)
        [Authorize(Roles = UserRoles.Seller)]
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> DeleteProduct(int id)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            var product = await _db.Products
                .FirstOrDefaultAsync(p => p.Id == id);

            if (product == null)
                return NotFound(new { message = "Product not found." });

            if (product.SellerId != user_id.Value)
                return Forbid();

            var hasOrders = await _db.OrderItems.AnyAsync(oi => oi.ProductId == id);
            if (hasOrders)
            {
                return Conflict(new
                {
                    message = "This product is referenced by existing orders and cannot be deleted. Disable it instead."
                });
            }

            var oldImageUrl = product.ImageUrl;
            _db.Products.Remove(product);

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                return Conflict(new
                {
                    message = "This product cannot be deleted because it is still referenced by other records. Disable it instead."
                });
            }

            await _fileStorage.DeleteProductImageAsync(oldImageUrl);

            return Ok(new
            {
                message = "Product deleted successfully."
            });
        }

        // PATCH: api/product/5/enable-disable
        [Authorize(Roles = UserRoles.Seller)]
        [HttpPatch("{id:int}/enable-disable")]
        public async Task<IActionResult> ToggleProductStatus(int id)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            var product = await _db.Products
                .FirstOrDefaultAsync(p => p.Id == id);

            if (product == null)
                return NotFound(new { message = "Product not found." });

            if (product.SellerId != user_id.Value)
                return Forbid();

            product.UpdateAt = DateTime.UtcNow;
            product.IsActive = !product.IsActive;
            await _db.SaveChangesAsync();

            return Ok(new
            {
                message = product.IsActive
                    ? "Product enabled successfully."
                    : "Product disabled successfully.",
                isActive = product.IsActive
            });
        }

        // GET: api/product/my-products?isActive=true&search=bottle&page=1&pageSize=20
        [Authorize(Roles = UserRoles.Seller)]
        [HttpGet("my-products")]
        public async Task<IActionResult> GetMyProducts(
            [FromQuery] bool? isActive = null,
            [FromQuery] string? search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            page = Math.Max(page, 1);
            pageSize = Math.Clamp(pageSize, 1, 50);

            var query = _db.Products
                .AsNoTracking()
                .Where(p => p.SellerId == user_id.Value);

            if (isActive.HasValue)
                query = query.Where(p => p.IsActive == isActive.Value);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(p => p.Title.Contains(term) || p.Brand.Contains(term));
            }

            var totalCount = await query.CountAsync();

            var items = await query
                .OrderByDescending(p => p.CreatedAt)
                .ThenByDescending(p => p.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(p => new
                {
                    p.Id,
                    p.Title,
                    p.Brand,
                    p.Description,
                    p.Price,
                    p.StockQuantity,
                    p.CategoryId,
                    p.ImageUrl,
                    p.IsActive,
                    p.CreatedAt
                })
                .ToListAsync();

            return Ok(new
            {
                items,
                page,
                pageSize,
                totalCount,
                totalPages = (int)Math.Ceiling(totalCount / (double)pageSize)
            });
        }

        // POST: api/product/seed
        // TODO: Restrict to Development or Admin role before deploying
        [HttpPost("seed")]
        public async Task<IActionResult> SeedSampleCatalog()
        {
            if (!_env.IsDevelopment())
                return NotFound();

            var existingCategoryNames = await _db.Categorys
                .Select(c => c.Name)
                .ToHashSetAsync();

            var catalog = new List<Category>
            {
                new()
                {
                    Name = "Footwear",
                    Description = "Running, trail, and trekking shoes",
                    Products = new List<Product>
                    {
                        new() { Title = "AlpineGrip Waterproof Trekking Boots", Brand = "Quechua", Description = "Mid-ankle waterproof hiking shoes with snow traction sole", Price = 3499, StockQuantity = 15, AverageRating = 4.7, ReviewCount = 42 },
                        new() { Title = "CloudStride Road Running Shoes", Brand = "Asics", Description = "Lightweight breathable daily running sneakers with gel cushioning", Price = 2799, StockQuantity = 25, AverageRating = 4.5, ReviewCount = 31 },
                        new() { Title = "UrbanWalk Slip-On Sneakers", Brand = "Skechers", Description = "Memory foam casual walking shoes for everyday comfort", Price = 4299, StockQuantity = 10, AverageRating = 4.3, ReviewCount = 19 },
                        new() { Title = "TerraTrail Outdoor Sandals", Brand = "Woodland", Description = "Rugged multi-terrain sandals with quick-dry straps and rubber grip", Price = 2199, StockQuantity = 18, AverageRating = 4.2, ReviewCount = 14 }
                    }
                },
                new()
                {
                    Name = "Outerwear",
                    Description = "Jackets, fleeces, and rain gear",
                    Products = new List<Product>
                    {
                        new() { Title = "SubZero Insulated Down Jacket", Brand = "Columbia", Description = "Thermal winter parka rated for -10C mountain weather", Price = 5999, StockQuantity = 8, AverageRating = 4.8, ReviewCount = 54 },
                        new() { Title = "StormShield Packable Rain Jacket", Brand = "Decathlon", Description = "Lightweight windproof and waterproof shell jacket", Price = 1899, StockQuantity = 30, AverageRating = 4.4, ReviewCount = 27 },
                        new() { Title = "ArcticFleece Half-Zip Pullover", Brand = "Forclaz", Description = "Warm breathable microfleece mid-layer for cold mornings and treks", Price = 1299, StockQuantity = 22, AverageRating = 4.6, ReviewCount = 36 },
                        new() { Title = "AeroWind Running Windcheater", Brand = "Nike", Description = "Ultra-lightweight water-repellent training jacket with reflective trim", Price = 3799, StockQuantity = 14, AverageRating = 4.5, ReviewCount = 21 }
                    }
                },
                new()
                {
                    Name = "Electronics",
                    Description = "Audio, wearables, and accessories",
                    Products = new List<Product>
                    {
                        new() { Title = "BassPulse Wireless ANC Headphones", Brand = "Sony", Description = "Over-ear Bluetooth noise-canceling headphones with 35h battery", Price = 6499, StockQuantity = 12, AverageRating = 4.6, ReviewCount = 63 },
                        new() { Title = "FitTrack GPS Multisport Watch", Brand = "Garmin", Description = "Heart rate, altitude, and GPS tracking smartwatch for outdoor sports", Price = 8999, StockQuantity = 7, AverageRating = 4.8, ReviewCount = 38 },
                        new() { Title = "BoomBox Mini Waterproof Speaker", Brand = "JBL", Description = "Compact IP67 waterproof portable Bluetooth speaker with 12h playtime", Price = 3299, StockQuantity = 20, AverageRating = 4.5, ReviewCount = 49 },
                        new() { Title = "VoltCore 20000mAh Fast Power Bank", Brand = "Anker", Description = "22.5W USB-C PD portable charger for phones and tablets", Price = 2499, StockQuantity = 28, AverageRating = 4.7, ReviewCount = 74 }
                    }
                },
                new()
                {
                    Name = "Backpacks & Travel",
                    Description = "Trekking rucksacks, laptop bags, and travel gear",
                    Products = new List<Product>
                    {
                        new() { Title = "SummitPro 50L Trekking Rucksack", Brand = "Forclaz", Description = "Ergonomic multi-day hiking backpack with rain cover and aluminum frame", Price = 4499, StockQuantity = 11, AverageRating = 4.7, ReviewCount = 33 },
                        new() { Title = "VaultTech Waterproof Laptop Backpack", Brand = "Samsonite", Description = "Anti-theft 15.6-inch padded laptop bag with USB charging port", Price = 3199, StockQuantity = 19, AverageRating = 4.6, ReviewCount = 45 },
                        new() { Title = "GlideAir Hard-Shell Cabin Trolley", Brand = "American Tourister", Description = "Lightweight 55cm polycarbonate carry-on suitcase with 360 spinner wheels", Price = 4999, StockQuantity = 9, AverageRating = 4.4, ReviewCount = 28 },
                        new() { Title = "MetroLite Crossbody Sling Bag", Brand = "Wildcraft", Description = "Compact water-resistant everyday organizer pouch for essentials", Price = 899, StockQuantity = 35, AverageRating = 4.2, ReviewCount = 17 }
                    }
                },
                new()
                {
                    Name = "Fitness & Sports",
                    Description = "Workout equipment, yoga gear, and hydration",
                    Products = new List<Product>
                    {
                        new() { Title = "ZenGrip 6mm Non-Slip Yoga Mat", Brand = "Boldfit", Description = "High-density TPE exercise mat with alignment lines and carry strap", Price = 799, StockQuantity = 40, AverageRating = 4.4, ReviewCount = 52 },
                        new() { Title = "IronFlex Adjustable Dumbbell Pair", Brand = "Kore", Description = "20kg home gym dumbbell set with anti-slip steel rods", Price = 2699, StockQuantity = 14, AverageRating = 4.3, ReviewCount = 29 },
                        new() { Title = "HydroChill 1L Insulated Steel Flask", Brand = "Milton", Description = "Double-wall vacuum stainless steel bottle keeping drinks cold for 24h", Price = 699, StockQuantity = 50, AverageRating = 4.6, ReviewCount = 81 },
                        new() { Title = "PowerLoop Resistance Bands Kit", Brand = "Strauss", Description = "Set of 5 heavy-duty latex workout bands with door anchor and handles", Price = 999, StockQuantity = 32, AverageRating = 4.5, ReviewCount = 24 }
                    }
                },
                new()
                {
                    Name = "Home Office",
                    Description = "Ergonomic chairs, desk accessories, and peripherals",
                    Products = new List<Product>
                    {
                        new() { Title = "ErgoMesh High-Back Office Chair", Brand = "Green Soul", Description = "Breathable mesh ergonomic chair with adjustable lumbar support and headrest", Price = 11499, StockQuantity = 6, AverageRating = 4.7, ReviewCount = 47 },
                        new() { Title = "KeyCraft Wireless Mechanical Keyboard", Brand = "Keychron", Description = "Compact 75% backlit mechanical keyboard with multi-device Bluetooth", Price = 6999, StockQuantity = 10, AverageRating = 4.8, ReviewCount = 39 },
                        new() { Title = "AluRise Adjustable Laptop Stand", Brand = "Portronics", Description = "Foldable ventilated aluminum desk riser for 11 to 17-inch laptops", Price = 1199, StockQuantity = 27, AverageRating = 4.5, ReviewCount = 61 },
                        new() { Title = "LumiDesk Eye-Care LED Task Lamp", Brand = "Philips", Description = "Dimmable touch-control desk lamp with 3 color temperature modes", Price = 1599, StockQuantity = 21, AverageRating = 4.4, ReviewCount = 34 }
                    }
                }
            };

            var newCategories = catalog
                .Where(c => !existingCategoryNames.Contains(c.Name))
                .ToList();

            if (newCategories.Count == 0)
            {
                return Ok(new { message = "All sample categories are already seeded." });
            }

            _db.Categorys.AddRange(newCategories);
            await _db.SaveChangesAsync();

            var addedProductsCount = newCategories.Sum(c => c.Products.Count);
            return Ok(new
            {
                message = $"Added {newCategories.Count} new categories and {addedProductsCount} products."
            });
        }

        // POST: api/product/5/image (multipart/form-data, key: "file")
        [Authorize(Roles = UserRoles.Seller)]
        [HttpPost("{id:int}/image")]
        [RequestSizeLimit(MaxMultipartRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxMultipartRequestBytes)]
        public async Task<IActionResult> UploadProductImage(int id, [FromForm] IFormFile file, CancellationToken ct)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (product == null)
                return NotFound(new { message = "Product not found." });

            if (product.SellerId != user_id.Value)
                return Forbid();
            
            var oldImageUrl = product.ImageUrl;

            var upload = await _fileStorage.SaveProductImageAsync(file, ct);
            if (!upload.Succeeded)
                return BadRequest(new { message = upload.ErrorMessage });

            product.ImageUrl = upload.Url;
            product.UpdateAt = DateTime.UtcNow;

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch
            {
                await _fileStorage.DeleteProductImageAsync(upload.Url, CancellationToken.None);
                throw;
            }

            await _fileStorage.DeleteProductImageAsync(oldImageUrl, CancellationToken.None);

            return Ok(new
            {
                message = "Product image uploaded successfully.",
                productId = product.Id,
                imageUrl = product.ImageUrl
            });
        }

        #region Product Review

        public record SubmitReviewRequest(
            [param: Range(1, 5, ErrorMessage = "Rating must be between 1 and 5.")] int Rating,
            [param: MaxLength(1000)] string Comment
        );

        // GET: api/product/5/review
        [HttpGet("{id:int}/review")]
        public async Task<IActionResult> GetReview(int id)
        {
            var product = await _db.Products
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == id && p.IsActive);

            if (product == null)
                return NotFound(new { message = "Product not found." });

            var reviews = await _db.ProductReviews
                .AsNoTracking()
                .Include(r => r.User)
                .Where(r => r.ProductId == id)
                .OrderByDescending(r => r.CreatedDttm)
                .Select(r => new
                {
                    r.Id,
                    r.UserId,
                    r.Rating,
                    ReviewerName = r.User.Name,
                    r.Comment,
                    r.CreatedDttm
                })
                .ToListAsync();

            return Ok(new
            {
                productId = product.Id,
                averageRating = product.AverageRating,
                reviewCount = product.ReviewCount,
                reviews
            });
        }

        // POST: api/product/5/reviews
        [Authorize]
        [HttpPost("{id:int}/reviews")]
        public async Task<IActionResult> AddReview(int id, [FromBody] SubmitReviewRequest request)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            var product = await _db.Products
                .FirstOrDefaultAsync(p => p.Id == id && p.IsActive);
            if (product == null)
                return NotFound(new { message = "Product not found." });

            var hasPurchased = await _db.Orders
                .AnyAsync(o => o.UserId == user_id.Value && o.Items
                    .Any(i => i.ProductId == id));
            if (!hasPurchased)
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = "User must purchase the product before submitting a review."
                });

            var already_reviewed = await _db.ProductReviews
                .AnyAsync(r => r.ProductId == id && r.UserId == user_id.Value);
            if (already_reviewed)
                return BadRequest(new { message = "User has already submitted a review for this product." });

            var review = new ProductReview
            {
                ProductId = id,
                UserId = user_id.Value,
                Rating = request.Rating,
                Comment = request.Comment?.Trim() ?? string.Empty,
                CreatedDttm = DateTime.UtcNow
            };

            await using var transaction = await _db.Database.BeginTransactionAsync();

            _db.ProductReviews.Add(review);
            await _db.SaveChangesAsync();

            await RecalculateProductRatingAsync(product);
            await _db.SaveChangesAsync();

            await transaction.CommitAsync();

            return StatusCode(StatusCodes.Status201Created, new
            {
                message = "Review submitted successfully.",
                reviewId = review.Id,
                averageRating = product.AverageRating,
                reviewCount = product.ReviewCount
            });
        }

        // PUT: api/product/5/reviews
        [Authorize]
        [HttpPut("{id:int}/reviews")]
        public async Task<IActionResult> UpdateReview(int id, [FromBody] SubmitReviewRequest request)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            var product = await _db.Products
                .FirstOrDefaultAsync(p => p.Id == id && p.IsActive);
            if (product == null)
                return NotFound(new { message = "Product not found." });

            var review = await _db.ProductReviews
                .FirstOrDefaultAsync(r => r.ProductId == id && r.UserId == user_id.Value);
            if (review == null)
                return NotFound(new { message = "Review not found for this user and product." });

            await using var transaction = await _db.Database.BeginTransactionAsync();

            review.Rating = request.Rating;
            review.Comment = request.Comment?.Trim() ?? string.Empty;
            await _db.SaveChangesAsync();

            await RecalculateProductRatingAsync(product);
            await _db.SaveChangesAsync();

            await transaction.CommitAsync();

            return Ok(new
            {
                message = "Review updated successfully.",
                reviewId = review.Id,
                averageRating = product.AverageRating,
                reviewCount = product.ReviewCount
            });
        }

        // DELETE: api/product/5/reviews
        [Authorize]
        [HttpDelete("{id:int}/reviews")]
        public async Task<IActionResult> DeleteReview(int id)
        {
            var user_id = User.GetUserId();
            if (!user_id.HasValue)
                return Unauthorized(new { message = "User not authenticated." });

            var product = await _db.Products
                .FirstOrDefaultAsync(p => p.Id == id && p.IsActive);
            if (product == null)
                return NotFound(new { message = "Product not found." });

            var review = await _db.ProductReviews
                .FirstOrDefaultAsync(r => r.ProductId == id && r.UserId == user_id.Value);
            if (review == null)
                return NotFound(new { message = "Review not found for this user and product." });

            await using var transaction = await _db.Database.BeginTransactionAsync();

            _db.ProductReviews.Remove(review);
            await _db.SaveChangesAsync();

            await RecalculateProductRatingAsync(product);
            await _db.SaveChangesAsync();

            await transaction.CommitAsync();

            return Ok(new
            {
                message = "Review deleted successfully.",
                averageRating = product.AverageRating,
                reviewCount = product.ReviewCount
            });
        }

        private async Task RecalculateProductRatingAsync(Product product)
        {
            var count = await _db.ProductReviews
                .CountAsync(r => r.ProductId == product.Id);

            var average = count > 0
                ? await _db.ProductReviews
                    .Where(r => r.ProductId == product.Id)
                    .AverageAsync(r => (double)r.Rating)
                : 0;

            product.ReviewCount = count;
            product.AverageRating = Math.Round(average, 1);
        }

        #endregion Product Review
    }
}