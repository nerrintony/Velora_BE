using Microsoft.AspNetCore.Mvc;
using Velora.Api.Extensions;
using Velora.Api.Services;

namespace Velora.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ChatController : ControllerBase
    {
        private readonly ProductSearchServices _search_service;

        public ChatController(ProductSearchServices searchServices)
        {
            _search_service = searchServices;
        }

        public record ChatSearchRequest(string Message);

        [HttpPost("search")]
        public async Task<IActionResult> Search([FromBody] ChatSearchRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Message))
                return BadRequest(new { message = "Message cannot be empty" });

            int? user_id = User.GetUserId();
            var result = await _search_service.SearchAsync(request.Message);
            return Ok(result);
        }
    }
}
