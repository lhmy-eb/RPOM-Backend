using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

/// <summary>
///     A DevExpress .repx layout uploaded via ERP, fetched by the Print Service for
///     local caching. One active template per PrintType. Version is a monotonic
///     counter bumped on each upload so the Print Service can sync incrementally.
/// </summary>
public class PrintTemplate : Entity
{
    public int Id { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP (see <see cref="PrintType" />).</summary>
    public string PrintType { get; set; } = null!;

    public string Name { get; set; } = null!;

    /// <summary>Raw .repx file bytes.</summary>
    public byte[] FileContent { get; set; } = null!;

    /// <summary>Monotonic version bumped each upload — Print Service incremental sync cursor.</summary>
    public int Version { get; set; }

    public DateTime UpdatedAt { get; set; }
}
