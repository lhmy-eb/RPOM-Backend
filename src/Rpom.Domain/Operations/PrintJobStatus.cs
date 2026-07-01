namespace Rpom.Domain.Operations;

/// <summary>PrintJob.Status lifecycle. PENDING → PRINTED | FAILED. Reprint = new job.</summary>
public static class PrintJobStatus
{
    public const string Pending = "PENDING";
    public const string Printed = "PRINTED";
    public const string Failed = "FAILED";
}
