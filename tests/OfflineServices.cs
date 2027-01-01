using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Payload = System.Collections.Generic.Dictionary<string, object>;

// Offline COM tests must never read saved profiles, save preferences, or call providers.
namespace DocTranslatorAddIn
{
    internal enum SecretLoadStatus { Missing, CorruptOrUnreadable, RecoveredFromBackup }
    internal static class SecretStore
    {
        public static object Load() { return null; }
        public static object TryLoad(out SecretLoadStatus status) { status = SecretLoadStatus.Missing; return null; }
        public static void Save(object value) { }
    }
    internal static class DiagLog
    {
        public static string LogDir { get { return "(offline)"; } }
        public static void Info(string area, string message) { }
        public static void Warn(string area, string message) { Console.WriteLine("  " + message); }
        public static void Error(string area, string message, Exception ex = null) { Console.WriteLine("  " + message + " " + (ex == null ? "" : ex.Message)); }
        public static void OpenLogFolder() { throw new NotSupportedException(); }
    }
    internal static class NativeHttpProxy
    {
        // Deliberately ignore cancellation. Tests decide exactly when a stale reply arrives.
        public static readonly ConcurrentQueue<TaskCompletionSource<Payload>> Pending = new ConcurrentQueue<TaskCompletionSource<Payload>>();
        public static async Task<Payload> SendAsync(Payload request, CancellationToken token, int timeout, Func<Action, Task> dispatch)
        {
            var reply = new TaskCompletionSource<Payload>();
            if (dispatch == null) Pending.Enqueue(reply);
            else await dispatch(() => Pending.Enqueue(reply)).ConfigureAwait(false);
            return await reply.Task.ConfigureAwait(false);
        }
    }
}
