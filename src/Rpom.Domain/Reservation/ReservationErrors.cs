using Rpom.Domain.Common;

namespace Rpom.Domain.Reservation;

public static class ReservationErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "Reservation.NotFound", "Đặt bàn không tồn tại.");

    public static readonly Error NotBooked = Error.Conflict(
        "Reservation.NotBooked", "Đặt bàn không ở trạng thái BOOKED.");

    public static readonly Error NoTables = Error.BadRequest(
        "Reservation.NoTables", "Phải chọn ít nhất một bàn.");

    public static readonly Error TablesCrossCounter = Error.Conflict(
        "Reservation.TablesCrossCounter", "Mọi bàn trong một đặt bàn phải thuộc cùng một quầy.");

    public static readonly Error TablesCrossArea = Error.Conflict(
        "Reservation.TablesCrossArea", "Mọi bàn trong một đặt bàn phải thuộc cùng một khu.");

    public static readonly Error TableOverlap = Error.Conflict(
        "Reservation.TableOverlap", "Bàn đã có đặt bàn khác trùng khung giờ giữ bàn.");

    public static readonly Error WindowExpired = Error.Conflict(
        "Reservation.WindowExpired", "Đã quá khung giờ giữ bàn — xử lý như khách vãng lai.");

    public static readonly Error SeatTablesCrossCounter = Error.Conflict(
        "Reservation.SeatTablesCrossCounter", "Bàn được chọn không thuộc quầy của đặt bàn.");

    public static readonly Error SeatTablesCrossArea = Error.Conflict(
        "Reservation.SeatTablesCrossArea", "Mọi bàn được chọn khi check-in phải thuộc cùng một khu.");

    public static readonly Error PrimaryTableInvalid = Error.BadRequest(
        "Reservation.PrimaryTableInvalid", "Bàn chính phải là một trong các bàn được chọn khi check-in.");

    public static readonly Error SeatTableOccupied = Error.Conflict(
        "Reservation.SeatTableOccupied", "Một hoặc nhiều bàn được chọn đang có phiếu mở.");

    public static readonly Error TableHeld = Error.Conflict(
        "Reservation.TableHeld", "Bàn đang được giữ cho một đặt bàn khác.");

    public static readonly Error TooSoon = Error.Conflict(
        "Reservation.TooSoon", "Giờ đặt quá gần hiện tại — chưa đủ thời gian đặt trước tối thiểu.");

    public static readonly Error NotPending = Error.Conflict(
        "Reservation.NotPending", "Chỉ có thể sửa đặt bàn khi còn ở giai đoạn PENDING (chưa vào cửa sổ giữ bàn).");

    public static readonly Error ConcurrencyConflict = Error.Conflict(
        "Reservation.ConcurrencyConflict", "Đặt bàn đã bị thay đổi bởi người khác, vui lòng tải lại.");
}
