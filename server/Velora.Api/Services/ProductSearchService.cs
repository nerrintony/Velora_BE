using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Velora.Database;
using Velora.Database.Entities;

namespace Velora.Api.Services
{
    public class SearchIntent
    {
        public string Reply { get; set; } = string.Empty;
        public List<int> CategoryIds { get; set; } = [];
        public string? Brand { get; set; }
        public List<string> Keywords { get; set; } = [];
        public List<string> ExpandedKeywords { get; set; } = [];
        public List<string> ExcludeTerms { get; set; } = [];
        public decimal? MinPrice { get; set; }
        public decimal? MaxPrice { get; set; }
        public bool InStockOnly { get; set; }
        public string SortBy { get; set; } = "relevance"; // relevance | price_asc | price_desc | rating | newest
    }

    public class ChatSearchResponse
    {
        public string Reply { get; set; } = string.Empty;
        public List<ProductDto> ExactMatches { get; set; } = [];
        public List<ProductDto> SimilarProducts { get; set; } = [];
        public List<string> RelaxedFilters { get; set; } = [];
        public SearchIntent? AppliedFilters { get; set; }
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

    public class ProductSearchServices : IProductSearchService
    {
        private readonly VeloraDbContext _db;
        private readonly IChatClient _chat_client;
        private readonly ILogger<ProductSearchServices> _logger;

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "and", "are", "best", "buy", "can", "cheap", "find", "for", "from",
            "get", "good", "have", "i", "in", "is", "item", "items", "looking", "me", "my",
            "need", "of", "on", "or", "please", "product", "products", "recommend", "search",
            "show", "some", "something", "suggest", "than", "that", "the", "to", "under",
            "below", "above", "over", "between", "less", "more", "want", "with", "without",
            "not", "no", "in-stock", "stock", "available", "rs", "inr", "price", "cost"
        };

        private sealed record CategoryInfo(int Id, string Name, string? Description);
        private sealed record ScoredProduct(Product Product, int PrimaryHits, int Score, bool CategoryMatched, bool BrandMatched);

        public ProductSearchServices(
            VeloraDbContext db,
            IChatClient chat_client,
            ILogger<ProductSearchServices> logger)
        {
            _db = db;
            _chat_client = chat_client;
            _logger = logger;
        }

        public async Task<ChatSearchResponse> SearchAsync(
            string userMessage,
            SearchFilterOverrides? overrides = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(userMessage))
            {
                return new ChatSearchResponse
                {
                    Reply = "Tell me what product, category, or budget you're looking for."
                };
            }

            var now = DateTime.UtcNow;

            var categories = await _db.Categorys
                .AsNoTracking()
                .Where(c => c.IsActive)
                .Select(c => new CategoryInfo(c.Id, c.Name, c.Description))
                .ToListAsync(ct);

            var validCategoryIds = categories.Select(c => c.Id).ToHashSet();

            var availableBrands = await _db.Products
                .AsNoTracking()
                .Where(p => p.IsActive && (p.ExpireDttm == null || p.ExpireDttm > now))
                .Select(p => p.Brand)
                .Distinct()
                .OrderBy(b => b)
                .ToListAsync(ct);

            var rawIntent = await ExtractIntentAsync(userMessage.Trim(), categories, availableBrands, ct);
            var intent = SanitizeIntent(rawIntent, validCategoryIds, availableBrands);

            var brandFromOverride = false;
            var categoryFromOverride = false;

