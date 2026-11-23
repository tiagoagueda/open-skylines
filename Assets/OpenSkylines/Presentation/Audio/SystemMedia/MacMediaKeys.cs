using System;
using System.Runtime.InteropServices;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// macOS: presses the play/pause, next and previous media keys, as the
    /// keyboard's own keys would, so the app that owns "Now Playing" (Music,
    /// Spotify, a browser) reacts. Nothing is known about what plays: the
    /// system-wide now-playing information is the private MediaRemote
    /// framework, which Apple closed to third-party apps in macOS 15.4, so it
    /// is not used. macOS asks the player once to allow the game under
    /// Privacy &amp; Security, Accessibility; until then the keys do nothing.
    /// </summary>
    public sealed class MacMediaKeys : IExternalMediaSession
    {
        const string ObjC = "/usr/lib/libobjc.A.dylib";
        const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

        // NX_KEYTYPE_* from IOKit's ev_keymap.h.
        const int KeyPlay = 16, KeyNext = 17, KeyPrevious = 18;
        const ulong NsEventTypeSystemDefined = 14;
        const short SubtypeAuxControlButtons = 8;
        const int HidEventTap = 0;

        public string Name => "media keys";

        public bool IsAvailable => true;

        public bool KnowsWhatIsPlaying => false;

        public string Problem => null;

        public ExternalMediaInfo Poll() => ExternalMediaInfo.Nothing;

        public void PlayPause() => Press(KeyPlay);

        public void Next() => Press(KeyNext);

        public void Previous() => Press(KeyPrevious);

        public void Dispose()
        {
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CGPoint
        {
            public double X, Y;
        }

        [DllImport(ObjC)]
        static extern IntPtr objc_getClass(string name);

        [DllImport(ObjC)]
        static extern IntPtr sel_registerName(string name);

        [DllImport(ObjC)]
        static extern IntPtr objc_autoreleasePoolPush();

        [DllImport(ObjC)]
        static extern void objc_autoreleasePoolPop(IntPtr pool);

        // +[NSEvent otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:]
        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        static extern IntPtr OtherEvent(IntPtr cls, IntPtr selector, ulong type, CGPoint location, ulong modifierFlags,
            double timestamp, long windowNumber, IntPtr context, short subtype, long data1, long data2);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        static extern IntPtr Send(IntPtr receiver, IntPtr selector);

        [DllImport(ApplicationServices)]
        static extern void CGEventPost(int tap, IntPtr cgEvent);

        static void Press(int key)
        {
            try
            {
                // Called from a worker thread, which has no autorelease pool of its own.
                IntPtr pool = objc_autoreleasePoolPush();
                try
                {
                    Post(key, true);
                    Post(key, false);
                }
                finally
                {
                    objc_autoreleasePoolPop(pool);
                }
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                // Not macOS after all.
            }
        }

        static void Post(int key, bool down)
        {
            int state = down ? 0xA : 0xB;
            IntPtr nsEvent = OtherEvent(objc_getClass("NSEvent"),
                sel_registerName("otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:"),
                NsEventTypeSystemDefined, default, (ulong)(state << 8), 0, 0, IntPtr.Zero, SubtypeAuxControlButtons,
                (key << 16) | (state << 8), -1);
            if (nsEvent == IntPtr.Zero) return;
            IntPtr cgEvent = Send(nsEvent, sel_registerName("CGEvent"));
            if (cgEvent != IntPtr.Zero) CGEventPost(HidEventTap, cgEvent);
        }
    }
}
