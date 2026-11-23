using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Windows 10 (1809) and 11: the Global System Media Transport Controls,
    /// the same sessions the volume flyout and the lock screen show (Spotify,
    /// browsers, foobar2000, VLC...). It is a WinRT API, which Unity's Mono
    /// cannot call directly, so this talks to it through its ABI: activation
    /// with <c>RoGetActivationFactory</c>, then plain COM vtable calls by slot
    /// (the order of each interface's methods in Windows.Media.winmd).
    /// Asynchronous calls are waited on by polling their status, which suits
    /// the worker thread this runs on. No native plugin, nothing to build.
    /// </summary>
    public sealed class WindowsMediaSession : IExternalMediaSession
    {
        const string ManagerClass = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
        static readonly Guid IidManagerStatics = new Guid("2050C4EE-11A0-57DE-AED7-C97C70338245");
        static readonly Guid IidAsyncInfo = new Guid("00000036-0000-0000-C000-000000000046");

        // Vtable slots: IUnknown is 0-2, IInspectable 3-5, an interface's own methods start at 6.
        const int SlotQueryInterface = 0, SlotRelease = 2;
        const int StaticsRequestAsync = 6;
        const int ManagerGetCurrentSession = 6;
        const int SessionSourceAppUserModelId = 6, SessionTryGetMediaPropertiesAsync = 7, SessionGetPlaybackInfo = 9;
        const int SessionTrySkipNextAsync = 16, SessionTrySkipPreviousAsync = 17, SessionTryTogglePlayPauseAsync = 20;
        const int PropertiesTitle = 6, PropertiesArtist = 9;
        const int PlaybackInfoStatus = 7;
        const int AsyncInfoStatus = 7;
        const int AsyncOperationGetResults = 8;

        const int AsyncStarted = 0, AsyncCompleted = 1;
        const int RoInitMultithreaded = 1;
        static readonly TimeSpan AsyncTimeout = TimeSpan.FromSeconds(2);

        IntPtr m_Manager;

        public WindowsMediaSession()
        {
            try
            {
                // Called on the worker thread, which joins the multithreaded apartment; failing because it already has one is fine.
                RoInitialize(RoInitMultithreaded);
                IntPtr statics = ActivationFactory(ManagerClass, IidManagerStatics);
                try
                {
                    m_Manager = Await(CallPtr(statics, StaticsRequestAsync));
                }
                finally
                {
                    Release(statics);
                }

                if (m_Manager == IntPtr.Zero) Problem = "Windows did not hand over its media sessions.";
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is COMException || e is TimeoutException)
            {
                // Older than Windows 10 1809, or the API is blocked.
                Problem = "Windows media controls are not available (" + e.Message + ").";
                m_Manager = IntPtr.Zero;
            }
        }

        public string Name => "Windows media controls";

        public bool IsAvailable => m_Manager != IntPtr.Zero;

        public bool KnowsWhatIsPlaying => true;

        public string Problem { get; }

        public ExternalMediaInfo Poll()
        {
            if (m_Manager == IntPtr.Zero) return ExternalMediaInfo.Nothing;
            IntPtr session = CallPtr(m_Manager, ManagerGetCurrentSession);
            if (session == IntPtr.Zero) return ExternalMediaInfo.Nothing;
            try
            {
                string app = ExternalMediaInfo.FriendlyAppName(CallString(session, SessionSourceAppUserModelId));
                ExternalPlayback playback = ExternalPlayback.None;
                IntPtr info = CallPtr(session, SessionGetPlaybackInfo);
                if (info != IntPtr.Zero)
                {
                    try
                    {
                        playback = SystemMediaRules.FromWindows(CallInt(info, PlaybackInfoStatus));
                    }
                    finally
                    {
                        Release(info);
                    }
                }

                string title = null, artist = null;
                IntPtr properties = Await(CallPtr(session, SessionTryGetMediaPropertiesAsync));
                if (properties != IntPtr.Zero)
                {
                    try
                    {
                        title = CallString(properties, PropertiesTitle);
                        artist = CallString(properties, PropertiesArtist);
                    }
                    finally
                    {
                        Release(properties);
                    }
                }

                // A session the system still lists but that reports "closed" is still something to control.
                return new ExternalMediaInfo(playback == ExternalPlayback.None ? ExternalPlayback.Stopped : playback, title, artist, app);
            }
            catch (Exception e) when (e is COMException || e is TimeoutException)
            {
                // The app went away between the calls; the next poll sees the new current session.
                return ExternalMediaInfo.Nothing;
            }
            finally
            {
                Release(session);
            }
        }

        public void PlayPause() => Command(SessionTryTogglePlayPauseAsync);

        public void Next() => Command(SessionTrySkipNextAsync);

        public void Previous() => Command(SessionTrySkipPreviousAsync);

        void Command(int slot)
        {
            if (m_Manager == IntPtr.Zero) return;
            IntPtr session = CallPtr(m_Manager, ManagerGetCurrentSession);
            if (session == IntPtr.Zero) return;
            try
            {
                // IAsyncOperation<bool>: its result is a bool, not an interface, so wait for it and drop it.
                IntPtr operation = CallPtr(session, slot);
                if (operation != IntPtr.Zero)
                {
                    try
                    {
                        Wait(operation);
                    }
                    finally
                    {
                        Release(operation);
                    }
                }
            }
            catch (Exception e) when (e is COMException || e is TimeoutException)
            {
                // The app refused or went away: nothing to do.
            }
            finally
            {
                Release(session);
            }
        }

        public void Dispose()
        {
            Release(m_Manager);
            m_Manager = IntPtr.Zero;
        }

        // ------------------------------------------------------------------ WinRT ABI

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetPtrFn(IntPtr self, out IntPtr value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetIntFn(IntPtr self, out int value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int QueryInterfaceFn(IntPtr self, ref Guid iid, out IntPtr value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate uint ReleaseFn(IntPtr self);

        [DllImport("combase.dll")]
        static extern int RoInitialize(int type);

        [DllImport("combase.dll")]
        static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

        [DllImport("combase.dll")]
        static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll")]
        static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out int length);

        static T Method<T>(IntPtr self, int slot) where T : Delegate
        {
            IntPtr vtable = Marshal.ReadIntPtr(self);
            return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vtable, slot * IntPtr.Size));
        }

        static void Check(int hr)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }

        static IntPtr CallPtr(IntPtr self, int slot)
        {
            Check(Method<GetPtrFn>(self, slot)(self, out IntPtr value));
            return value;
        }

        static int CallInt(IntPtr self, int slot)
        {
            Check(Method<GetIntFn>(self, slot)(self, out int value));
            return value;
        }

        static string CallString(IntPtr self, int slot)
        {
            IntPtr hstring = CallPtr(self, slot);
            if (hstring == IntPtr.Zero) return null; // the empty string
            try
            {
                IntPtr buffer = WindowsGetStringRawBuffer(hstring, out int length);
                return buffer == IntPtr.Zero ? null : Marshal.PtrToStringUni(buffer, length);
            }
            finally
            {
                WindowsDeleteString(hstring);
            }
        }

        static void Release(IntPtr self)
        {
            if (self != IntPtr.Zero) Method<ReleaseFn>(self, SlotRelease)(self);
        }

        static IntPtr ActivationFactory(string className, Guid iid)
        {
            Check(WindowsCreateString(className, className.Length, out IntPtr hstring));
            try
            {
                Check(RoGetActivationFactory(hstring, ref iid, out IntPtr factory));
                return factory;
            }
            finally
            {
                WindowsDeleteString(hstring);
            }
        }

        /// <summary>Waits for an IAsyncOperation&lt;interface&gt; and returns its result (released by the caller); releases the operation.</summary>
        static IntPtr Await(IntPtr operation)
        {
            if (operation == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                Wait(operation);
                return CallPtr(operation, AsyncOperationGetResults);
            }
            finally
            {
                Release(operation);
            }
        }

        /// <summary>Polls IAsyncInfo.Status until the operation ends; throws if it failed or took too long.</summary>
        static void Wait(IntPtr operation)
        {
            Guid iid = IidAsyncInfo;
            Check(Method<QueryInterfaceFn>(operation, SlotQueryInterface)(operation, ref iid, out IntPtr info));
            try
            {
                var clock = Stopwatch.StartNew();
                while (true)
                {
                    int status = CallInt(info, AsyncInfoStatus);
                    if (status == AsyncCompleted) return;
                    if (status != AsyncStarted) throw new COMException("The media session refused the request.");
                    if (clock.Elapsed > AsyncTimeout) throw new TimeoutException("The media session did not answer.");
                    Thread.Sleep(clock.ElapsedMilliseconds < 50 ? 1 : 10);
                }
            }
            finally
            {
                Release(info);
            }
        }
    }
}