            if (overrides != null)
            {
                var hasMinOverride = overrides.MinPrice is >= 0m;
                var hasMaxOverride = overrides.MaxPrice is > 0m;

                if (hasMinOverride)
                    intent.MinPrice = overrides.MinPrice!.Value;

                if (hasMaxOverride)
                    intent.MaxPrice = overrides.MaxPrice!.Value;

                if (intent.MinPrice.HasValue && intent.MaxPrice.HasValue && intent.MinPrice.Value > intent.MaxPrice.Value)
                {
                    if (hasMinOverride && hasMaxOverride)
                        (intent.MinPrice, intent.MaxPrice) = (intent.MaxPrice, intent.MinPrice);
                    else if (hasMaxOverride)
                        intent.MinPrice = null;
                    else
                        intent.MaxPrice = null;
                }

                if (!string.IsNullOrWhiteSpace(overrides.SortBy))
                {
                    var sort = overrides.SortBy.Trim().ToLowerInvariant();
                    if (SearchSortOptions.AllowedSorts.Contains(sort))
                        intent.SortBy = sort;
                }

                if (overrides.InStockOnly.HasValue)
                    intent.InStockOnly = overrides.InStockOnly.Value;

                if (overrides.CategoryIds is { Count: > 0 })
                {
                    var validRequested = overrides.CategoryIds
                        .Where(validCategoryIds.Contains)
                        .Distinct()
                        .ToList();

                    if (validRequested.Count == 0)
                    {
                        intent.CategoryIds = [];
                        return new ChatSearchResponse
                        {
                            Reply = "No active categories matched the selected filter.",
                            AppliedFilters = intent
                        };
                    }

                    intent.CategoryIds = validRequested;
                    categoryFromOverride = true;
                }

                if (!string.IsNullOrWhiteSpace(overrides.Brand))
                {
                    var trimmed = overrides.Brand.Trim();
                    var matchedBrand = availableBrands.FirstOrDefault(
                        b => b.Equals(trimmed, StringComparison.OrdinalIgnoreCase));

                    if (matchedBrand == null)
                    {
                        intent.Brand = trimmed;
                        return new ChatSearchResponse
                        {
                            Reply = $"No active products found for brand '{trimmed}'.",
                            AppliedFilters = intent
                        };
                    }

                    intent.Brand = matchedBrand;
                    brandFromOverride = true;
                }

                if (overrides.ExcludeTerms is { Count: > 0 })
                {
                    intent.ExcludeTerms = intent.ExcludeTerms
                        .Concat(overrides.ExcludeTerms
                            .Where(t => !string.IsNullOrWhiteSpace(t))
                            .Select(t => t.Trim()))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }

            var query = _db.Products
                .AsNoTracking()
                .Include(p => p.Category)
                .Where(p => p.IsActive && (p.ExpireDttm == null || p.ExpireDttm > now));

            if (intent.MinPrice.HasValue)
                query = query.Where(p => p.Price >= intent.MinPrice.Value);

            if (intent.MaxPrice.HasValue)
                query = query.Where(p => p.Price <= intent.MaxPrice.Value);

            if (intent.InStockOnly)
                query = query.Where(p => p.StockQuantity > 0);

            var inBudgetCandidates = await query.ToListAsync(ct);

            var excludeStems = TokenizeAndStem(string.Join(' ', intent.ExcludeTerms));
            if (excludeStems.Count > 0)
            {
                inBudgetCandidates = inBudgetCandidates
                    .Where(p => !ContainsAnyTerm(p, excludeStems))
                    .ToList();
            }

            var primaryKeywords = NormalizeKeywordList(intent.Keywords);
            var expandedKeywords = NormalizeKeywordList(intent.ExpandedKeywords)
                .Except(primaryKeywords, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var categoryFilterSet = intent.CategoryIds.ToHashSet();
            var relaxedFilters = new List<string>();

            var scored = inBudgetCandidates
                .Select(p => ScoreProduct(p, primaryKeywords, expandedKeywords, categoryFilterSet, intent.Brand))
                .ToList();

            List<ScoredProduct> exactRanked;

            // Pass 1: apply category + brand filters strictly if provided
            var strictPool = scored.AsEnumerable();
            if (categoryFilterSet.Count > 0)
                strictPool = strictPool.Where(x => x.CategoryMatched);
            if (!string.IsNullOrWhiteSpace(intent.Brand))
                strictPool = strictPool.Where(x => x.BrandMatched);

            var strictList = strictPool.ToList();

            if (primaryKeywords.Count > 0)
            {
                var allPrimary = strictList.Where(x => x.PrimaryHits == primaryKeywords.Count).ToList();
                var anyPositive = strictList.Where(x => x.Score > 0).ToList();
                exactRanked = allPrimary.Count > 0 ? allPrimary : anyPositive;

                // Pass 2: if brand filter eliminated everything, drop hard brand filter (keep boost)
                if (exactRanked.Count == 0 && !string.IsNullOrWhiteSpace(intent.Brand))
                {
                    var noBrandPool = categoryFilterSet.Count > 0
                        ? scored.Where(x => x.CategoryMatched && x.Score > 0).ToList()
                        : scored.Where(x => x.Score > 0).ToList();

                    if (noBrandPool.Count > 0)
                    {
                        exactRanked = noBrandPool;
                        relaxedFilters.Add("brand");
                    }
                }

                // Pass 3: if LLM category guess eliminated everything, search across all categories
                if (exactRanked.Count == 0 && categoryFilterSet.Count > 0)
                {
                    var crossCategory = scored
                        .Where(x => x.PrimaryHits > 0 || x.Score >= 3)
                        .ToList();

                    if (crossCategory.Count > 0)
                    {
                        exactRanked = crossCategory;
                        relaxedFilters.Add("category");
                    }
                }
            }
            else
            {
                exactRanked = strictList;

                if (exactRanked.Count == 0 && !string.IsNullOrWhiteSpace(intent.Brand))
                {
                    exactRanked = categoryFilterSet.Count > 0
                        ? scored.Where(x => x.CategoryMatched).ToList()
                        : scored;
                    if (exactRanked.Count > 0)
                        relaxedFilters.Add("brand");
                }
            }

            var exactEntities = ApplySort(exactRanked, intent.SortBy)
                .Select(x => x.Product)
                .Take(5)
                .ToList();

            var exactIds = exactEntities.Select(p => p.Id).ToHashSet();

            // SimilarProducts: prefer same category (or exact match categories), respect exclusions, prefer in-budget items
            var targetCategories = exactEntities.Count > 0
                ? exactEntities.Select(p => p.CategoryId).ToHashSet()
                : categoryFilterSet;

            var similarEntities = new List<Product>();
            if (targetCategories.Count > 0)
            {
                similarEntities = scored
                    .Where(x => targetCategories.Contains(x.Product.CategoryId) && !exactIds.Contains(x.Product.Id))
                    .OrderByDescending(x => x.Score)
                    .ThenByDescending(x => x.Product.AverageRating)
                    .Select(x => x.Product)
                    .Take(5)
                    .ToList();

                // If price filters left SimilarProducts empty, gently pull closest items in target categories
                if (similarEntities.Count == 0)
                {
                    var fallbackSimilar = await _db.Products
                        .AsNoTracking()
                        .Include(p => p.Category)
                        .Where(p => p.IsActive
                            && (p.ExpireDttm == null || p.ExpireDttm > now)
                            && targetCategories.Contains(p.CategoryId)
                            && !exactIds.Contains(p.Id))
                        .ToListAsync(ct);

                    if (excludeStems.Count > 0)
                    {
                        fallbackSimilar = fallbackSimilar
                            .Where(p => !ContainsAnyTerm(p, excludeStems))
                            .ToList();
                    }

                    similarEntities = fallbackSimilar
                        .OrderBy(p => intent.MaxPrice.HasValue ? Math.Abs(p.Price - intent.MaxPrice.Value) : 0m)
                        .ThenByDescending(p => p.AverageRating)
                        .Take(5)
                        .ToList();
                }
            }

            return new ChatSearchResponse
            {
                Reply = string.IsNullOrWhiteSpace(intent.Reply)
                    ? "Here are products matching your search:"
                    : intent.Reply,
                ExactMatches = exactEntities.Select(MapToDto).ToList(),
                SimilarProducts = similarEntities.Select(MapToDto).ToList(),
                RelaxedFilters = relaxedFilters,
                AppliedFilters = intent
            };
        }

        private async Task<SearchIntent> ExtractIntentAsync(
            string userMessage,
            List<CategoryInfo> categories,
            List<string> availableBrands,
            CancellationToken ct)
        {
            var categoryBlock = string.Join(
                "\n",
                categories.Select(c => $"- {c.Id}: {c.Name} ({c.Description ?? "no description"})"));

            var brandBlock = availableBrands.Count > 0
                ? string.Join(", ", availableBrands)
                : "none";

            var systemPrompt = $"""
                You are Velora's shopping search parser.
                Active catalog categories (use ONLY these numeric IDs in categoryIds):
                {categoryBlock}

                Known brands in catalog: [{brandBlock}]

                Rules:
                - reply: friendly 1-sentence response summarizing what you're searching for.
                - categoryIds: 0, 1, or more matching numeric category IDs. Leave [] if the query spans many categories or is unclear.
                - brand: exact brand name from the catalog list ONLY if the user named or clearly requested it; otherwise null.
                - keywords: short core product nouns/attributes from the user's request (singular form, no filler words like "show", "me", "cheap", "under", "for").
                - expandedKeywords: 0 to 4 concise catalog synonyms or related attributes (e.g., "bottle" -> ["flask", "insulated"], "winter coat" -> ["jacket", "parka", "thermal"], "fitness tracker" -> ["smartwatch", "gps"]).
                - excludeTerms: words the user explicitly wants excluded (e.g., "not leather" -> ["leather"]).
                - minPrice / maxPrice: numeric bounds in store currency if stated ("under 2000" -> maxPrice: 2000, "between 500 and 1500" -> minPrice: 500, maxPrice: 1500); otherwise null.
                - inStockOnly: true ONLY if the user asks for in-stock / available items.
                - sortBy: one of "relevance", "price_asc" ("cheap"/"cheapest"/"budget"/"low to high"), "price_desc" ("expensive"/"premium"/"high to low"), "rating" ("best"/"top rated"), "newest".

                Return strictly JSON matching the schema. Do not invent prices or brands.
                """;

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userMessage)
            };

