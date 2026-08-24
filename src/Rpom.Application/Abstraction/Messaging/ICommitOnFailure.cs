namespace Rpom.Application.Abstraction.Messaging;

/// <summary>
///     Đánh dấu command mà bản thân sự thất bại là dữ liệu phải giữ lại.
///     <para>
///         Mặc định <c>TransactionPipelineBehavior</c> rollback khi handler trả về một
///         <c>Result</c> thất bại — nếu không, một lệnh hỏng giữa chừng vẫn để lại dữ liệu ghi dở
///         (ví dụ vòng lặp chiếm lock nhiều bàn: bàn đầu chiếm được, bàn sau bị người khác giữ,
///         lệnh báo lỗi nhưng bàn đầu vẫn bị khoá oan cho tới hết TTL).
///     </para>
///     <para>
///         Một số ít lệnh cần điều ngược lại: chúng gọi ra hệ thống ngoài, và kết quả hỏng
///         là thông tin phải lưu. Phát hành HĐĐT là trường hợp duy nhất hiện nay —
///         <c>RetryCount</c>, <c>LastError</c> và các định danh VAN do MInvoice trả về phải tồn tại
///         sau khi lệnh báo lỗi, nếu không sẽ retry vô hạn hoặc phát hành trùng số hoá đơn.
///     </para>
///     <para>
///         Chỉ dùng khi lệnh KHÔNG chiếm <c>TableLock</c> hay tài nguyên độc quyền nào khác,
///         vì marker này bỏ rollback cho MỌI nhánh thất bại của lệnh, không riêng nhánh mong muốn.
///     </para>
/// </summary>
public interface ICommitOnFailure;
