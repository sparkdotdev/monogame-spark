// MonoGame - Copyright (C) MonoGame Foundation, Inc
// This file is subject to the terms and conditions defined in
// file 'LICENSE.txt', which is part of this source code package.

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Microsoft.Xna.Framework
{
    /// <summary>
    /// Reads the desktop scale of an X11 session, including XWayland, where windows are measured in
    /// pixels and SDL 2 does not report the scale. libX11 is loaded at run time and the reader opens its
    /// own display connection, so it never touches SDL's connection or event queue.
    /// </summary>
    /// <remarks>
    /// The scale is re-read when the root window's RESOURCE_MANAGER property or the XSETTINGS manager's
    /// _XSETTINGS_SETTINGS property changes, at most every 100 ms, and in any case once a second,
    /// which also notices a new XSETTINGS manager. All calls must come from the thread that runs the
    /// SDL event loop.
    /// </remarks>
    internal sealed unsafe class X11DisplayScale : IDisposable
    {
        private const string LibraryName = "libX11.so.6";
        private const int PropertyNotify = 28;
        private const int PropertyChangeMask = 1 << 22;

        // XEvent is a union padded to 24 longs.
        private const int EventLongs = 24;

        // Requested property length, in 32-bit units (1 MiB).
        private const int MaximumPropertyLength = 1 << 18;

        private const long EventCheckMilliseconds = 100;
        private const long RereadMilliseconds = 1000;

        [ThreadStatic]
        private static int _errorCount;

        private IntPtr _library;
        private IntPtr _display;
        private nuint _root;
        private nuint _resourceManagerAtom;
        private nuint _settingsSelectionAtom;
        private nuint _settingsAtom;
        private nuint _settingsOwner;
        private readonly string _gdkScale;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastCheck;
        private long _lastRead;
        private bool _dirty;

        private delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _xOpenDisplay;
        private delegate* unmanaged[Cdecl]<IntPtr, int> _xCloseDisplay;
        private delegate* unmanaged[Cdecl]<IntPtr, int> _xDefaultScreen;
        private delegate* unmanaged[Cdecl]<IntPtr, int, nuint> _xRootWindow;
        private delegate* unmanaged[Cdecl]<IntPtr, byte*, int, nuint> _xInternAtom;
        private delegate* unmanaged[Cdecl]<IntPtr, nuint, nuint> _xGetSelectionOwner;
        private delegate* unmanaged[Cdecl]<IntPtr, nuint, nint, int> _xSelectInput;
        private delegate* unmanaged[Cdecl]<IntPtr, nuint, nuint, nint, nint, int, nuint, nuint*, int*, nuint*, nuint*, byte**, int> _xGetWindowProperty;
        private delegate* unmanaged[Cdecl]<void*, int> _xFree;
        private delegate* unmanaged[Cdecl]<IntPtr, int> _xPending;
        private delegate* unmanaged[Cdecl]<IntPtr, nint*, int> _xNextEvent;
        private delegate* unmanaged[Cdecl]<IntPtr, int, int> _xSync;
        private delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _xSetErrorHandler;

        /// <summary>
        /// The quantized desktop scale, from 1 to 4.
        /// </summary>
        internal float Scale { get; private set; }

        private X11DisplayScale(IntPtr library)
        {
            _library = library;
            _gdkScale = Environment.GetEnvironmentVariable("GDK_SCALE");
            Scale = DisplayScaleMath.ResolveX11Scale(null, null, _gdkScale);

            if (!LoadFunctions())
                return;

            _display = _xOpenDisplay(IntPtr.Zero);
            if (_display == IntPtr.Zero)
                return;

            var screen = _xDefaultScreen(_display);
            _root = _xRootWindow(_display, screen);
            _resourceManagerAtom = InternAtom("RESOURCE_MANAGER");
            _settingsSelectionAtom = InternAtom("_XSETTINGS_S" + screen);
            _settingsAtom = InternAtom("_XSETTINGS_SETTINGS");

            // Property changes on the root window cover RESOURCE_MANAGER, which xrdb rewrites.
            _xSelectInput(_display, _root, PropertyChangeMask);

            Read();
            _lastRead = _clock.ElapsedMilliseconds;
        }

        /// <summary>
        /// Opens a reader on the display named by the DISPLAY environment variable. Returns null when
        /// libX11 or the display is unavailable.
        /// </summary>
        internal static X11DisplayScale TryCreate()
        {
            IntPtr library;
            if (!NativeLibrary.TryLoad(LibraryName, out library))
                return null;

            var reader = new X11DisplayScale(library);
            if (reader._display != IntPtr.Zero)
                return reader;

            reader.Dispose();
            return null;
        }

        /// <summary>
        /// Re-reads the scale if a watched property changed or the periodic re-read is due.
        /// </summary>
        /// <param name="force">Re-read now, for example after the window regained focus.</param>
        internal void Poll(bool force)
        {
            if (_display == IntPtr.Zero)
                return;

            var now = _clock.ElapsedMilliseconds;
            if (!force && now - _lastCheck < EventCheckMilliseconds)
                return;

            _lastCheck = now;

            var xevent = stackalloc nint[EventLongs];
            while (_xPending(_display) > 0)
            {
                _xNextEvent(_display, xevent);

                // XPropertyEvent: type, serial, send_event, display, window, atom, ...
                if (*(int*)xevent != PropertyNotify)
                    continue;

                var window = (nuint)xevent[4];
                var atom = (nuint)xevent[5];
                if ((window == _root && atom == _resourceManagerAtom) ||
                    (window == _settingsOwner && atom == _settingsAtom))
                {
                    _dirty = true;
                }
            }

            if (force || _dirty || now - _lastRead >= RereadMilliseconds)
            {
                _dirty = false;
                _lastRead = now;
                Read();
            }
        }

        private void Read()
        {
            string resources = null;
            byte[] settings = null;

            // The XSETTINGS manager can exit between our requests. Xlib's default error handler would end
            // the process, so collect errors with a private handler while the requests run.
            _errorCount = 0;
            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> handler = &OnError;
            var previous = _xSetErrorHandler((IntPtr)(void*)handler);
            try
            {
                var resourceBytes = ReadProperty(_root, _resourceManagerAtom);
                if (resourceBytes != null)
                    resources = Encoding.UTF8.GetString(resourceBytes);

                var owner = _xGetSelectionOwner(_display, _settingsSelectionAtom);
                if (owner != 0)
                {
                    if (owner != _settingsOwner)
                        _xSelectInput(_display, owner, PropertyChangeMask);

                    settings = ReadProperty(owner, _settingsAtom);
                }

                _settingsOwner = owner;

                // Receive any error caused by the requests above before the previous handler returns.
                _xSync(_display, 0);
            }
            finally
            {
                _xSetErrorHandler(previous);
            }

            if (_errorCount != 0)
            {
                settings = null;
                _settingsOwner = 0;
            }

            Scale = DisplayScaleMath.ResolveX11Scale(resources, settings, _gdkScale);
        }

        private byte[] ReadProperty(nuint window, nuint property)
        {
            nuint actualType;
            int actualFormat;
            nuint itemCount;
            nuint bytesAfter;
            byte* data = null;

            var status = _xGetWindowProperty(_display, window, property, 0, MaximumPropertyLength, 0, 0,
                &actualType, &actualFormat, &itemCount, &bytesAfter, &data);

            try
            {
                if (status != 0 || data == null || actualFormat != 8 || itemCount == 0)
                    return null;

                var result = new byte[(int)Math.Min((ulong)itemCount, (ulong)MaximumPropertyLength * 4)];
                Marshal.Copy((IntPtr)data, result, 0, result.Length);
                return result;
            }
            finally
            {
                if (data != null)
                    _xFree(data);
            }
        }

        private nuint InternAtom(string name)
        {
            var bytes = Encoding.ASCII.GetBytes(name + "\0");
            fixed (byte* pointer = bytes)
                return _xInternAtom(_display, pointer, 0);
        }

        private bool LoadFunctions()
        {
            IntPtr openDisplay, closeDisplay, defaultScreen, rootWindow, internAtom, getSelectionOwner,
                selectInput, getWindowProperty, free, pending, nextEvent, sync, setErrorHandler;

            if (!NativeLibrary.TryGetExport(_library, "XOpenDisplay", out openDisplay) ||
                !NativeLibrary.TryGetExport(_library, "XCloseDisplay", out closeDisplay) ||
                !NativeLibrary.TryGetExport(_library, "XDefaultScreen", out defaultScreen) ||
                !NativeLibrary.TryGetExport(_library, "XRootWindow", out rootWindow) ||
                !NativeLibrary.TryGetExport(_library, "XInternAtom", out internAtom) ||
                !NativeLibrary.TryGetExport(_library, "XGetSelectionOwner", out getSelectionOwner) ||
                !NativeLibrary.TryGetExport(_library, "XSelectInput", out selectInput) ||
                !NativeLibrary.TryGetExport(_library, "XGetWindowProperty", out getWindowProperty) ||
                !NativeLibrary.TryGetExport(_library, "XFree", out free) ||
                !NativeLibrary.TryGetExport(_library, "XPending", out pending) ||
                !NativeLibrary.TryGetExport(_library, "XNextEvent", out nextEvent) ||
                !NativeLibrary.TryGetExport(_library, "XSync", out sync) ||
                !NativeLibrary.TryGetExport(_library, "XSetErrorHandler", out setErrorHandler))
            {
                return false;
            }

            _xOpenDisplay = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)openDisplay;
            _xCloseDisplay = (delegate* unmanaged[Cdecl]<IntPtr, int>)closeDisplay;
            _xDefaultScreen = (delegate* unmanaged[Cdecl]<IntPtr, int>)defaultScreen;
            _xRootWindow = (delegate* unmanaged[Cdecl]<IntPtr, int, nuint>)rootWindow;
            _xInternAtom = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int, nuint>)internAtom;
            _xGetSelectionOwner = (delegate* unmanaged[Cdecl]<IntPtr, nuint, nuint>)getSelectionOwner;
            _xSelectInput = (delegate* unmanaged[Cdecl]<IntPtr, nuint, nint, int>)selectInput;
            _xGetWindowProperty = (delegate* unmanaged[Cdecl]<IntPtr, nuint, nuint, nint, nint, int, nuint, nuint*, int*, nuint*, nuint*, byte**, int>)getWindowProperty;
            _xFree = (delegate* unmanaged[Cdecl]<void*, int>)free;
            _xPending = (delegate* unmanaged[Cdecl]<IntPtr, int>)pending;
            _xNextEvent = (delegate* unmanaged[Cdecl]<IntPtr, nint*, int>)nextEvent;
            _xSync = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)sync;
            _xSetErrorHandler = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)setErrorHandler;
            return true;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static int OnError(IntPtr display, IntPtr errorEvent)
        {
            _errorCount++;
            return 0;
        }

        public void Dispose()
        {
            if (_display != IntPtr.Zero)
            {
                _xCloseDisplay(_display);
                _display = IntPtr.Zero;
            }

            if (_library != IntPtr.Zero)
            {
                NativeLibrary.Free(_library);
                _library = IntPtr.Zero;
            }
        }
    }
}