            var structuredOptions = new ChatOptions
            {
                Temperature = 0f,
                MaxOutputTokens = 300,
                ResponseFormat = ChatResponseFormat.ForJsonSchema<SearchIntent>(
                    JsonOptions,
                    schemaName: "velora_search_intent",
                    schemaDescription: "Structured filters and keywords parsed from a shopper search query.")
            };

            try
            {
                var response = await _chat_client.GetResponseAsync(messages, structuredOptions, ct);
                var parsed = TryDeserializeIntent(response.Text);
                if (parsed != null)
                    return parsed;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Structured JSON mode failed for query '{Query}'. Retrying without json_schema.", userMessage);

                try
                {
                    var fallbackOptions = new ChatOptions
                    {
                        Temperature = 0f,
                        MaxOutputTokens = 300
                    };
                    var fallbackResponse = await _chat_client.GetResponseAsync(messages, fallbackOptions, ct);
                    var parsed = TryDeserializeIntent(fallbackResponse.Text);
                    if (parsed != null)
                        return parsed;
                }
                catch (Exception retryEx)
                {
                    _logger.LogError(retryEx, "AI search intent extraction failed for query '{Query}'.", userMessage);
                }
            }

            return new SearchIntent
            {
                Reply = "Here are products matching your search:",
                Keywords = ExtractFallbackKeywords(userMessage)
            };
        }

