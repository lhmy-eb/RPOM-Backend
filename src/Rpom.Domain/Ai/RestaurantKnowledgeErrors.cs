using Rpom.Domain.Common;

namespace Rpom.Domain.Ai;

public static class RestaurantKnowledgeErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "RestaurantKnowledge.NotFound",
        "Không tìm thấy bài viết kiến thức vận hành.");
}
