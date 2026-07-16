using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Domain.Sales;
using Rpom.Infrastructure.Configuration;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.EInvoicing;
using Xunit;
using Xunit.Abstractions;

namespace Rpom.Application.Tests.EInvoicing;

/// <summary>
/// LIVE integration tests — hit the REAL QuickMasterAPI + MInvoice tenant using the REAL
/// gateway classes, with config read from the local dev DB (localhost:5432/rpom).
/// These CREATE real test invoices on the MInvoice test tenant, so they are gated behind
/// the env var RPOM_LIVE_EINVOICE=1 and skip (no-op) otherwise — they must NOT run in CI.
///
/// Run:
///   RPOM_LIVE_EINVOICE=1 dotnet test tests/Rpom.Application.Tests --filter LiveEInvoiceIntegrationTests
/// </summary>
public sealed class LiveEInvoiceIntegrationTests
{
    private const string DevConnectionString =
        "Host=localhost;Port=5432;Database=rpom;Username=postgres;Password=postgres";

    private readonly ITestOutputHelper _out;
    public LiveEInvoiceIntegrationTests(ITestOutputHelper output) => _out = output;

    private static bool Enabled => Environment.GetEnvironmentVariable("RPOM_LIVE_EINVOICE") == "1";

    private (IEInvoiceGateway gateway, ITaxCodeLookup lookup, IEInvoiceConfig config) Build()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(DevConnectionString, o => o.UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        var db = new ApplicationDbContext(options);
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTime.UtcNow);

