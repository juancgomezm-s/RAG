using System.Runtime.ExceptionServices;

namespace Rag.Core;

/// <summary>
/// Reads many files at once. With tens of thousands of small files nearly all the time goes in waiting for each one to open,
/// not in the processor. The work must not depend on the order; an error leaves as the exception of the file that caused it.
/// </summary>
internal static class FileReaders
{
    private static readonly int Readers = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    internal static void InParallel(int count, CancellationToken cancellation, Action<int> work)
    {
        try { Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Readers, CancellationToken = cancellation }, work); }
        catch (AggregateException ex)
        {
            var errors = ex.Flatten().InnerExceptions;
            ExceptionDispatchInfo.Capture(errors.FirstOrDefault(e => e is not OperationCanceledException) ?? errors[0]).Throw();
        }
    }
}
