// Compiler marker for init-only properties on .NET Framework.
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}

namespace NanoSnip
{
    internal static class Compat
    {
        internal static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(value, max));
        internal static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(value, max));

        internal static async Task<T> WithCancellation<T>(this Task<T> task, CancellationToken token)
        {
            await ((Task)task).WithCancellation(token);
            return await task;
        }

        internal static async Task WithCancellation(this Task task, CancellationToken token)
        {
            if (!task.IsCompleted && token.CanBeCanceled)
            {
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (token.Register(() => cancelled.TrySetResult(true)))
                {
                    if (await Task.WhenAny(task, cancelled.Task) != task)
                        throw new OperationCanceledException(token);
                }
            }
            await task;
        }
    }
}
