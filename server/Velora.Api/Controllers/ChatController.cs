using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Velora.Api.Services;

namespace Velora.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ChatController : ControllerBase
    {
        private readonly IProductSearchService _search_service;

        public ChatController(IProductSearchService searchServices)
        {
            _search_service = searchServices;
        }
        public record ChatSearchRequest(
            string Message,
            decimal? MaxPrice = null,
            decimal? MinPrice = null,
            string? SortBy = null,
            List<int>? CategoryIds = null,
            string? Brand = null,
            bool? InStockOnly = null,
            List<string>? ExcludeTerms = null);
        
        [EnableRateLimiting("search")]
        [HttpPost("search")]
        public async Task<IActionResult> Search([FromBody] ChatSearchRequest request, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(request.Message))
                return BadRequest(new { message = "Message cannot be empty" });

            if (request.MinPrice is < 0)
                return BadRequest(new { message = "Minimum price cannot be negative." });

            if (request.MaxPrice is <= 0)
                return BadRequest(new { message = "Maximum price must be greater than 0." });

            if (request.MinPrice.HasValue && request.MaxPrice.HasValue && request.MinPrice.Value > request.MaxPrice.Value)
                return BadRequest(new { message = "Minimum price cannot be greater than maximum price." });

            if (!string.IsNullOrWhiteSpace(request.SortBy) &&
                !SearchSortOptions.AllowedSorts.Contains(request.SortBy.Trim()))
            {
                return BadRequest(new
                {
                    message = "Invalid sortBy value. Allowed values: relevance, price_asc, price_desc, rating, newest."
                });
            }

            var overrides = new SearchFilterOverrides(
                MaxPrice: request.MaxPrice,
                MinPrice: request.MinPrice,
                SortBy: request.SortBy,
                CategoryIds: request.CategoryIds,
                Brand: request.Brand,
                InStockOnly: request.InStockOnly,
                ExcludeTerms: request.ExcludeTerms);

            var result = await _search_service.SearchAsync(request.Message, overrides, ct);
            return Ok(result);
        }
    }
}
