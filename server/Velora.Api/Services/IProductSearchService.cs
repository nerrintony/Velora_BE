namespace Velora.Api.Services
{
    public record SearchFilterOverrides(
        decimal? MaxPrice = null,
        decimal? MinPrice = null,
        string? SortBy = null,
        List<int>? CategoryIds = null,
        string? Brand = null,
        bool? InStockOnly = null,
        List<string>? ExcludeTerms = null);

    public static class SearchSortOptions
    {
        public static readonly IReadOnlySet<string> AllowedSorts =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "relevance", "price_asc", "price_desc", "rating", "newest"
            };
    }

    public interface IProductSearchService
    {
        Task<ChatSearchResponse> SearchAsync(
            string userMessage,
            SearchFilterOverrides? overrides = null,
            CancellationToken ct = default);
    }
}