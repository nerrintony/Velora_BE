using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Velora.Database;
using Velora.Database.Entities;

namespace Velora.Api.Services
{
    public class SearchIntent
    {
        public string Reply { get; set; } = string.Empty;
        public string? CategoryName { get; set; }
        public List<string> Keywords { get; set; } = [];
        public decimal? MaxPrice { get; set; }
        public decimal? MinPrice { get; set; }
    }

    public class ChatSearchResponse
    {
        public string Reply { get; set; } = string.Empty;
        public List<ProductDto> ExactMatches { get; set; } = [];
        public List<ProductDto> SimilarProducts { get; set; } = [];
    }

    public record ProductDto(
        int Id,
        string Title,
        string Brand,
        string? Description,
        decimal Price,
        string Category,
        double AverageRating,
        string? ImageUrl
    );

    public class ProductSearchServices
    {
        private readonly VeloraDbContext _db;
        private readonly IChatClient _chat_client;

        public ProductSearchServices(VeloraDbContext db, IChatClient chat_client)
        {
            _db = db;
            _chat_client = chat_client;
        }

        public async Task<ChatSearchResponse> SearchAsync(string userMessage)
        {
            var categories = await _db.Categorys
                .Where(c => c.IsActive)
                .Select(c => new { c.Id, c.Name })
                .ToListAsync();

            var categoryNames = string.Join(", ", categories.Select(c => c.Name));
            var intent = await ExtractIntentAsync(userMessage, categoryNames);

            int? matched_category_id = null;
            if (!string.IsNullOrWhiteSpace(intent.CategoryName))
            {
                var trimmedCat = intent.CategoryName.Trim();
                matched_category_id =
                    categories.FirstOrDefault(c => c.Name.Equals(trimmedCat, StringComparison.OrdinalIgnoreCase))?.Id
                    ?? categories.FirstOrDefault(c => trimmedCat.Contains(c.Name, StringComparison.OrdinalIgnoreCase))?.Id;
            }

            var now = DateTime.UtcNow;
            var query = _db.Products
                .Include(p => p.Category)
                .Where(p => p.IsActive && (p.ExpireDttm == null || p.ExpireDttm > now));

            if (matched_category_id.HasValue)
                query = query.Where(p => p.CategoryId == matched_category_id.Value);

            if (intent.MinPrice.HasValue)
                query = query.Where(p => p.Price >= intent.MinPrice.Value);

            if (intent.MaxPrice.HasValue)
                query = query.Where(p => p.Price <= intent.MaxPrice.Value);

            var candidates = await query.ToListAsync();

            var clean_keywords = intent.Keywords
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim().ToLowerInvariant())
                .Distinct()
                .ToList();

            List<Product> exact_entities;
            if (clean_keywords.Count > 0)
            {
                var scored = candidates
                    .Select(p => new
                    {
                        Product = p,
                        Score = clean_keywords.Count(kw =>
                            p.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                            p.Brand.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                            (p.Description != null && p.Description.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                    })
                    .Where(x => x.Score > 0)
                    .ToList();

                // Prefer products matching ALL extracted keywords; fall back to partial matches if none match all
                var fullMatches = scored.Where(x => x.Score == clean_keywords.Count).ToList();
                var rankedSource = fullMatches.Count > 0 ? fullMatches : scored;

                exact_entities = rankedSource
                    .OrderByDescending(x => x.Score)
                    .ThenByDescending(x => x.Product.AverageRating)
                    .Select(x => x.Product)
                    .Take(5)
                    .ToList();
            }
            else
            {
                exact_entities = candidates
                    .OrderByDescending(p => p.AverageRating)
                    .Take(5)
                    .ToList();
            }

            var exact_id = exact_entities.Select(p => p.Id).ToHashSet();
            var fallbackCategoryId = matched_category_id ?? exact_entities.FirstOrDefault()?.CategoryId;

            var similar_entities = new List<Product>();
            if (fallbackCategoryId.HasValue)
            {
                similar_entities = await _db.Products
                    .Include(p => p.Category)
                    .Where(p => p.IsActive
                        && (p.ExpireDttm == null || p.ExpireDttm > now)
                        && p.CategoryId == fallbackCategoryId.Value
                        && !exact_id.Contains(p.Id))
                    .OrderByDescending(p => p.AverageRating)
                    .Take(5)
                    .ToListAsync();
            }

            return new ChatSearchResponse
            {
                Reply = intent.Reply,
                ExactMatches = exact_entities.Select(MapToDto).ToList(),
                SimilarProducts = similar_entities.Select(MapToDto).ToList()
            };
        }

        private async Task<SearchIntent> ExtractIntentAsync(string userMessage, string availableCategories)
        {
            var system_prompt =
                $"You are Velora's shopping assistant. Store categories: [{availableCategories}]. " +
                "Map the user's request to the closest category from the list (e.g., shoes/boots -> Footwear, jackets -> Outerwear, headphones/watches -> Electronics, bags/backpacks -> Backpacks & Travel, gym/yoga -> Fitness & Sports, desk/chair/keyboard -> Home Office). " +
                "Respond ONLY with raw JSON and no markdown or extra text: " +
                """{"reply":"friendly 1-sentence response","categoryName":"exact category from list or null","keywords":["keyword1","keyword2"],"minPrice":null,"maxPrice":null} """;

            var message = new List<ChatMessage>
            {
                new(ChatRole.System, system_prompt),
                new(ChatRole.User, userMessage)
            };

            try
            {
                var response = await _chat_client.GetResponseAsync(message);
                var raw = response.Text?.Trim() ?? string.Empty;

                var start = raw.IndexOf('{');
                var end = raw.LastIndexOf('}');
                if (start >= 0 && end > start)
                {
                    raw = raw[start..(end + 1)];
                }

                var intent = JsonSerializer.Deserialize<SearchIntent>(raw, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (intent != null)
                    return intent;
            }
            catch (Exception ex)
            {
                return new SearchIntent
                {
                    Reply = $"Fallback search (AI error: {ex.Message}):",
                    Keywords = userMessage.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList()
                };
            }

            return new SearchIntent
            {
                Reply = "Here are products matching your search:",
                Keywords = userMessage.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList()
            };
        }

        private static ProductDto MapToDto(Product p) => new(
            p.Id,
            p.Title,
            p.Brand,
            p.Description,
            p.Price,
            p.Category?.Name ?? "General",
            p.AverageRating,
            p.ImageUrl);
    }
}