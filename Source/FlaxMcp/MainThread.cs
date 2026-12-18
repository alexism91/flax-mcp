using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FlaxEditor;

namespace FlaxMcp
{
    /// <summary>Runs tool calls on the editor main thread (the only thread allowed to touch actors and assets).</summary>
    internal static class MainThread
    {
        private sealed class Job
        {
            public Func<object> Func;
            public TaskCompletionSource<object> Tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            public volatile bool Cancelled;
            public volatile bool Started;
            public McpDeferred Deferred;
            public DateTime Deadline;
        }

        private static readonly ConcurrentQueue<Job> Queue = new ConcurrentQueue<Job>();
        private static readonly List<Job> Waiting = new List<Job>();
        private static Editor _editor;
        private static volatile bool _running;

        public static bool IsRunning => _running;

        public static void Start(Editor editor)
        {
            _editor = editor;
            _editor.EditorUpdate += Pump;
            _running = true;
        }

        public static void Stop()
        {
            _running = false;
            if (_editor != null)
                _editor.EditorUpdate -= Pump;
            _editor = null;

            var ex = new McpException("The editor is reloading scripts or shutting down. Retry in a few seconds.");
            while (Queue.TryDequeue(out var j))
                j.Tcs.TrySetException(ex);
            lock (Waiting)
            {
                foreach (var j in Waiting)
                    j.Tcs.TrySetException(ex);
                Waiting.Clear();
            }
        }

        /// <summary>Queues the function for the main thread and waits for the result.</summary>
        public static object Run(Func<object> func, int timeoutMs)
        {
            if (!_running)
                throw new McpException("The editor is not ready (initializing or reloading scripts). Retry shortly.");
            var job = new Job { Func = func };
            Queue.Enqueue(job);
            try
            {
                if (!job.Tcs.Task.Wait(timeoutMs))
                {
                    if (!job.Started)
                    {
                        job.Cancelled = true;
                        throw new McpException($"Timed out after {timeoutMs / 1000}s waiting for the editor main thread. The editor may be busy, minimized or showing a modal dialog.");
                    }
                    // The job is running (or deferred): wait for its own deadline logic to finish it.
                    if (!job.Tcs.Task.Wait(Math.Max(5000, timeoutMs)))
                        throw new McpException("The operation did not finish in time.");
                }
                return job.Tcs.Task.GetAwaiter().GetResult();
            }
            catch (AggregateException ae) when (ae.InnerException != null)
            {
                throw ae.InnerException;
            }
        }

        private static void Pump()
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 30 && Queue.TryDequeue(out var job))
                Execute(job);

            lock (Waiting)
            {
                for (int i = Waiting.Count - 1; i >= 0; i--)
                {
                    var job = Waiting[i];
                    try
                    {
                        if (job.Deferred.IsReady())
                        {
                            Waiting.RemoveAt(i);
                            job.Tcs.TrySetResult(job.Deferred.GetResult());
                        }
                        else if (DateTime.UtcNow > job.Deadline)
                        {
                            Waiting.RemoveAt(i);
                            job.Tcs.TrySetResult(job.Deferred.OnTimeout != null
                                ? job.Deferred.OnTimeout()
                                : "The operation is still running after the timeout; check its status with the matching status tool.");
                        }
                    }
                    catch (Exception ex)
                    {
                        Waiting.RemoveAt(i);
                        job.Tcs.TrySetException(ex);
                    }
                }
            }
        }

        private static void Execute(Job job)
        {
            if (job.Cancelled)
                return;
            job.Started = true;
            try
            {
                var result = job.Func();
                if (result is McpDeferred d)
                {
                    // Give it a chance to finish immediately
                    if (d.IsReady != null && d.IsReady())
                    {
                        job.Tcs.TrySetResult(d.GetResult());
                        return;
                    }
                    job.Deferred = d;
                    job.Deadline = DateTime.UtcNow.AddSeconds(d.TimeoutSeconds);
                    lock (Waiting)
                        Waiting.Add(job);
                }
                else
                {
                    job.Tcs.TrySetResult(result);
                }
            }
            catch (Exception ex)
            {
                job.Tcs.TrySetException(ex);
            }
        }
    }
}
