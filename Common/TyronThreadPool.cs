using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vintagestory.API.Config;

#nullable disable

namespace Vintagestory.API.Common
{
    public class TyronThreadPool
    {
        public static TyronThreadPool Inst = new TyronThreadPool();
        public ILogger Logger;

        public ConcurrentDictionary<int, string> RunningTasks = new ConcurrentDictionary<int, string>(Math.Min(8, Environment.ProcessorCount), 8);
        public ConcurrentDictionary<int, Thread> DedicatedThreads = new ConcurrentDictionary<int, Thread>(Math.Min(8, Environment.ProcessorCount), 8);
        int keyCounter = 0;
        int dedicatedCounter = 0;

        public TyronThreadPool()
        {
            // Scale threadpool caps with CPU count while maintaining a minimum floor, avoiding runtime rejection from ThreadPool.SetMaxThreads
            int workerMax = Math.Max(10, Environment.ProcessorCount * 2);
            int ioMax = Math.Max(1, Environment.ProcessorCount);
            ThreadPool.SetMaxThreads(workerMax, ioMax);
        }

        private int MarkStarted(string caller)
        {
            int key = Interlocked.Increment(ref keyCounter) - 1;
            RunningTasks[key] = caller;
            return key;
        }

        private void MarkEnded(int key)
        {
            RunningTasks.TryRemove(key, out string _);
        }

        public string ListAllRunningTasks()
        {
            StringBuilder sb = new StringBuilder();
            foreach (string name in RunningTasks.Values)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(name);
            }
            if (sb.Length == 0) sb.Append("[empty]");
            sb.AppendLine();


            return "Current threadpool tasks: " + sb.ToString() + "\nThread pool thread count: " + ThreadPool.ThreadCount;
        }

        public string ListAllThreads()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Server threads (" + DedicatedThreads.Count + "):");
            List<Thread> dediThreads = new List<Thread>(DedicatedThreads.Count);   // We make an ordered list from the unordered Dictionary
            foreach (var entry in DedicatedThreads)
            {
                int index = entry.Key;
                while (index >= dediThreads.Count) dediThreads.Add(null);   // Create space for it, if the index is greater than size of the list

                dediThreads[index] = entry.Value;
            }
            foreach (Thread t in dediThreads)
            {
                if (t == null || t.ThreadState == System.Threading.ThreadState.Stopped) continue;
                sb.Append("tid" + t.ManagedThreadId + " ");
                sb.Append(t.Name);
                sb.Append(": ");
                sb.AppendLine(t.ThreadState.ToString());
            }
            ProcessThreadCollection threadcoll = Process.GetCurrentProcess().Threads;
            List<ProcessThread> threads = new List<ProcessThread>();
            foreach (ProcessThread thread in threadcoll) if (thread != null) threads.Add(thread);
            threads = threads.OrderByDescending(t => t.UserProcessorTime.Ticks).ToList();

            sb.AppendLine("\nAll process threads (" + threads.Count + "):");
            foreach (ProcessThread thread in threads)
            {
                if (thread == null) continue;
                sb.Append(thread.ThreadState + " ");
                sb.Append("tid" + thread.Id + " ");

                if (RuntimeEnv.OS != OS.Mac)
                {
#pragma warning disable CA1416
                    sb.Append(thread.StartTime);
#pragma warning restore CA1416
                }
                sb.Append(": P ");
                sb.Append(thread.CurrentPriority);
                sb.Append(": ");
                sb.Append(thread.ThreadState.ToString());
                sb.Append(": T ");
                sb.Append(thread.UserProcessorTime.ToString());
                sb.Append(": T Total ");
                sb.AppendLine(thread.TotalProcessorTime.ToString());
            }

            return sb.ToString();
        }

        public static void QueueTask(Action callback, string caller)
        {
            if (RuntimeEnv.DebugThreadPool)
            {
                Inst.Logger.VerboseDebug("QueueTask." + Environment.StackTrace);
            }

            ThreadPool.QueueUserWorkItem((_) =>
            {
                int key = Inst.MarkStarted(caller);
                try
                {
                    callback();
                }
                catch (OperationCanceledException) { /* silence! */ }
                catch (Exception e)
                {
                    Inst.Logger.Warning("QueueTask: " + caller + " threw an exception!");
                    Inst.Logger.Warning(e);
                }
                Inst.MarkEnded(key);
            });
        }

        public static void QueueTask(Func<Task> callback, string caller)
        {
            if (RuntimeEnv.DebugThreadPool)
            {
                Inst.Logger.VerboseDebug("QueueTask." + Environment.StackTrace);
            }

            ThreadPool.QueueUserWorkItem(async void (_) =>
            {
                int key = Inst.MarkStarted(caller);
                try
                {
                    await callback();
                }
                catch (OperationCanceledException) { /* silence! */ }
                catch (Exception e)
                {
                    Inst.Logger.Warning("QueueTask: " + caller + " threw an exception!");
                    Inst.Logger.Warning(e);
                }
                Inst.MarkEnded(key);
            });
        }

        [Obsolete("Use QueueTask instead.")]
        public static void QueueLongDurationTask(Action callback, string caller)
        {
            QueueTask(callback, caller);
        }

        [Obsolete("Use QueueTask with the caller parameter instead.")]
        public static void QueueTask(Action callback)
        {
            QueueTask(callback, "Unknown");
        }

        [Obsolete("Use QueueTask with the caller parameter instead.")]
        public static void QueueLongDurationTask(Action callback)
        {
            QueueTask(callback, "Unknown");
        }

        /// <summary>
        /// Use this to create any dedicated thread (by default, IsBackground is true, but that can be changed by calling code)
        /// <br/>This records the thread in the list of DedicatedThreads we maintain here, for stats purposes
        /// </summary>
        /// <param name="starter"></param>
        /// <param name="name"></param>
        /// <returns></returns>
        public static Thread CreateDedicatedThread(ThreadStart starter, string name)
        {
            Thread thread = new Thread(starter);
            thread.IsBackground = true;
            thread.Name = name;
            int key = Interlocked.Increment(ref Inst.dedicatedCounter) - 1;
            Inst.DedicatedThreads[key] = thread;
            return thread;
        }

        public void Dispose()
        {
            RunningTasks.Clear();
            DedicatedThreads.Clear();
            Interlocked.Exchange(ref keyCounter, 0);
            Interlocked.Exchange(ref dedicatedCounter, 0);
        }
    }

    public static class ThreadExtensions
    {
        public static void TryStart(this Thread t)
        {
            if (!t.IsAlive) t.Start();
        }
    }
}
