namespace Rpom.Application.Abstraction.Messaging;

/// <summary>
///     Opts a command out of the ambient retryable transaction pipeline. The command must own
///     any required short database transactions itself so external calls never run inside a
///     transaction that EF may replay.
/// </summary>
public interface INonTransactionalCommand;