        private static SearchIntent? TryDeserializeIntent(string? rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText))
                return null;

            var raw = rawText.Trim();
            var start = raw.IndexOf('{');
            var end = raw.LastIndexOf('}');
            if (start < 0 || end <= start)
                return null;

            try
            {
                return JsonSerializer.Deserialize<SearchIntent>(raw[start..(end + 1)], JsonOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static SearchIntent SanitizeIntent(
            SearchIntent intent,
            HashSet<int> validCategoryIds,
            List<string> availableBrands)
        {
            decimal? minPrice = intent.MinPrice is >= 0 ? intent.MinPrice : null;
            decimal? maxPrice = intent.MaxPrice is > 0 ? intent.MaxPrice : null;

            if (minPrice.HasValue && maxPrice.HasValue && minPrice.Value > maxPrice.Value)
                (minPrice, maxPrice) = (maxPrice, minPrice);

            string? matchedBrand = null;
            if (!string.IsNullOrWhiteSpace(intent.Brand))
            {
                var trimmed = intent.Brand.Trim();
                matchedBrand = availableBrands.FirstOrDefault(
                    b => b.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            }

            var sortBy = SearchSortOptions.AllowedSorts.Contains(intent.SortBy?.Trim() ?? string.Empty)
                ? intent.SortBy!.Trim().ToLowerInvariant()
                : "relevance";

            return new SearchIntent
            {
                Reply = intent.Reply?.Trim() ?? string.Empty,
                CategoryIds = (intent.CategoryIds ?? [])
                    .Where(validCategoryIds.Contains)
                    .Distinct()
                    .ToList(),
                Brand = matchedBrand,
                Keywords = (intent.Keywords ?? [])
                    .Where(k => !string.IsNullOrWhiteSpace(k) && !StopWords.Contains(k.Trim()))
                    .Select(k => k.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                ExpandedKeywords = (intent.ExpandedKeywords ?? [])
                    .Where(k => !string.IsNullOrWhiteSpace(k) && !StopWords.Contains(k.Trim()))
                    .Select(k => k.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                ExcludeTerms = (intent.ExcludeTerms ?? [])
                    .Where(k => !string.IsNullOrWhiteSpace(k))
                    .Select(k => k.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                MinPrice = minPrice,
                MaxPrice = maxPrice,
                InStockOnly = intent.InStockOnly,
                SortBy = sortBy
            };
        }

        private static ScoredProduct ScoreProduct(
            Product p,
            List<string> primaryKeywords,
            List<string> expandedKeywords,
            HashSet<int> categoryFilterSet,
            string? brandFilter)
        {
            var titleTokens = TokenizeAndStem(p.Title);
            var brandTokens = TokenizeAndStem(p.Brand);
            var categoryTokens = TokenizeAndStem(p.Category?.Name);
            var descTokens = TokenizeAndStem(p.Description);

            var categoryMatched = categoryFilterSet.Count == 0 || categoryFilterSet.Contains(p.CategoryId);
            var brandMatched = string.IsNullOrWhiteSpace(brandFilter)
                || p.Brand.Equals(brandFilter, StringComparison.OrdinalIgnoreCase);

            var primaryHits = 0;
            var score = 0;

            foreach (var kw in primaryKeywords)
            {
                var stem = StemToken(kw);
                var kwScore = 0;

                if (MatchesTokenOrPrefix(titleTokens, stem)) kwScore = Math.Max(kwScore, 8);
                if (MatchesTokenOrPrefix(brandTokens, stem)) kwScore = Math.Max(kwScore, 6);
                if (MatchesTokenOrPrefix(categoryTokens, stem)) kwScore = Math.Max(kwScore, 4);
                if (MatchesTokenOrPrefix(descTokens, stem)) kwScore = Math.Max(kwScore, 2);

                if (kwScore > 0)
                {
                    primaryHits++;
                    score += kwScore;
                }
            }

            foreach (var exp in expandedKeywords)
            {
                var stem = StemToken(exp);
                if (MatchesTokenOrPrefix(titleTokens, stem)) score += 3;
                else if (MatchesTokenOrPrefix(brandTokens, stem)) score += 2;
                else if (MatchesTokenOrPrefix(categoryTokens, stem)) score += 2;
                else if (MatchesTokenOrPrefix(descTokens, stem)) score += 1;
            }

            if (categoryFilterSet.Count > 0 && categoryMatched) score += 2;
            if (!string.IsNullOrWhiteSpace(brandFilter) && brandMatched) score += 6;

            return new ScoredProduct(p, primaryHits, score, categoryMatched, brandMatched);
        }

        private static IEnumerable<ScoredProduct> ApplySort(List<ScoredProduct> items, string sortBy) =>
            sortBy switch
            {
                "price_asc" => items
                    .OrderBy(x => x.Product.Price)
                    .ThenByDescending(x => x.Score),
                "price_desc" => items
                    .OrderByDescending(x => x.Product.Price)
                    .ThenByDescending(x => x.Score),
                "rating" => items
                    .OrderByDescending(x => x.Product.AverageRating)
                    .ThenByDescending(x => x.Product.ReviewCount)
                    .ThenByDescending(x => x.Score),
                "newest" => items
                    .OrderByDescending(x => x.Product.CreatedAt)
                    .ThenByDescending(x => x.Score),
                _ => items
                    .OrderByDescending(x => x.PrimaryHits)
                    .ThenByDescending(x => x.Score)
                    .ThenByDescending(x => x.Product.AverageRating)
                    .ThenByDescending(x => x.Product.ReviewCount)
            };

        private static bool ContainsAnyTerm(Product p, HashSet<string> stems)
        {
            var combined = $"{p.Title} {p.Brand} {p.Description} {p.Category?.Name}";
            var productTokens = TokenizeAndStem(combined);
            return stems.Any(s => MatchesTokenOrPrefix(productTokens, s));
        }

        private static bool MatchesTokenOrPrefix(HashSet<string> tokens, string stem) =>
            tokens.Contains(stem) || (stem.Length >= 4 && tokens.Any(t => t.StartsWith(stem, StringComparison.Ordinal)));

        private static List<string> NormalizeKeywordList(List<string> raw) =>
            raw.SelectMany(k => Regex.Split(k.ToLowerInvariant(), @"[^a-z0-9]+"))
               .Where(t => t.Length >= 2 && !StopWords.Contains(t))
               .Distinct(StringComparer.Ordinal)
               .ToList();

        private static HashSet<string> TokenizeAndStem(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return [];

            return Regex.Split(text.ToLowerInvariant(), @"[^a-z0-9]+")
                .Where(t => t.Length >= 2)
                .Select(StemToken)
                .ToHashSet(StringComparer.Ordinal);
        }

        private static string StemToken(string token)
        {
            var t = token.ToLowerInvariant();
            if (t.Length > 4 && t.EndsWith("ies", StringComparison.Ordinal))
                return t[..^3] + "y";
            if (t.Length > 4 && (t.EndsWith("ches", StringComparison.Ordinal) ||
                                 t.EndsWith("shes", StringComparison.Ordinal) ||
                                 t.EndsWith("xes", StringComparison.Ordinal) ||
                                 t.EndsWith("zes", StringComparison.Ordinal)))
                return t[..^2];
            if (t.Length > 3 && t.EndsWith('s') && !t.EndsWith("ss", StringComparison.Ordinal))
                return t[..^1];
            return t;
        }

        private static List<string> ExtractFallbackKeywords(string userMessage) =>
            Regex.Split(userMessage.ToLowerInvariant(), @"[^a-z0-9]+")
                .Where(t => t.Length >= 2 && !StopWords.Contains(t) && !decimal.TryParse(t, out _))
                .Distinct(StringComparer.Ordinal)
                .Take(8)
                .ToList();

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