        IEInvoiceConfig config = new EInvoiceConfig(new ConfigValueService(db, clock));
        var http = new HttpClient();
        var gateway = new MInvoiceGateway(http, config, NullLogger<MInvoiceGateway>.Instance);
        var lookup = new QuickMasterTaxCodeLookup(http, config, NullLogger<QuickMasterTaxCodeLookup>.Instance);
        return (gateway, lookup, config);
    }

    private static EInvoicePublishRequest SampleRequest(string series, string keyApi) =>
        new(
            Series: series,
            IssuedDate: DateOnly.FromDateTime(DateTime.Now),
            PaymentMethodName: "TM/CK",
            BuyerType: EInvoiceBuyerType.Individual,
            BuyerDisplayName: "Khách lẻ (RPOM live test)",
            BuyerLegalName: null, BuyerTaxCode: null, BuyerAddress: null,
            BuyerEmail: null, BuyerPhone: null, BuyerCccd: null,
            AmountWithoutVat: 20000m, VatAmount: 1600m, TotalAmount: 21600m, DiscountAmount: 0m,
            KeyApi: keyApi,
            Lines: new List<EInvoiceLineData>
            {
                new(Ordinal: 1, ItemCode: "HH001", ItemName: "Cà phê test", UnitName: "Ly",
                    Quantity: 1m, UnitPrice: 20000m, DiscountAmount: 0m, AmountWithoutVat: 20000m,
                    TaxRateCode: "8", VatAmount: 1600m, TotalAmount: 21600m),
            });

    // ---------- QuickMasterAPI tax lookup ----------

    [Fact]
    public async Task Live_TaxLookup_ValidTaxCode_ReturnsCompany()
    {
        if (!Enabled) return;
        var (_, lookup, _) = Build();

        var result = await lookup.LookupAsync("0106026495", CancellationToken.None);

        _out.WriteLine($"lookup ok={result.IsSuccess} name={(result.IsSuccess ? result.Value.CompanyName : result.Error.Code)}");
        result.IsSuccess.Should().BeTrue();
        result.Value.CompanyName.Should().NotBeNullOrWhiteSpace();
        result.Value.Address.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Live_TaxLookup_InvalidTaxCode_Fails()
    {
        if (!Enabled) return;
        var (_, lookup, _) = Build();

        var result = await lookup.LookupAsync("0000000000", CancellationToken.None);

        _out.WriteLine($"invalid lookup ok={result.IsSuccess} err={(result.IsFailure ? result.Error.Code : "-")}");
        result.IsFailure.Should().BeTrue();
    }

    // ---------- MInvoice publish → status → cancel ----------

    [Fact]
    public async Task Live_Publish_Then_GetStatus_Then_Cancel()
    {
        if (!Enabled) return;
        var (gateway, _, config) = Build();
        string series = await config.SeriesAsync(CancellationToken.None);
        series.Should().NotBeNullOrWhiteSpace("invoice series must be configured");
        string keyApi = $"RPOMLIVE{DateTime.UtcNow:yyyyMMddHHmmssfff}";

        // 1) Publish (SaveSign)
        var pub = await gateway.PublishAsync(SampleRequest(series, keyApi), CancellationToken.None);
        _out.WriteLine($"publish: ok={pub.Ok} status={pub.MappedStatus} mcqt={pub.Mcqt} shdon={pub.InvoiceNumber} guid={pub.InvoiceGuid} err={pub.ErrorCode}/{pub.ErrorMessage}");

        pub.MappedStatus.Should().NotBe(EInvoiceStatus.Failed,
            $"publish should not fail; VAN said [{pub.ErrorCode}] {pub.ErrorMessage}");

        // 2) Poll status until Published (SaveSign usually reaches success quickly)
        var status = pub;
        for (int i = 0; i < 5 && status.MappedStatus != EInvoiceStatus.Published; i++)
        {
            await Task.Delay(2000);
            status = await gateway.GetStatusAsync(series, status.InvoiceNumber ?? 0, keyApi, CancellationToken.None);
            _out.WriteLine($"  poll #{i}: status={status.MappedStatus} mcqt={status.Mcqt} shdon={status.InvoiceNumber}");
        }
        status.MappedStatus.Should().Be(EInvoiceStatus.Published);
        status.Mcqt.Should().NotBeNullOrWhiteSpace("a published máy-tính-tiền invoice must carry a MCQT");
        status.InvoiceNumber.Should().NotBeNull();

        // 3) Cancel (HuyHoaDon) to clean up
        string? guid = status.InvoiceGuid ?? pub.InvoiceGuid;
        if (!string.IsNullOrEmpty(guid))
        {
            var cancel = await gateway.CancelAsync(guid, CancellationToken.None);
            _out.WriteLine($"cancel: ok={cancel.IsSuccess} err={(cancel.IsFailure ? cancel.Error.Code : "-")}");
            // Cancel may legitimately fail (29441) depending on VAN state; we assert it did not throw.
        }
    }

    [Fact]
    public async Task Live_Publish_DuplicateKeyApi_IsIdempotent()
    {
        if (!Enabled) return;
        var (gateway, _, config) = Build();
        string series = await config.SeriesAsync(CancellationToken.None);
        string keyApi = $"RPOMDUP{DateTime.UtcNow:yyyyMMddHHmmssfff}";

        var first = await gateway.PublishAsync(SampleRequest(series, keyApi), CancellationToken.None);
        _out.WriteLine($"first : status={first.MappedStatus} shdon={first.InvoiceNumber} guid={first.InvoiceGuid}");
        first.MappedStatus.Should().NotBe(EInvoiceStatus.Failed);

        // Same key_api again → MInvoice must dedup (code 88 → reconcile via GetInfoInvoice),
        // NOT create a second invoice. We assert it returns a result and does not throw/fail.
        var second = await gateway.PublishAsync(SampleRequest(series, keyApi), CancellationToken.None);
        _out.WriteLine($"second: status={second.MappedStatus} shdon={second.InvoiceNumber} guid={second.InvoiceGuid}");
        second.MappedStatus.Should().NotBe(EInvoiceStatus.Failed,
            "re-submitting the same key_api must be safe (dedup), not a hard failure");

        // Clean up whichever invoice exists
        string? guid = second.InvoiceGuid ?? first.InvoiceGuid;
        if (!string.IsNullOrEmpty(guid))
        {
            var cancel = await gateway.CancelAsync(guid, CancellationToken.None);
            _out.WriteLine($"cancel: ok={cancel.IsSuccess}");
        }
    }
}
