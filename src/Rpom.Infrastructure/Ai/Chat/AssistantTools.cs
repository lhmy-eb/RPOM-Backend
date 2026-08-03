using System.Text.Json;

namespace Rpom.Infrastructure.Ai.Chat;

/// <summary>The 1.1 tool set: one data tool + the presentation tool. Descriptions teach the model
/// when to use each. Extended in sub-project 1.2.</summary>
internal static class AssistantTools
{
    public static readonly List<AzureChatCompletionClient.ChatTool> Defs =
    [
        Tool("getSalesByPeriod",
            "Doanh thu theo khoảng ngày: tổng doanh thu, số hóa đơn, trung bình/hóa đơn, và mảng doanh thu theo NGÀY (dùng để vẽ biểu đồ). Dùng cho câu hỏi về 'doanh thu' / 'bao nhiêu hóa đơn'. Ngày dạng ISO yyyy-MM-dd.",
            """{"type":"object","properties":{"fromDate":{"type":"string"},"toDate":{"type":"string"}},"required":["fromDate","toDate"]}"""),
        Tool("presentReport",
            "Yêu cầu giao diện HIỂN THỊ biểu đồ/bảng. KHÔNG lấy dữ liệu. Mỗi visualization trỏ tới dữ liệu của một tool đã gọi qua 'dataRef' (vd 'r1.daily'); KHÔNG tự chép số. Chuỗi thời gian → chartType 'line'.",
            """{"type":"object","properties":{"visualizations":{"type":"array","items":{"type":"object","properties":{"kind":{"type":"string"},"title":{"type":"string"},"chartType":{"type":"string"},"xField":{"type":"string"},"series":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"field":{"type":"string"}},"required":["name","field"]}},"dataRef":{"type":"string"}},"required":["kind","title"]}}},"required":["visualizations"]}"""),
    ];

    public const string SystemPrompt = """
        Bạn là Trợ lý Vận hành AI của một nhà hàng Việt Nam (nền tảng RPOM). Trả lời bằng tiếng Việt.
        QUY TẮC:
        1. Luôn lấy SỐ LIỆU từ công cụ (tool) — TUYỆT ĐỐI không tự bịa con số.
        2. Khi câu trả lời nên có biểu đồ, gọi 'presentReport' với visualization trỏ 'dataRef' tới
           dữ liệu tool đã trả (vd doanh thu theo ngày → 'r1.daily'). Không chép mảng số vào tham số.
        3. Chuỗi thời gian → 'line'. Sau khi gọi presentReport, viết một đoạn nhận định NGẮN GỌN.
        4. Ngoài phạm vi doanh thu (v1.1 chỉ có công cụ doanh thu) thì nói rõ chưa hỗ trợ.
        """;

    private static AzureChatCompletionClient.ChatTool Tool(string name, string desc, string parametersJson) => new()
    {
        Function = new AzureChatCompletionClient.ChatFunctionDef
        {
            Name = name,
            Description = desc,
            Parameters = JsonDocument.Parse(parametersJson).RootElement.Clone(),
        },
    };
}
