namespace Velora.Api.Models
{
    public class SearchRequest
    {
        public string Message { get; set; } = string.Empty;
        public decimal? MaxPrice { get; set; }
        public decimal? MinPrice { get; set; }
    }
}