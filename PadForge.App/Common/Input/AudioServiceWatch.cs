using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Hears the audio services start: AudioEndpointBuilder, which keeps the
    /// endpoint list that Core Audio's endpoint notices
    /// (IMMDeviceEnumerator::RegisterEndpointNotificationCallback) report
    /// from, and Audiosrv. Microsoft's IMMNotificationClient reference says
    /// nothing of what a restart of either does to a registration, so the
    /// microphone list registers again and walks once each time one of them
    /// enters the running state after it was seen stopped.
    ///
    /// <para>The notice is NotifyServiceStatusChangeW. Its reference: "the
    /// system invokes the specified callback function as an asynchronous
    /// procedure call (APC) queued to the calling thread. The calling thread
    /// must enter an alertable wait", "If the service is already in any of
    /// the requested states when NotifyServiceStatusChange is called, the
    /// callback function is queued immediately", and "After the callback
    /// function is invoked, the caller must call NotifyServiceStatusChange
    /// to receive additional notifications", which is not safe from inside
    /// the callback. So one thread arms a notice of the running and stopped
    /// states for each service, parks in an alertable wait on its stop
    /// event, takes each callback as a mark, and arms that service again
    /// after the wait returns. The first callback of each service is the
    /// state it was in when the watch began. A running state that follows a
    /// stopped one is a restart. Closing the service handles cancels the
    /// notices ("After CloseServiceHandle succeeds, no more notification
    /// APCs will be queued").</para>
    /// </summary>
    internal sealed class AudioServiceWatch : IDisposable
    {
        /// <summary>The services watched, in the order of their slots.</summary>
        internal static readonly string[] Services = { "AudioEndpointBuilder", "Audiosrv" };

        /// <summary>Test seam: set by the test assembly for the life of its
        /// process. The watch then opens no service and starts no thread.
        /// False in production, where nothing sets it.</summary>
        internal static bool OffLimitsForTest;

        private const uint SERVICE_NOTIFY_STOPPED = 0x00000001;
        private const uint SERVICE_NOTIFY_RUNNING = 0x00000008;
        private const uint SERVICE_NOTIFY_STATUS_CHANGE = 2;
        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const uint WAIT_IO_COMPLETION = 0x000000C0;
        private const uint INFINITE = 0xFFFFFFFF;

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS_PROCESS
        {
            public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode,
                dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint, dwProcessId, dwServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_NOTIFY_2W
        {
            public uint dwVersion;
            public IntPtr pfnNotifyCallback;
            public IntPtr pContext;
            public uint dwNotificationStatus;
            public SERVICE_STATUS_PROCESS ServiceStatus;
            public uint dwNotificationTriggered;
            public IntPtr pszServiceNames;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void NotifyCallback(IntPtr parameter);

        [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenSCManager(string machine, string database, uint access);

        [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenService(IntPtr manager, string name, uint access);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);

        [DllImport("advapi32.dll", EntryPoint = "NotifyServiceStatusChangeW")]
        private static extern uint NotifyServiceStatusChange(IntPtr service, uint mask, IntPtr notify);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObjectEx(IntPtr handle, uint milliseconds, bool alertable);

        /// <summary>Each service's last state from its notices, and which
        /// notice a restart is: a running state after a stopped one. Kept
        /// apart from the thread so the rule is testable. The watch's thread
        /// alone calls it.</summary>
        internal sealed class Marks
        {
            private const int Unknown = 0, Running = 1, Stopped = 2;
            private readonly int[] _last;
            private readonly bool[] _rearm;

            internal Marks(int slots)
            {
                _last = new int[slots];
                _rearm = new bool[slots];
            }

            /// <summary>A notice of <paramref name="slot"/> came, of the
            /// running state or not. True when it is a restart.</summary>
            internal bool Note(int slot, bool running)
            {
                _rearm[slot] = true;
                bool restart = running && _last[slot] == Stopped;
                _last[slot] = running ? Running : Stopped;
                return restart;
            }

            /// <summary>Whether the slot's notice came since it was armed, so
            /// it is armed again.</summary>
            internal bool TakeRearm(int slot)
            {
                if (!_rearm[slot]) return false;
                _rearm[slot] = false;
                return true;
            }
        }

        private readonly Action _restarted;
        private readonly Marks _marks = new(Services.Length);
        private readonly ManualResetEvent _stop = new(false);
        private readonly NotifyCallback _callback;
        private Thread _thread;
        private int _disposed;

        /// <param name="restarted">Called on the watch's thread when a watched
        /// service enters the running state again. It must not block.</param>
        private AudioServiceWatch(Action restarted)
        {
            _restarted = restarted;
            _callback = OnNotify;
        }

        /// <summary>A running watch, or null when one cannot start: the test
        /// host, or a service control manager that refuses.</summary>
        internal static AudioServiceWatch TryStart(Action restarted)
        {
            if (OffLimitsForTest) return null;
            var watch = new AudioServiceWatch(restarted);
            var ready = new ManualResetEventSlim(false);
            bool armed = false;
            watch._thread = new Thread(() => watch.Run(ok => { armed = ok; ready.Set(); }))
            {
                IsBackground = true,
                Name = "PadForge audio services",
            };
            watch._thread.Start();
            ready.Wait();
            ready.Dispose();
            if (armed) return watch;
            watch.Dispose();
            return null;
        }

        private void OnNotify(IntPtr parameter)
        {
            // Inside the APC: a mark and the caller's non-blocking notice
            // only, since the service calls may wait alertably.
            int slot;
            bool running;
            try
            {
                var notify = Marshal.PtrToStructure<SERVICE_NOTIFY_2W>(parameter);
                slot = (int)notify.pContext;
                running = (notify.dwNotificationTriggered & SERVICE_NOTIFY_RUNNING) != 0;
            }
            catch { return; }
            if (slot < 0 || slot >= Services.Length) return;
            if (_marks.Note(slot, running))
            {
                try { _restarted?.Invoke(); } catch { }
            }
        }

        private void Run(Action<bool> started)
        {
            IntPtr manager = IntPtr.Zero;
            var services = new IntPtr[Services.Length];
            var buffers = new IntPtr[Services.Length];
            IntPtr callback = Marshal.GetFunctionPointerForDelegate(_callback);
            bool reported = false;
            try
            {
                manager = OpenSCManager(null, null, SC_MANAGER_CONNECT);
                if (manager == IntPtr.Zero) return;
                int armedAny = 0;
                for (int i = 0; i < Services.Length; i++)
                {
                    services[i] = OpenService(manager, Services[i], SERVICE_QUERY_STATUS);
                    if (services[i] == IntPtr.Zero) continue;
                    buffers[i] = Marshal.AllocHGlobal(Marshal.SizeOf<SERVICE_NOTIFY_2W>());
                    if (Arm(services[i], buffers[i], i, callback)) armedAny++;
                }
                reported = true;
                started(armedAny > 0);
                if (armedAny == 0) return;
                while (Volatile.Read(ref _disposed) == 0)
                {
                    uint result = WaitForSingleObjectEx(_stop.SafeWaitHandle.DangerousGetHandle(), INFINITE, true);
                    if (result != WAIT_IO_COMPLETION) break;
                    for (int i = 0; i < Services.Length; i++)
                        if (services[i] != IntPtr.Zero && _marks.TakeRearm(i))
                            Arm(services[i], buffers[i], i, callback);
                }
            }
            catch { }
            finally
            {
                if (!reported) started(false);
                for (int i = 0; i < Services.Length; i++)
                    if (services[i] != IntPtr.Zero) CloseServiceHandle(services[i]);
                if (manager != IntPtr.Zero) CloseServiceHandle(manager);
                // After CloseServiceHandle no notice is queued, and this thread
                // takes no APC once it leaves, so the buffers go.
                for (int i = 0; i < Services.Length; i++)
                    if (buffers[i] != IntPtr.Zero) Marshal.FreeHGlobal(buffers[i]);
                GC.KeepAlive(_callback);
            }
        }

        private static bool Arm(IntPtr service, IntPtr buffer, int slot, IntPtr callback)
        {
            var notify = new SERVICE_NOTIFY_2W
            {
                dwVersion = SERVICE_NOTIFY_STATUS_CHANGE,
                pfnNotifyCallback = callback,
                pContext = (IntPtr)slot,
            };
            Marshal.StructureToPtr(notify, buffer, false);
            return NotifyServiceStatusChange(service, SERVICE_NOTIFY_RUNNING | SERVICE_NOTIFY_STOPPED, buffer) == 0;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _stop.Set(); } catch { }
            try { _thread?.Join(2000); } catch { }
            _stop.Dispose();
        }
    }
}
