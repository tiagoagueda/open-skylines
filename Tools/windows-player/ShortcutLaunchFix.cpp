// Entry point of the OpenSkylines Windows player executable (issue #1).
//
// Unity's stock OpenSkylines.exe hangs before its window opens when it is
// started from a shortcut (.lnk). Windows then starts the process with
// STARTF_TITLEISLINKNAME and the shortcut's path as the startup title. While
// Unity initialises input it activates the WinRT class
// Windows.Gaming.UI.GameBar; the static initialiser of
// Windows.Gaming.UI.GameBar.dll looks up the app behind that shortcut through
// the shell, which queues work to a shell thread pool and waits for it while
// still holding the loader lock. The new pool thread cannot start without the
// loader lock, so the main thread waits forever.
//
// This file wraps Unity's own player entry point (Unity's
// WindowsPlayer/Main.cpp, compiled with wWinMain renamed to
// UnityWindowsPlayerMain) and clears STARTF_TITLEISLINKNAME before Unity
// starts. The shortcut title is only a hint for the shell; the game does not
// use it.
//
// Assets/OpenSkylines/Editor/WindowsPlayerExecutable.cs compiles this file
// after every Windows player build and swaps it in for Unity's executable.

#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#include <winternl.h>

extern "C" int WINAPI UnityWindowsPlayerMain(HINSTANCE hInstance, HINSTANCE hPrevInstance, LPWSTR lpCmdLine, int nShowCmd);

namespace
{
    // RTL_USER_PROCESS_PARAMETERS::WindowFlags on x64, which GetStartupInfoW
    // reports as STARTUPINFOW::dwFlags.
    constexpr size_t WindowFlagsOffset = 0xA4;

    void ForgetShortcutTitle()
    {
        STARTUPINFOW startup = {};
        startup.cb = sizeof(startup);
        GetStartupInfoW(&startup);
        if ((startup.dwFlags & STARTF_TITLEISLINKNAME) == 0)
        {
            return;
        }

        auto parameters = reinterpret_cast<BYTE*>(NtCurrentTeb()->ProcessEnvironmentBlock->ProcessParameters);
        auto windowFlags = reinterpret_cast<ULONG*>(parameters + WindowFlagsOffset);
        // Only write where the layout is the one expected.
        if (*windowFlags == startup.dwFlags)
        {
            *windowFlags &= ~static_cast<ULONG>(STARTF_TITLEISLINKNAME);
        }
    }
}

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE hPrevInstance, LPWSTR lpCmdLine, int nShowCmd)
{
    ForgetShortcutTitle();
    return UnityWindowsPlayerMain(hInstance, hPrevInstance, lpCmdLine, nShowCmd);
}
