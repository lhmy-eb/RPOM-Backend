using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Ai.SalesOperations.GetCartOperations;
using Rpom.Application.Ai.SalesOperations.GetOrderItemOperations;
using Rpom.Application.Ai.SalesOperations.GetPaymentOperations;
using Rpom.Application.Ai.SalesOperations.GetTicketOperations;
using Rpom.Application.Reports;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

public sealed class SalesOperationsQueryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    // 08:00 sáng 20/08 giờ Việt Nam. Mốc neo phải nằm ĐẦU ngày VN chứ không phải đầu ngày UTC:
    // cửa sổ báo cáo giờ là ngày VN (20/08 00:00–24:00 VN = 19/08 17:00 → 20/08 17:00 UTC), nên một
    // mốc đặt ở 12:00 UTC (= 19:00 tối VN) chỉ còn 5 tiếng dư trước khi các fixture `_day.AddHours(n)`
    // tràn sang ngày hôm sau.
    private readonly DateTime _day = new(2026, 8, 20, 1, 0, 0, DateTimeKind.Utc);
    private ApplicationDbContext _ctx = null!;
    private Counter _counter = null!;
    private Area _area = null!;
    private Table _table = null!;
    private Shift _shift = null!;
    private CashDrawerSession _drawer = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(), x => x.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention().Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        await SeedReferenceDataAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Ticket_UsesTerminalTimestampBeforeOpenedTimestamp_AndLimitsOnlyDetailRows()
    {
        await SeedTicketAsync("TK-OPEN", TicketStatus.Open, openedAt: _day.AddHours(-1));
        await SeedTicketAsync("TK-CLOSED", TicketStatus.Closed, openedAt: _day.AddHours(-4), closedAt: _day.AddHours(2));
        await SeedTicketAsync("TK-CANCELLED", TicketStatus.Cancelled, openedAt: _day.AddHours(-3), cancelledAt: _day.AddHours(1));

        var result = await new GetTicketOperations.Handler(_ctx).Handle(
            new GetTicketOperations.Query(Filter(), Limit: 2), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var response = result.Value;
        response.Summary.DateBasis.Should().Be("closedAt|cancelledAt|openedAt");
        response.Summary.TotalTickets.Should().Be(3);
        response.Summary.OpenTickets.Should().Be(1);
        response.Summary.ClosedTickets.Should().Be(1);
        response.Summary.CancelledTickets.Should().Be(1);
        response.Rows.Select(x => x.TicketCode).Should().Equal("TK-CLOSED", "TK-CANCELLED");
        response.Rows.Select(x => x.EventAt).Should().Equal(_day.AddHours(2), _day.AddHours(1));
        response.Breakdowns.ByStatus.Select(x => new { x.Status, x.TicketCount }).Should().Equal(
            new { Status = TicketStatus.Cancelled, TicketCount = 1 },
            new { Status = TicketStatus.Closed, TicketCount = 1 },
            new { Status = TicketStatus.Open, TicketCount = 1 });
        response.Breakdowns.ByDay.Should().ContainSingle(x => x.TicketCount == 3);
        response.TotalCount.Should().Be(3);
        response.ReturnedCount.Should().Be(2);
        response.IsTruncated.Should().BeTrue();
    }

    [Theory]
    [InlineData("UNKNOWN", 25)]
    [InlineData(null, 0)]
    [InlineData(null, 201)]
    public async Task Ticket_ReturnsStableValidationFailure_ForInvalidStatusOrLimit(string? status, int limit)
    {
        var result = await new GetTicketOperations.Handler(_ctx).Handle(
            new GetTicketOperations.Query(Filter(), Status: status, Limit: limit), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SalesOperations.InvalidArguments");
        result.Error.Type.Should().Be(Rpom.Domain.Common.ErrorType.Validation);
    }

    [Fact]
    public void Ticket_Row_CannotExposeBuyerOrSecretFields()
    {
        string[] forbidden = ["Buyer", "Tax", "Cccd", "Phone", "Email", "Password", "Secret", "ApiKey", "GuestQrToken"];

        typeof(GetTicketOperations.Row).GetProperties().Select(x => x.Name)
            .Should().NotContain(name => forbidden.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Cart_UsesUpdatedAtAndFullSetAggregatesBeforeLimitingDetailRows()
    {
        CartSeed seed = await SeedCartOperationsAsync();

        var result = await new GetCartOperations.Handler(_ctx).Handle(
            new GetCartOperations.Query(Filter(), Limit: 1), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var response = result.Value;
        response.Summary.DateBasis.Should().Be("cartItem.updatedAt");
        response.Summary.TotalLines.Should().Be(3);
        response.Summary.TotalQuantity.Should().Be(6m);
        response.Summary.LineSubtotal.Should().Be(91m);
        response.Summary.LineTotal.Should().Be(99m);
        response.Breakdowns.ByItem.Sum(x => x.Quantity).Should().Be(6m);
        response.Breakdowns.ByStaff.Sum(x => x.Quantity).Should().Be(6m);
        response.Rows.Should().ContainSingle();
        response.Rows[0].CartItemId.Should().Be(seed.LatestCartItemId);
        response.Rows[0].ModifierComponentSummary.Should().Be("MAIN_COMPONENT: Rice x1; MODIFIER: Egg x2 (+3)");
        response.Rows[0].LineSubtotal.Should().Be(44m);
        response.Rows[0].LineTotal.Should().Be(48m);
        response.ReturnedCount.Should().Be(1);
        response.TotalCount.Should().Be(3);
        response.IsTruncated.Should().BeTrue();
    }

    [Fact]
    public async Task Cart_AppliesLiveTicketAndDraftOrderFilters_AndRejectsInvalidLimit()
    {
        CartSeed seed = await SeedCartOperationsAsync();

        var counterResult = await new GetCartOperations.Handler(_ctx).Handle(
            new GetCartOperations.Query(Filter(counterId: seed.SecondCounterId), Limit: 25), CancellationToken.None);
        var areaResult = await new GetCartOperations.Handler(_ctx).Handle(
            new GetCartOperations.Query(Filter(areaId: seed.SecondAreaId), Limit: 25), CancellationToken.None);
        var staffResult = await new GetCartOperations.Handler(_ctx).Handle(
            new GetCartOperations.Query(Filter(), StaffAccountId: seed.SecondStaffId, Limit: 25), CancellationToken.None);
        var ticketResult = await new GetCartOperations.Handler(_ctx).Handle(
            new GetCartOperations.Query(Filter(), TicketId: seed.FirstTicketId, ItemId: seed.FirstItemId, DraftOrderNumber: 1, Limit: 25), CancellationToken.None);
        var invalidLimit = await new GetCartOperations.Handler(_ctx).Handle(
            new GetCartOperations.Query(Filter(), Limit: 201), CancellationToken.None);

        counterResult.IsSuccess.Should().BeTrue();
        counterResult.Value.Summary.TotalLines.Should().Be(1);
        areaResult.IsSuccess.Should().BeTrue();
        areaResult.Value.Summary.TotalLines.Should().Be(1);
        staffResult.IsSuccess.Should().BeTrue();
        staffResult.Value.Summary.TotalLines.Should().Be(1);
        ticketResult.IsSuccess.Should().BeTrue();
        ticketResult.Value.Summary.TotalLines.Should().Be(2);
        invalidLimit.IsFailure.Should().BeTrue();
        invalidLimit.Error.Code.Should().Be("SalesOperations.InvalidArguments");
        invalidLimit.Error.Type.Should().Be(Rpom.Domain.Common.ErrorType.Validation);
    }

    [Fact]
    public async Task Cart_CollapsesHighCardinalityItemAndStaffBreakdownsIntoOther()
    {
        CartSeed seed = await SeedCartOperationsAsync();
        await SeedHighCardinalityCartLinesAsync(seed.FirstTicketId);

        var result = await new GetCartOperations.Handler(_ctx).Handle(
            new GetCartOperations.Query(Filter(), Limit: 200), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Breakdowns.ByItem.Should().HaveCount(21);
        result.Value.Breakdowns.ByItem[^1].ItemCode.Should().Be("OTHER");
        result.Value.Breakdowns.ByItem.Take(2).Select(x => x.ItemCode).Should().Equal("COMBO", "DRINK");
        result.Value.Breakdowns.ByItem.Sum(x => x.LineCount).Should().Be(result.Value.Summary.TotalLines);
        result.Value.Breakdowns.ByItem.Sum(x => x.Quantity).Should().Be(result.Value.Summary.TotalQuantity);
        result.Value.Breakdowns.ByItem.Sum(x => x.LineTotal).Should().Be(result.Value.Summary.LineTotal);
        result.Value.Breakdowns.ByStaff.Should().HaveCount(21);
        result.Value.Breakdowns.ByStaff[^1].StaffName.Should().Be("Other");
        result.Value.Breakdowns.ByStaff.Take(2).Select(x => x.StaffAccountId).Should().Equal(1, 2);
        result.Value.Breakdowns.ByStaff.Sum(x => x.LineCount).Should().Be(result.Value.Summary.TotalLines);
        result.Value.Breakdowns.ByStaff.Sum(x => x.Quantity).Should().Be(result.Value.Summary.TotalQuantity);
        result.Value.Breakdowns.ByStaff.Sum(x => x.LineTotal).Should().Be(result.Value.Summary.LineTotal);
    }

    [Fact]
    public async Task Cart_OrdersEqualQuantitySnapshotBucketsByFullSnapshotKeyAtCapBoundary()
    {
        await SeedCartOperationsAsync();
        long ticketId = await SeedSnapshotTieCartLinesAsync();

        var result = await new GetCartOperations.Handler(_ctx).Handle(
            new GetCartOperations.Query(Filter(), TicketId: ticketId, Limit: 200), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Breakdowns.ByItem.Should().HaveCount(21);
        result.Value.Breakdowns.ByItem[19].ItemCode.Should().Be("AAA");
        result.Value.Breakdowns.ByItem.Take(20).Should().NotContain(x => x.ItemCode == "ZZZ");
        result.Value.Breakdowns.ByItem[^1].ItemCode.Should().Be("OTHER");
    }

    [Fact]
    public async Task OrderItem_SeparatesRushStickyLateAndCompletionVarianceAcrossTheFullLifecycle()
    {
        OrderItemSeed seed = await SeedOrderItemOperationsAsync();

        var result = await new GetOrderItemOperations.Handler(_ctx).Handle(
            new GetOrderItemOperations.Query(Filter(), Limit: 3), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var response = result.Value;
        response.Summary.DateBasis.Should().Be("orderItem.sentAt");
        response.Summary.TotalLines.Should().Be(6);
        response.Summary.TotalQuantity.Should().Be(4m);
        response.Summary.RushedCount.Should().Be(1);
        response.Summary.EverMarkedLateCount.Should().Be(1);
        response.Summary.CompletedLateCount.Should().Be(0);
        response.Breakdowns.ByStatus.Select(x => x.Status).Should().Equal(
            OrderItemStatus.Pending,
            OrderItemStatus.Processing,
            OrderItemStatus.Ready,
            OrderItemStatus.Done,
            OrderItemStatus.Cancelled);
        response.Breakdowns.ByItem.Sum(x => x.Quantity).Should().Be(4m);
        response.Breakdowns.ByOrderingStaff.Sum(x => x.Quantity).Should().Be(4m);
        response.Breakdowns.ByKitchenStation.Sum(x => x.Quantity).Should().Be(4m);
        response.Rows.Should().HaveCount(3);
        response.TotalCount.Should().Be(6);
        response.IsTruncated.Should().BeTrue();

        var complete = await new GetOrderItemOperations.Handler(_ctx).Handle(
            new GetOrderItemOperations.Query(Filter(), Limit: 25), CancellationToken.None);
        complete.IsSuccess.Should().BeTrue();
        complete.Value.Rows.Single(x => x.IsLate).LateMinutes.Should().BeNegative();
        complete.Value.Rows.Single(x => x.Status == OrderItemStatus.Cancelled).LateMinutes.Should().BeNull();
        complete.Value.Rows.Single(x => x.Quantity < 0).OriginalOrderItemId.Should().Be(seed.DoneOrderItemId);
        complete.Value.Rows.Single(x => x.Status == OrderItemStatus.Cancelled).CancellationReasonCode.Should().Be("OUT_OF_STOCK");
        complete.Value.Rows.Single(x => x.Status == OrderItemStatus.Done && x.Quantity > 0).OrderItemDetailSummary
            .Should().Be("MAIN_COMPONENT: Rice x1; MODIFIER: Egg x2 (+3)");
        complete.Value.Rows.Select(x => x.OrderingStaffAccountId).Should().OnlyContain(x => x == seed.OrderingStaffId);
    }

    [Fact]
    public async Task OrderItem_AppliesOperationalFiltersAndReturnsStableValidationFailures()
    {
        OrderItemSeed seed = await SeedOrderItemOperationsAsync();
        var handler = new GetOrderItemOperations.Handler(_ctx);

        var filtered = await handler.Handle(new GetOrderItemOperations.Query(
            Filter(counterId: _counter.Id, areaId: _area.Id),
            TicketId: seed.TicketId,
            ItemId: seed.ItemId,
            StaffAccountId: seed.OrderingStaffId,
            KitchenStationId: seed.KitchenStationId,
            TicketStatus: TicketStatus.Open,
            OrderItemStatus: OrderItemStatus.Done,
            Limit: 25), CancellationToken.None);
        var invalidStatus = await handler.Handle(new GetOrderItemOperations.Query(
            Filter(), TicketStatus: "UNKNOWN", Limit: 25), CancellationToken.None);
        var invalidItemStatus = await handler.Handle(new GetOrderItemOperations.Query(
            Filter(), OrderItemStatus: "UNKNOWN", Limit: 25), CancellationToken.None);
        var invalidLimit = await handler.Handle(new GetOrderItemOperations.Query(Filter(), Limit: 201), CancellationToken.None);

        filtered.IsSuccess.Should().BeTrue();
        filtered.Value.Rows.Should().ContainSingle(x => x.OrderItemId == seed.DoneOrderItemId);
        invalidStatus.IsFailure.Should().BeTrue();
        invalidItemStatus.IsFailure.Should().BeTrue();
        invalidLimit.IsFailure.Should().BeTrue();
        new[] { invalidStatus, invalidItemStatus, invalidLimit }.Should().OnlyContain(result =>
            result.Error.Code == "SalesOperations.InvalidArguments" &&
            result.Error.Type == Rpom.Domain.Common.ErrorType.Validation);
    }

    [Fact]
    public async Task OrderItem_CollapsesHighCardinalityBreakdownsWithoutLosingSignedTotalsOrCounts()
    {
        OrderItemSeed seed = await SeedOrderItemOperationsAsync();
        await SeedHighCardinalityOrderItemLinesAsync(seed.TicketId);

        var result = await new GetOrderItemOperations.Handler(_ctx).Handle(
            new GetOrderItemOperations.Query(Filter(), Limit: 200), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Breakdowns.ByItem.Should().HaveCount(21);
        result.Value.Breakdowns.ByItem[1].ItemCode.Should().Be("AAA");
        result.Value.Breakdowns.ByItem[2].ItemCode.Should().Be("ZZZ");
        result.Value.Breakdowns.ByItem[19].ItemCode.Should().Be("ORDER-ITEM-17");
        result.Value.Breakdowns.ByItem.Take(20).Should().NotContain(x => x.ItemCode == "ORDER-ITEM-18");
        result.Value.Breakdowns.ByItem[^1].ItemCode.Should().Be("OTHER");
        result.Value.Breakdowns.ByItem.Sum(x => x.LineCount).Should().Be(result.Value.Summary.TotalLines);
        result.Value.Breakdowns.ByItem.Sum(x => x.Quantity).Should().Be(result.Value.Summary.TotalQuantity);
        result.Value.Breakdowns.ByOrderingStaff.Should().HaveCount(21);
        result.Value.Breakdowns.ByOrderingStaff[^1].StaffName.Should().Be("Other");
        result.Value.Breakdowns.ByOrderingStaff.Sum(x => x.LineCount).Should().Be(result.Value.Summary.TotalLines);
        result.Value.Breakdowns.ByOrderingStaff.Sum(x => x.Quantity).Should().Be(result.Value.Summary.TotalQuantity);
        result.Value.Breakdowns.ByKitchenStation.Should().HaveCount(21);
        result.Value.Breakdowns.ByKitchenStation[^1].KitchenStationCode.Should().Be("OTHER");
        result.Value.Breakdowns.ByKitchenStation.Sum(x => x.LineCount).Should().Be(result.Value.Summary.TotalLines);
        result.Value.Breakdowns.ByKitchenStation.Sum(x => x.Quantity).Should().Be(result.Value.Summary.TotalQuantity);
    }

    [Fact]
    public async Task OrderItem_CountsCompletedLateOnlyForDoneRowsAndIncludesExactSentAtBoundaries()
    {
        OrderItemSeed seed = await SeedOrderItemOperationsAsync();
        LateMetricSeed metrics = await SeedOrderItemLateMetricAndBoundaryLinesAsync(seed);

        var result = await new GetOrderItemOperations.Handler(_ctx).Handle(
            new GetOrderItemOperations.Query(Filter(), Limit: 25), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Summary.CompletedLateCount.Should().Be(1);
        result.Value.Rows.Single(x => x.OrderItemId == metrics.DoneLateOrderItemId).LateMinutes.Should().Be(3);
        result.Value.Rows.Single(x => x.OrderItemId == metrics.NonDonePositiveLateOrderItemId).Status.Should().Be(OrderItemStatus.Processing);
        result.Value.Rows.Select(x => x.OrderItemId).Should().Contain(new[] { metrics.FromBoundaryOrderItemId, metrics.ToBoundaryOrderItemId });
    }

    [Fact]
    public async Task Payment_ReportsLifecycleSettlementAndExpiredQrAttemptsBeforeLimitingRows()
    {
        PaymentSeed seed = await SeedPaymentOperationsAsync();

        var result = await new GetPaymentOperations.Handler(_ctx).Handle(
            new GetPaymentOperations.Query(Filter(), Limit: 2), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var response = result.Value;
        response.Summary.DateBasis.Should().Be("processedAt|createdAt");
        response.Summary.SuccessAmount.Should().Be(250_000m);
        response.Summary.PendingAmount.Should().Be(80_000m);
        response.Summary.CancelledAmount.Should().Be(30_000m);
        response.Summary.DeletedAmount.Should().Be(20_000m);
        response.Summary.OutstandingAmount.Should().Be(70_000m);
        response.Breakdowns.ByStatus.Select(x => x.Status).Should().Equal(
            TicketPaymentStatus.Pending,
            TicketPaymentStatus.Success,
            TicketPaymentStatus.Cancelled,
            TicketPaymentStatus.Deleted);
        response.Breakdowns.ByMethod.Sum(x => x.Amount).Should().Be(380_000m);
        response.Rows.Should().HaveCount(2);
        response.TotalCount.Should().Be(5);
        response.ReturnedCount.Should().Be(2);
        response.IsTruncated.Should().BeTrue();

        var complete = await new GetPaymentOperations.Handler(_ctx).Handle(
            new GetPaymentOperations.Query(Filter(), Limit: 25), CancellationToken.None);
        complete.IsSuccess.Should().BeTrue();
        var expired = complete.Value.Rows.Single(x => x.Status == TicketPaymentStatus.Pending);
        expired.IsExpired.Should().BeTrue();
        expired.ProcessingStaffAccountId.Should().Be(seed.ProcessingStaffId);
        expired.ProcessingStaffName.Should().Be("Payment staff");
        var child = complete.Value.Rows.Single(x => x.ParentPaymentDetailId == seed.ParentPaymentDetailId);
        child.TransactionReference.Should().Be("TXN-CHILD");
        child.TicketOutstandingAmount.Should().Be(70_000m);
        child.TicketPaidAmount.Should().Be(250_000m);
        child.TicketRefundAmount.Should().Be(0m);
        child.TicketChangeAmount.Should().Be(0m);
        complete.Value.Breakdowns.ByDay.Should().ContainSingle(x => x.PaymentCount == 5 && x.Amount == 380_000m);
    }

    [Fact]
    public async Task Payment_AppliesLiveFiltersAndReturnsStableValidationFailures()
    {
        PaymentSeed seed = await SeedPaymentOperationsAsync();
        var handler = new GetPaymentOperations.Handler(_ctx);

        var filtered = await handler.Handle(new GetPaymentOperations.Query(
            Filter(counterId: _counter.Id, areaId: _area.Id),
            TicketId: seed.TicketId,
            ProcessingStaffAccountId: seed.ProcessingStaffId,
            PaymentMethodId: seed.QrPaymentMethodId,
            Status: TicketPaymentStatus.Pending,
            PendingExpiration: "EXPIRED",
            Limit: 25), CancellationToken.None);
        var activePending = await handler.Handle(new GetPaymentOperations.Query(
            Filter(), PendingExpiration: "ACTIVE", Limit: 25), CancellationToken.None);
        var wrongCounter = await handler.Handle(new GetPaymentOperations.Query(
            Filter(counterId: seed.OtherCounterId), Limit: 25), CancellationToken.None);
        var invalidStatus = await handler.Handle(new GetPaymentOperations.Query(Filter(), Status: "UNKNOWN", Limit: 25), CancellationToken.None);
        var invalidPendingExpiration = await handler.Handle(new GetPaymentOperations.Query(Filter(), PendingExpiration: "LATER", Limit: 25), CancellationToken.None);
        var zeroCounter = await handler.Handle(new GetPaymentOperations.Query(Filter(counterId: 0), Limit: 25), CancellationToken.None);
        var negativeArea = await handler.Handle(new GetPaymentOperations.Query(Filter(areaId: -1), Limit: 25), CancellationToken.None);
        var zeroLimit = await handler.Handle(new GetPaymentOperations.Query(Filter(), Limit: 0), CancellationToken.None);
        var invalidLimit = await handler.Handle(new GetPaymentOperations.Query(Filter(), Limit: 201), CancellationToken.None);
        var reversedDates = await handler.Handle(new GetPaymentOperations.Query(
            new ReportFilter(_day.AddDays(1), _day, null, null, null, null), Limit: 25), CancellationToken.None);

        filtered.IsSuccess.Should().BeTrue();
        filtered.Value.Rows.Should().ContainSingle(x => x.Status == TicketPaymentStatus.Pending && x.IsExpired);
        activePending.IsSuccess.Should().BeTrue();
        activePending.Value.Rows.Should().BeEmpty();
        wrongCounter.IsSuccess.Should().BeTrue();
        wrongCounter.Value.Rows.Should().BeEmpty();
        new[] { invalidStatus, invalidPendingExpiration, zeroCounter, negativeArea, zeroLimit, invalidLimit, reversedDates }.Should().OnlyContain(result =>
            result.IsFailure &&
            result.Error.Code == "SalesOperations.InvalidArguments" &&
            result.Error.Type == Rpom.Domain.Common.ErrorType.Validation);
    }

    [Fact]
    public async Task Payment_UsesProcessedAtBeforeCreatedAtAndIncludesBothCalendarDateBoundaries()
    {
        PaymentSeed seed = await SeedPaymentOperationsAsync();
        // Ranh giới ngày báo cáo là ranh giới ngày VIỆT NAM, không phải 00:00 UTC. Bộ lọc nhận ngày
        // trần theo hợp đồng API (yyyy-MM-dd), còn fixture phải neo vào mốc UTC tương ứng.
        DateOnly reportDate = DateOnly.FromDateTime(_day.AddDays(2));
        DateTime filterDate = reportDate.ToDateTime(TimeOnly.MinValue);
        DateTime reportDay = VietnamTime.StartOfDayUtc(reportDate);
        DateTime endOfReportDay = VietnamTime.StartOfDayUtc(reportDate.AddDays(1)).AddTicks(-1);

        _ctx.TicketPaymentDetails.AddRange(
            new TicketPaymentDetail
            {
                TicketId = seed.TicketId,
                PaymentMethodId = seed.QrPaymentMethodId,
                Amount = 10m,
                Status = TicketPaymentStatus.Success,
                ProcessedByStaffId = seed.ProcessingStaffId,
                CreatedAt = reportDay.AddDays(-1),
                ProcessedAt = reportDay,
                TransactionRef = "PAYMENT-LOWER-BOUNDARY",
                UpdatedAt = reportDay,
            },
            new TicketPaymentDetail
            {
                TicketId = seed.TicketId,
                PaymentMethodId = seed.QrPaymentMethodId,
                Amount = 20m,
                Status = TicketPaymentStatus.Success,
                ProcessedByStaffId = seed.ProcessingStaffId,
                CreatedAt = reportDay.AddDays(1),
                ProcessedAt = endOfReportDay,
                TransactionRef = "PAYMENT-UPPER-BOUNDARY",
                UpdatedAt = reportDay,
            },
            new TicketPaymentDetail
            {
                TicketId = seed.TicketId,
                PaymentMethodId = seed.QrPaymentMethodId,
                Amount = 30m,
                Status = TicketPaymentStatus.Pending,
                ProcessedByStaffId = seed.ProcessingStaffId,
                CreatedAt = reportDay.AddHours(6),
                ProcessedAt = null,
                TransactionRef = "PAYMENT-CREATED-FALLBACK",
                UpdatedAt = reportDay,
            },
            new TicketPaymentDetail
            {
                TicketId = seed.TicketId,
                PaymentMethodId = seed.QrPaymentMethodId,
                Amount = 40m,
                Status = TicketPaymentStatus.Success,
                ProcessedByStaffId = seed.ProcessingStaffId,
                CreatedAt = reportDay.AddHours(8),
                ProcessedAt = reportDay.AddDays(1),
                TransactionRef = "PAYMENT-PROCESSED-OUTSIDE",
                UpdatedAt = reportDay,
            });
        await _ctx.SaveChangesAsync();

        var result = await new GetPaymentOperations.Handler(_ctx).Handle(
            new GetPaymentOperations.Query(new ReportFilter(filterDate, filterDate, null, null, null, null), Limit: 25), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Rows.Select(row => row.TransactionReference).Should().Equal(
            "PAYMENT-UPPER-BOUNDARY",
            "PAYMENT-CREATED-FALLBACK",
            "PAYMENT-LOWER-BOUNDARY");
        result.Value.Rows.Single(row => row.TransactionReference == "PAYMENT-LOWER-BOUNDARY").EventAt.Should().Be(reportDay);
        result.Value.Rows.Single(row => row.TransactionReference == "PAYMENT-UPPER-BOUNDARY").EventAt
            .Should().BeCloseTo(endOfReportDay, TimeSpan.FromMicroseconds(1));
        result.Value.Rows.Should().NotContain(row => row.TransactionReference == "PAYMENT-PROCESSED-OUTSIDE");
    }

    [Fact]
    public void OperationalRows_CannotExposeBuyerOrSecretFields()
    {
        string[] forbidden = ["Buyer", "Tax", "Cccd", "Phone", "Email", "Password", "Secret", "ApiKey", "GuestQrToken"];
        Type[] rowTypes =
        [
            typeof(GetTicketOperations.Row),
            typeof(GetCartOperations.Row),
            typeof(GetOrderItemOperations.Row),
            typeof(GetPaymentOperations.Row),
        ];

        rowTypes.SelectMany(type => type.GetProperties().Select(property => property.Name))
            .Should().NotContain(name => forbidden.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase)));
    }

    private ReportFilter Filter(int? counterId = null, int? areaId = null) => new(_day.Date, _day.Date, counterId, areaId, null, null);

    private async Task SeedReferenceDataAsync()
    {
        var role = new Role { Id = 1, Code = "TEST", Name = "Test", IsSystemRole = true, CreatedAt = _day, UpdatedAt = _day };
        _counter = new Counter { Id = 1, Name = "Main", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _area = new Area { Id = 1, CounterId = 1, Name = "Main area", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _table = new Table { Id = 1, AreaId = 1, Code = "T1", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _shift = new Shift { Id = 1, Code = "DAY", Name = "Day", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 0), IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var staff = new StaffAccount { Id = 1, Username = "opener", FullName = "Opener", PasswordHash = "hash", RoleId = 1, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _drawer = new CashDrawerSession { Id = 1, CounterId = 1, ShiftId = 1, OpenedByStaffAccountId = 1, OpenedAt = _day.AddHours(-1), OpeningCash = 0, Status = CashDrawerStatus.Open, CreatedAt = _day, UpdatedAt = _day };
        _ctx.AddRange(role, _counter, _area, _table, _shift, staff, _drawer);
        await _ctx.SaveChangesAsync();
    }

    private async Task SeedTicketAsync(string code, string status, DateTime openedAt, DateTime? closedAt = null, DateTime? cancelledAt = null)
    {
        _ctx.Tickets.Add(new Ticket
        {
            Code = code,
            CounterId = _counter.Id,
            AreaId = _area.Id,
            TableId = _table.Id,
            CashDrawerSessionId = _drawer.Id,
            ShiftId = _shift.Id,
            Status = status,
            GuestCount = 2,
            OpenedAt = openedAt,
            ClosedAt = closedAt,
            CancelledAt = cancelledAt,
            Subtotal = 100m,
            TotalAmount = 100m,
            PaidAmount = 100m,
            CreatedAt = openedAt,
            UpdatedAt = openedAt,
        });
        await _ctx.SaveChangesAsync();
    }

    private async Task<CartSeed> SeedCartOperationsAsync()
    {
        var secondCounter = new Counter { Id = 2, Name = "Second", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var secondArea = new Area { Id = 2, Counter = secondCounter, Name = "Second area", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var secondTable = new Table { Id = 2, Area = secondArea, Code = "T2", SeatCount = 4, Status = TableStatus.Occupied, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var secondStaff = new StaffAccount { Id = 2, Username = "second", FullName = "Second staff", PasswordHash = "hash", RoleId = 1, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var uom = new Uom { Code = "PORTION", Name = "Portion", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var firstItem = new Item { Code = "COMBO", Name = "Combo", BaseUom = uom, VatPercent = 0m, IsStockable = false, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var secondItem = new Item { Code = "DRINK", Name = "Drink", BaseUom = uom, VatPercent = 0m, IsStockable = false, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var rice = new Item { Code = "RICE", Name = "Rice", BaseUom = uom, VatPercent = 0m, IsStockable = false, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var egg = new Item { Code = "EGG", Name = "Egg", BaseUom = uom, VatPercent = 0m, IsStockable = false, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.AddRange(secondCounter, secondArea, secondTable, secondStaff, uom, firstItem, secondItem, rice, egg);
        await _ctx.SaveChangesAsync();

        var firstTicket = new Ticket
        {
            Code = "CART-1",
            CounterId = _counter.Id,
            AreaId = _area.Id,
            TableId = _table.Id,
            CashDrawerSessionId = _drawer.Id,
            ShiftId = _shift.Id,
            Status = TicketStatus.Open,
            GuestCount = 2,
            OpenedAt = _day,
            CreatedAt = _day,
            UpdatedAt = _day,
        };
        var secondTicket = new Ticket
        {
            Code = "CART-2",
            CounterId = secondCounter.Id,
            AreaId = secondArea.Id,
            TableId = secondTable.Id,
            CashDrawerSessionId = _drawer.Id,
            ShiftId = _shift.Id,
            Status = TicketStatus.Open,
            GuestCount = 2,
            OpenedAt = _day,
            CreatedAt = _day,
            UpdatedAt = _day,
        };
        _ctx.AddRange(firstTicket, secondTicket);
        await _ctx.SaveChangesAsync();

        var firstOrder = new Order { TicketId = firstTicket.Id, OrderNumber = 1, Status = OrderStatus.Draft, CreatedByStaffId = 1, CreatedAt = _day, UpdatedAt = _day };
        var secondOrder = new Order { TicketId = secondTicket.Id, OrderNumber = 1, Status = OrderStatus.Draft, CreatedByStaffId = secondStaff.Id, CreatedAt = _day, UpdatedAt = _day };
        _ctx.AddRange(firstOrder, secondOrder);
        await _ctx.SaveChangesAsync();

        var latest = new CartItem
        {
            OrderId = firstOrder.Id,
            ItemId = firstItem.Id,
            ItemCode = "COMBO",
            ItemName = "Combo",
            UomId = uom.Id,
            UomCode = "PORTION",
            UomName = "Portion",
            Quantity = 2m,
            UnitPrice = 20m,
            ChoicePricePerUnit = 2m,
            LineSubtotal = 44m,
            LineTotal = 48m,
            Notes = "No onion",
            CreatedAt = _day.AddHours(1),
            UpdatedAt = _day.AddHours(3),
        };
        var firstOlder = new CartItem
        {
            OrderId = firstOrder.Id,
            ItemId = firstItem.Id,
            ItemCode = "COMBO",
            ItemName = "Combo",
            UomId = uom.Id,
            UomCode = "PORTION",
            UomName = "Portion",
            Quantity = 1m,
            UnitPrice = 15m,
            ChoicePricePerUnit = 0m,
            LineSubtotal = 15m,
            LineTotal = 16m,
            CreatedAt = _day.AddHours(1),
            UpdatedAt = _day.AddHours(2),
        };
        var secondLine = new CartItem
        {
            OrderId = secondOrder.Id,
            ItemId = secondItem.Id,
            ItemCode = "DRINK",
            ItemName = "Drink",
            UomId = uom.Id,
            UomCode = "PORTION",
            UomName = "Portion",
            Quantity = 3m,
            UnitPrice = 10m,
            ChoicePricePerUnit = 2m,
            LineSubtotal = 32m,
            LineTotal = 35m,
            CreatedAt = _day.AddHours(1),
            UpdatedAt = _day.AddHours(1),
        };
        var staleByUpdatedAt = new CartItem
        {
            OrderId = firstOrder.Id,
            ItemId = secondItem.Id,
            ItemCode = "DRINK",
            ItemName = "Drink",
            UomId = uom.Id,
            UomCode = "PORTION",
            UomName = "Portion",
            Quantity = 9m,
            UnitPrice = 10m,
            LineSubtotal = 90m,
            LineTotal = 90m,
            CreatedAt = _day.AddHours(1),
            UpdatedAt = _day.AddDays(-1),
        };
        _ctx.AddRange(latest, firstOlder, secondLine, staleByUpdatedAt);
        await _ctx.SaveChangesAsync();

        _ctx.CartItemDetails.AddRange(
            new CartItemDetail { CartItemId = latest.Id, ItemId = rice.Id, ItemName = "Rice", ComponentType = ComponentType.MainComponent, Quantity = 1m, ExtraPrice = 0m, CreatedAt = _day, UpdatedAt = _day },
            new CartItemDetail { CartItemId = latest.Id, ItemId = egg.Id, ItemName = "Egg", ComponentType = ComponentType.Modifier, Quantity = 2m, ExtraPrice = 3m, CreatedAt = _day, UpdatedAt = _day });
        await _ctx.SaveChangesAsync();

        return new CartSeed(firstTicket.Id, latest.Id, firstItem.Id, secondCounter.Id, secondArea.Id, secondStaff.Id);
    }

    private async Task SeedHighCardinalityCartLinesAsync(long ticketId)
    {
        var uom = new Uom { Code = "EXTRA", Name = "Extra", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.Uoms.Add(uom);
        await _ctx.SaveChangesAsync();

        for (int index = 0; index < 21; index++)
        {
            var staff = new StaffAccount
            {
                Id = index + 3,
                Username = $"staff-{index}",
                FullName = $"Staff {index}",
                PasswordHash = "hash",
                RoleId = 1,
                IsActive = true,
                CreatedAt = _day,
                UpdatedAt = _day,
            };
            var item = new Item
            {
                Code = $"EXTRA-{index:00}",
                Name = $"Extra {index}",
                BaseUomId = uom.Id,
                VatPercent = 0m,
                IsStockable = false,
                IsActive = true,
                CreatedAt = _day,
                UpdatedAt = _day,
            };
            _ctx.AddRange(staff, item);
            await _ctx.SaveChangesAsync();

            var order = new Order
            {
                TicketId = ticketId,
                OrderNumber = (short)(index + 2),
                Status = OrderStatus.Draft,
                CreatedByStaffId = staff.Id,
                CreatedAt = _day,
                UpdatedAt = _day,
            };
            _ctx.Orders.Add(order);
            await _ctx.SaveChangesAsync();

            _ctx.CartItems.Add(new CartItem
            {
                OrderId = order.Id,
                ItemId = item.Id,
                ItemCode = item.Code,
                ItemName = item.Name,
                UomId = uom.Id,
                UomCode = uom.Code,
                UomName = uom.Name,
                Quantity = 1m,
                UnitPrice = 1m,
                LineSubtotal = 1m,
                LineTotal = 1m,
                CreatedAt = _day.AddHours(4),
                UpdatedAt = _day.AddHours(4),
            });
            await _ctx.SaveChangesAsync();
        }
    }

    private async Task<long> SeedSnapshotTieCartLinesAsync()
    {
        Uom uom = await _ctx.Uoms.OrderBy(x => x.Id).FirstAsync();
        var ticket = new Ticket
        {
            Code = "CART-SNAPSHOT-TIE",
            CounterId = _counter.Id,
            AreaId = _area.Id,
            TableId = _table.Id,
            CashDrawerSessionId = _drawer.Id,
            ShiftId = _shift.Id,
            Status = TicketStatus.Open,
            GuestCount = 2,
            OpenedAt = _day,
            CreatedAt = _day,
            UpdatedAt = _day,
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        var otherItems = Enumerable.Range(0, 19)
            .Select(index => new Item
            {
                Code = $"TIE-{index:00}",
                Name = $"Tie {index}",
                BaseUomId = uom.Id,
                VatPercent = 0m,
                IsStockable = false,
                IsActive = true,
                CreatedAt = _day,
                UpdatedAt = _day,
            })
            .ToList();
        var sharedItem = new Item
        {
            Code = "TIE-SHARED",
            Name = "Tie shared",
            BaseUomId = uom.Id,
            VatPercent = 0m,
            IsStockable = false,
            IsActive = true,
            CreatedAt = _day,
            UpdatedAt = _day,
        };
        _ctx.Items.AddRange(otherItems);
        await _ctx.SaveChangesAsync();
        _ctx.Items.Add(sharedItem);
        await _ctx.SaveChangesAsync();

        var orders = Enumerable.Range(0, 21)
            .Select(index => new Order
            {
                TicketId = ticket.Id,
                OrderNumber = (short)(index + 1),
                Status = OrderStatus.Draft,
                CreatedByStaffId = 1,
                CreatedAt = _day,
                UpdatedAt = _day,
            })
            .ToList();
        _ctx.Orders.AddRange(orders);
        await _ctx.SaveChangesAsync();

        var lines = new List<CartItem>
        {
            new()
            {
                OrderId = orders[0].Id, ItemId = sharedItem.Id, ItemCode = "ZZZ", ItemName = "Z snapshot", UomId = uom.Id, UomCode = uom.Code, UomName = uom.Name,
                Quantity = 1m, UnitPrice = 1m, LineSubtotal = 1m, LineTotal = 1m, CreatedAt = _day, UpdatedAt = _day,
            },
            new()
            {
                OrderId = orders[1].Id, ItemId = sharedItem.Id, ItemCode = "AAA", ItemName = "A snapshot", UomId = uom.Id, UomCode = uom.Code, UomName = uom.Name,
                Quantity = 1m, UnitPrice = 1m, LineSubtotal = 1m, LineTotal = 1m, CreatedAt = _day, UpdatedAt = _day,
            },
        };
        lines.AddRange(otherItems.Select((item, index) => new CartItem
        {
            OrderId = orders[index + 2].Id,
            ItemId = item.Id,
            ItemCode = item.Code,
            ItemName = item.Name,
            UomId = uom.Id,
            UomCode = uom.Code,
            UomName = uom.Name,
            Quantity = 1m,
            UnitPrice = 1m,
            LineSubtotal = 1m,
            LineTotal = 1m,
            CreatedAt = _day,
            UpdatedAt = _day,
        }));
        _ctx.CartItems.AddRange(lines);
        await _ctx.SaveChangesAsync();

        return ticket.Id;
    }

    private async Task<OrderItemSeed> SeedOrderItemOperationsAsync()
    {
        var orderingStaff = new StaffAccount { Id = 30, Username = "ordering", FullName = "Ordering staff", PasswordHash = "hash", RoleId = 1, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var waiter = new StaffAccount { Id = 31, Username = "waiter", FullName = "Ticket waiter", PasswordHash = "hash", RoleId = 1, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var uom = new Uom { Code = "BOWL", Name = "Bowl", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var station = new KitchenStation { Code = "HOT", Name = "Hot kitchen", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var reason = new CancellationReason { Code = "OUT_OF_STOCK", Name = "Out of stock", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.AddRange(orderingStaff, waiter, uom, station, reason);
        await _ctx.SaveChangesAsync();

        var item = new Item { Code = "NOODLE", Name = "Noodle", BaseUomId = uom.Id, KitchenStationId = station.Id, VatPercent = 0m, IsStockable = false, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.Items.Add(item);
        await _ctx.SaveChangesAsync();

        var ticket = new Ticket
        {
            Code = "ORDER-ITEM-1",
            CounterId = _counter.Id,
            AreaId = _area.Id,
            TableId = _table.Id,
            CashDrawerSessionId = _drawer.Id,
            ShiftId = _shift.Id,
            WaiterStaffId = waiter.Id,
            Status = TicketStatus.Open,
            GuestCount = 2,
            OpenedAt = _day,
            CreatedAt = _day,
            UpdatedAt = _day,
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        var orders = Enumerable.Range(1, 6).Select(number => new Order
        {
            TicketId = ticket.Id,
            OrderNumber = (short)number,
            Status = OrderStatus.Sent,
            SentAt = _day.AddHours(number),
            CreatedByStaffId = orderingStaff.Id,
            CreatedAt = _day,
            UpdatedAt = _day,
        }).ToList();
        _ctx.Orders.AddRange(orders);
        await _ctx.SaveChangesAsync();

        OrderItem NewLine(Order order, string status, decimal quantity, DateTime sentAt) => new()
        {
            OrderId = order.Id,
            TicketId = ticket.Id,
            ItemId = item.Id,
            ItemCode = "NOODLE",
            ItemName = "Noodle",
            UomId = uom.Id,
            UomCode = "BOWL",
            UomName = "Bowl",
            KitchenStationId = station.Id,
            Status = status,
            Quantity = quantity,
            UnitPrice = 10m,
            LineSubtotal = quantity * 10m,
            LineTotal = quantity * 10m,
            SentAt = sentAt,
            CreatedAt = sentAt,
            UpdatedAt = sentAt,
        };

        var pending = NewLine(orders[0], OrderItemStatus.Pending, 1m, _day.AddHours(1));
        pending.IsRushed = true;
        var processing = NewLine(orders[1], OrderItemStatus.Processing, 1m, _day.AddHours(2));
        processing.StartCookAt = _day.AddHours(2).AddMinutes(2);
        var ready = NewLine(orders[2], OrderItemStatus.Ready, 1m, _day.AddHours(3));
        ready.StartCookAt = _day.AddHours(3).AddMinutes(1);
        ready.ReadyAt = _day.AddHours(3).AddMinutes(4);
        var done = NewLine(orders[3], OrderItemStatus.Done, 2m, _day.AddHours(4));
        done.IsLate = true;
        done.StartCookAt = _day.AddHours(4).AddMinutes(1);
        done.ReadyAt = _day.AddHours(4).AddMinutes(3);
        done.DoneAt = _day.AddHours(4).AddMinutes(8);
        done.LateMinutes = -2;
        var cancelled = NewLine(orders[4], OrderItemStatus.Cancelled, 1m, _day.AddHours(5));
        cancelled.CancelledAt = _day.AddHours(5).AddMinutes(1);
        cancelled.CancellationReasonId = reason.Id;
        cancelled.CancellationNote = "No ingredients";
        _ctx.OrderItems.AddRange(pending, processing, ready, done, cancelled);
        await _ctx.SaveChangesAsync();

        var refund = NewLine(orders[5], OrderItemStatus.Done, -2m, _day.AddHours(6));
        refund.OriginalOrderItemId = done.Id;
        refund.DoneAt = _day.AddHours(6).AddMinutes(1);
        refund.LateMinutes = -4;
        _ctx.OrderItems.Add(refund);
        _ctx.OrderItemDetails.AddRange(
            new OrderItemDetail { OrderItemId = done.Id, ItemId = item.Id, ItemName = "Rice", ComponentType = ComponentType.MainComponent, Quantity = 1m, ExtraPrice = 0m, CreatedAt = _day, UpdatedAt = _day },
            new OrderItemDetail { OrderItemId = done.Id, ItemId = item.Id, ItemName = "Egg", ComponentType = ComponentType.Modifier, Quantity = 2m, ExtraPrice = 3m, CreatedAt = _day, UpdatedAt = _day });
        await _ctx.SaveChangesAsync();

        return new OrderItemSeed(ticket.Id, item.Id, orderingStaff.Id, station.Id, done.Id);
    }

    private async Task SeedHighCardinalityOrderItemLinesAsync(long ticketId)
    {
        Uom uom = await _ctx.Uoms.OrderBy(x => x.Id).FirstAsync();
        var staff = Enumerable.Range(0, 21).Select(index => new StaffAccount
        {
            Id = 40 + index,
            Username = $"order-staff-{index}",
            FullName = $"Order staff {index}",
            PasswordHash = "hash",
            RoleId = 1,
            IsActive = true,
            CreatedAt = _day,
            UpdatedAt = _day,
        }).ToList();
        var stations = Enumerable.Range(0, 21).Select(index => new KitchenStation
        {
            Code = $"ST-{index:00}",
            Name = $"Station {index}",
            IsActive = true,
            CreatedAt = _day,
            UpdatedAt = _day,
        }).ToList();
        _ctx.AddRange(staff);
        _ctx.AddRange(stations);
        await _ctx.SaveChangesAsync();

        var items = Enumerable.Range(0, 21).Select(index => new Item
        {
            Code = $"ORDER-ITEM-{index:00}",
            Name = $"Order item {index}",
            BaseUomId = uom.Id,
            KitchenStationId = stations[index].Id,
            VatPercent = 0m,
            IsStockable = false,
            IsActive = true,
            CreatedAt = _day,
            UpdatedAt = _day,
        }).ToList();
        _ctx.Items.AddRange(items);
        await _ctx.SaveChangesAsync();

        var orders = Enumerable.Range(0, 21).Select(index => new Order
        {
            TicketId = ticketId,
            OrderNumber = (short)(20 + index),
            Status = OrderStatus.Sent,
            SentAt = _day.AddHours(7),
            CreatedByStaffId = staff[index].Id,
            CreatedAt = _day,
            UpdatedAt = _day,
        }).ToList();
        _ctx.Orders.AddRange(orders);
        await _ctx.SaveChangesAsync();

        var lines = Enumerable.Range(0, 21).Select(index => new OrderItem
        {
            OrderId = orders[index].Id,
            TicketId = ticketId,
            ItemId = items[index].Id,
            ItemCode = index == 0 ? "AAA" : items[index].Code,
            ItemName = index == 0 ? "A snapshot" : items[index].Name,
            UomId = uom.Id,
            UomCode = uom.Code,
            UomName = uom.Name,
            KitchenStationId = stations[index].Id,
            Status = OrderItemStatus.Pending,
            Quantity = 1m,
            UnitPrice = 1m,
            LineSubtotal = 1m,
            LineTotal = 1m,
            SentAt = _day.AddHours(7),
            CreatedAt = _day,
            UpdatedAt = _day,
        }).ToList();
        lines.Add(new OrderItem
        {
            OrderId = orders[0].Id,
            TicketId = ticketId,
            ItemId = items[0].Id,
            ItemCode = "ZZZ",
            ItemName = "Z snapshot",
            UomId = uom.Id,
            UomCode = uom.Code,
            UomName = uom.Name,
            KitchenStationId = stations[0].Id,
            Status = OrderItemStatus.Pending,
            Quantity = 1m,
            UnitPrice = 1m,
            LineSubtotal = 1m,
            LineTotal = 1m,
            SentAt = _day.AddHours(7),
            CreatedAt = _day,
            UpdatedAt = _day,
        });
        _ctx.OrderItems.AddRange(lines);
        await _ctx.SaveChangesAsync();
    }

    private async Task<LateMetricSeed> SeedOrderItemLateMetricAndBoundaryLinesAsync(OrderItemSeed seed)
    {
        OrderItem template = await _ctx.OrderItems.SingleAsync(item => item.Id == seed.DoneOrderItemId);
        var orders = Enumerable.Range(7, 4).Select(number => new Order
        {
            TicketId = seed.TicketId,
            OrderNumber = (short)number,
            Status = OrderStatus.Sent,
            SentAt = _day,
            CreatedByStaffId = seed.OrderingStaffId,
            CreatedAt = _day,
            UpdatedAt = _day,
        }).ToList();
        _ctx.Orders.AddRange(orders);
        await _ctx.SaveChangesAsync();

        OrderItem NewLine(Order order, string status, DateTime sentAt, int? lateMinutes) => new()
        {
            OrderId = order.Id,
            TicketId = seed.TicketId,
            ItemId = template.ItemId,
            ItemCode = template.ItemCode,
            ItemName = template.ItemName,
            UomId = template.UomId,
            UomCode = template.UomCode,
            UomName = template.UomName,
            KitchenStationId = template.KitchenStationId,
            Status = status,
            Quantity = 1m,
            UnitPrice = 10m,
            LineSubtotal = 10m,
            LineTotal = 10m,
            SentAt = sentAt,
            DoneAt = status == OrderItemStatus.Done ? sentAt.AddMinutes(1) : null,
            LateMinutes = lateMinutes,
            CreatedAt = sentAt,
            UpdatedAt = sentAt,
        };

        var doneLate = NewLine(orders[0], OrderItemStatus.Done, _day.AddHours(7), 3);
        var inconsistentProcessing = NewLine(orders[1], OrderItemStatus.Processing, _day.AddHours(8), 7);
        // Mép cửa sổ báo cáo là mép ngày VIỆT NAM, không phải 00:00/23:59:59 UTC.
        DateOnly day = DateOnly.FromDateTime(_day);
        var fromBoundary = NewLine(orders[2], OrderItemStatus.Pending, VietnamTime.StartOfDayUtc(day), null);
        var toBoundary = NewLine(orders[3], OrderItemStatus.Pending,
            VietnamTime.StartOfDayUtc(day.AddDays(1)).AddTicks(-1), null);
        _ctx.OrderItems.AddRange(doneLate, inconsistentProcessing, fromBoundary, toBoundary);
        await _ctx.SaveChangesAsync();

        return new LateMetricSeed(doneLate.Id, inconsistentProcessing.Id, fromBoundary.Id, toBoundary.Id);
    }

    private async Task<PaymentSeed> SeedPaymentOperationsAsync()
    {
        var paymentStaff = new StaffAccount
        {
            Id = 70,
            Username = "payment-staff",
            FullName = "Payment staff",
            PasswordHash = "hash",
            RoleId = 1,
            IsActive = true,
            CreatedAt = _day,
            UpdatedAt = _day,
        };
        var qr = new PaymentMethod { Code = "PAY-QR", Name = "Payment QR", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var cash = new PaymentMethod { Code = "PAY-CASH", Name = "Payment cash", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.AddRange(paymentStaff, qr, cash);
        await _ctx.SaveChangesAsync();

        var ticket = new Ticket
        {
            Code = "PAYMENT-1",
            CounterId = _counter.Id,
            AreaId = _area.Id,
            TableId = _table.Id,
            CashDrawerSessionId = _drawer.Id,
            ShiftId = _shift.Id,
            Status = TicketStatus.Open,
            GuestCount = 2,
            OpenedAt = _day,
            TotalAmount = 320_000m,
            PaidAmount = 250_000m,
            RefundAmount = 0m,
            ChangeAmount = 0m,
            CreatedAt = _day,
            UpdatedAt = _day,
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        var success = new TicketPaymentDetail
        {
            TicketId = ticket.Id,
            PaymentMethodId = cash.Id,
            Amount = 250_000m,
            Status = TicketPaymentStatus.Success,
            ProcessedAt = _day.AddHours(1),
            ProcessedByStaffId = paymentStaff.Id,
            CreatedAt = _day.AddMinutes(30),
            UpdatedAt = _day,
        };
        _ctx.TicketPaymentDetails.Add(success);
        await _ctx.SaveChangesAsync();

        _ctx.TicketPaymentDetails.AddRange(
            new TicketPaymentDetail
            {
                TicketId = ticket.Id,
                PaymentMethodId = qr.Id,
                Amount = 80_000m,
                Status = TicketPaymentStatus.Pending,
                ProcessedByStaffId = paymentStaff.Id,
                ExpiresAt = _day.AddMinutes(-1),
                CreatedAt = _day.AddHours(5),
                UpdatedAt = _day,
            },
            new TicketPaymentDetail
            {
                TicketId = ticket.Id,
                PaymentMethodId = qr.Id,
                Amount = 30_000m,
                Status = TicketPaymentStatus.Cancelled,
                ProcessedAt = _day.AddHours(3),
                ProcessedByStaffId = paymentStaff.Id,
                CreatedAt = _day.AddHours(2),
                UpdatedAt = _day,
            },
            new TicketPaymentDetail
            {
                TicketId = ticket.Id,
                PaymentMethodId = cash.Id,
                Amount = 20_000m,
                Status = TicketPaymentStatus.Deleted,
                ProcessedAt = _day.AddHours(4),
                ProcessedByStaffId = paymentStaff.Id,
                CreatedAt = _day.AddHours(3),
                UpdatedAt = _day,
            },
            new TicketPaymentDetail
            {
                TicketId = ticket.Id,
                PaymentMethodId = cash.Id,
                Amount = 0m,
                Status = TicketPaymentStatus.Success,
                ProcessedAt = _day.AddHours(2),
                ProcessedByStaffId = paymentStaff.Id,
                TransactionRef = "TXN-CHILD",
                ParentPaymentDetailId = success.Id,
                CreatedAt = _day.AddHours(2),
                UpdatedAt = _day,
            });
        await _ctx.SaveChangesAsync();

        var otherCounter = new Counter { Id = 71, Name = "Payment other", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.Counters.Add(otherCounter);
        await _ctx.SaveChangesAsync();

        return new PaymentSeed(ticket.Id, paymentStaff.Id, qr.Id, success.Id, otherCounter.Id);
    }

    private sealed record CartSeed(long FirstTicketId, long LatestCartItemId, int FirstItemId, int SecondCounterId, int SecondAreaId, int SecondStaffId);
    private sealed record OrderItemSeed(long TicketId, int ItemId, int OrderingStaffId, int KitchenStationId, long DoneOrderItemId);
    private sealed record LateMetricSeed(long DoneLateOrderItemId, long NonDonePositiveLateOrderItemId, long FromBoundaryOrderItemId, long ToBoundaryOrderItemId);
    private sealed record PaymentSeed(long TicketId, int ProcessingStaffId, int QrPaymentMethodId, long ParentPaymentDetailId, int OtherCounterId);
}
