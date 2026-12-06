// MonoGame - Copyright (C) MonoGame Foundation, Inc
// This file is subject to the terms and conditions defined in
// file 'LICENSE.txt', which is part of this source code package.

using System;
using System.IO;
using System.Reflection;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using MonoGame.Framework.Utilities;

namespace Microsoft.Xna.Framework
{
    internal class SdlGameWindow : GameWindow, IDisposable
    {
        public override bool AllowUserResizing
        {
            get { return !IsBorderless && _resizable; }
            set
            {
                var nonResizeableVersion = new Sdl.Version() { Major = 2, Minor = 0, Patch = 4 };

                if (Sdl.version > nonResizeableVersion)
                    Sdl.Window.SetResizable(_handle, value);
                else
                    throw new Exception("SDL " + nonResizeableVersion + " does not support changing resizable parameter of the window after it's already been created, please use a newer version of it.");

                _resizable = value;
            }
        }

        public override Rectangle ClientBounds
        {
            get
            {
                int x = 0, y = 0;
                Sdl.Window.GetPosition(Handle, out x, out y);
                return new Rectangle(x, y, _width, _height);
            }
        }

        public override Point Position
        {
            get
            {
                int x = 0, y = 0;

                if (!IsFullScreen)
                    Sdl.Window.GetPosition(Handle, out x, out y);

                return new Point(x, y);
            }
            set
            {
                Sdl.Window.SetPosition(Handle, value.X, value.Y);
                _wasMoved = true;
            }
        }

        public override DisplayOrientation CurrentOrientation
        {
            get { return DisplayOrientation.Default; }
        }

        public override IntPtr Handle
        {
            get { return _handle; }
        }

        public override string ScreenDeviceName
        {
            get { return _screenDeviceName; }
        }

        public override bool IsBorderless
        {
            get { return _borderless; }
            set
            {
                Sdl.Window.SetBordered(_handle, value ? 0 : 1);
                _borderless = value;
            }
        }

        public override float DisplayScale
        {
            get
            {
                if (!_highDpi)
                    return 1f;

                // Measure the current value, so that ClientSizeChanged handlers running before
                // DisplayScaleChanged already see the new scale.
                return _handle != IntPtr.Zero ? MeasureDisplayScale() : _displayScale;
            }
        }

        public override Point DrawableSize
        {
            get
            {
                if (_handle == IntPtr.Zero)
                    return new Point(_width, _height);

                int width, height;
                Sdl.GL.GetDrawableSize(_handle, out width, out height);
                return new Point(width, height);
            }
        }

        /// <summary>
        /// Whether this window opted in to display scaling when it was created. When it did, the back
        /// buffer follows the drawable size in pixels while the window size stays in window units.
        /// </summary>
        internal bool IsHighDpi
        {
            get { return _highDpi; }
        }

        public static GameWindow Instance;
        public uint? Id;
        public bool IsFullScreen;

        internal readonly Game _game;
        private IntPtr _handle, _icon;
        private bool _disposed;
        private bool _resizable, _borderless, _willBeFullScreen, _mouseVisible, _hardwareSwitch;
        private string _screenDeviceName;
        private int _width, _height;
        private bool _wasMoved, _supressMoved;
        private readonly bool _highDpi;
        private readonly bool _windowsPixelWindows;
        private readonly bool _wayland;
        private readonly bool _x11;
        private X11DisplayScale _x11Scale;
        private bool _readScaleNow;
        // The display scale last reported through DisplayScaleChanged.
        private float _displayScale = 1f;

        public SdlGameWindow(Game game, bool highDpi)
        {
            _game = game;
            _highDpi = highDpi;
            _screenDeviceName = "";

            // Without SDL's DPI scaling (disabled through the environment) Windows measures the window in
            // pixels, so the display scale comes from the monitor's DPI instead of the drawable.
            _windowsPixelWindows = highDpi && CurrentPlatform.OS == OS.Windows &&
                !IsHintEnabled(Sdl.GetHint("SDL_WINDOWS_DPI_SCALING"));
            var driver = highDpi ? Sdl.GetCurrentVideoDriver() : null;
            _wayland = driver == "wayland";

            // X11 windows are measured in pixels and SDL does not report the desktop scale, so read it
            // from the X server. Without libX11 or a display only GDK_SCALE remains.
            _x11 = driver == "x11";
            if (_x11)
            {
                _x11Scale = X11DisplayScale.TryCreate();
                _displayScale = _x11Scale != null
                    ? _x11Scale.Scale
                    : DisplayScaleMath.ResolveX11Scale(null, null, Environment.GetEnvironmentVariable("GDK_SCALE"));
            }

            Instance = this;

            _width = GraphicsDeviceManager.DefaultBackBufferWidth;
            _height = GraphicsDeviceManager.DefaultBackBufferHeight;

            Sdl.SetHint("SDL_VIDEO_MINIMIZE_ON_FOCUS_LOSS", "0");
            Sdl.SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");

            // when running NUnit tests entry assembly can be null
            var entryAssembly = Assembly.GetEntryAssembly();
            if (entryAssembly != null)
            {
                using (
                    var stream =
                        entryAssembly.GetManifestResourceStream(entryAssembly.GetName().Name + ".Icon.bmp") ??
                        entryAssembly.GetManifestResourceStream("Icon.bmp") ??
                        typeof(SdlGameWindow).Assembly.GetManifestResourceStream("MonoGame.bmp"))
                {
                    if (stream != null)
                        using (var br = new BinaryReader(stream))
                        {
                            try
                            {
                                var src = Sdl.RwFromMem(br.ReadBytes((int)stream.Length), (int)stream.Length);
                                _icon = Sdl.LoadBMP_RW(src, 1);
                            }
                            catch { }
                        }
                }
            }

            _handle = Sdl.Window.Create("", 0, 0,
                GraphicsDeviceManager.DefaultBackBufferWidth, GraphicsDeviceManager.DefaultBackBufferHeight,
                Sdl.Window.State.Hidden | Sdl.Window.State.FullscreenDesktop);
        }

        internal void CreateWindow()
        {
            var initflags =
                Sdl.Window.State.OpenGL |
                Sdl.Window.State.Hidden |
                Sdl.Window.State.InputFocus |
                Sdl.Window.State.MouseFocus;

            if (_highDpi)
                initflags |= Sdl.Window.State.AllowHighDPI;

            if (_handle != IntPtr.Zero)
                Sdl.Window.Destroy(_handle);

            var winx = Sdl.Window.PosCentered;
            var winy = Sdl.Window.PosCentered;

            // if we are on Linux, start on the current screen
            if (CurrentPlatform.OS == OS.Linux)
            {
                winx |= GetMouseDisplay();
                winy |= GetMouseDisplay();
            }

            _width = GraphicsDeviceManager.DefaultBackBufferWidth;
            _height = GraphicsDeviceManager.DefaultBackBufferHeight;

            _handle = Sdl.Window.Create(
                Title == null ? AssemblyHelper.GetDefaultWindowTitle() : Title,
                winx, winy, _width, _height, initflags
            );

            Id = Sdl.Window.GetWindowId(_handle);

            if (_icon != IntPtr.Zero)
                Sdl.Window.SetIcon(_handle, _icon);

            Sdl.Window.SetBordered(_handle, _borderless ? 0 : 1);
            Sdl.Window.SetResizable(_handle, _resizable);

            SetCursorVisible(_mouseVisible);

            if (_highDpi)
                _displayScale = MeasureDisplayScale();
        }

        ~SdlGameWindow()
        {
            Dispose(false);
        }

        private static int GetMouseDisplay()
        {
            var rect = new Sdl.Rectangle();

            int x, y;
            Sdl.Mouse.GetGlobalState(out x, out y);

            var displayCount = Sdl.Display.GetNumVideoDisplays();
            for (var i = 0; i < displayCount; i++)
            {
                Sdl.Display.GetBounds(i, out rect);

                if (x >= rect.X && x < rect.X + rect.Width &&
                    y >= rect.Y && y < rect.Y + rect.Height)
                {
                    return i;
                }
            }

            return 0;
        }

        public void SetCursorVisible(bool visible)
        {
            _mouseVisible = visible;
            Sdl.Mouse.ShowCursor(visible ? 1 : 0);
        }

        public override void BeginScreenDeviceChange(bool willBeFullScreen)
        {
            _willBeFullScreen = willBeFullScreen;
        }

        public override void EndScreenDeviceChange(string screenDeviceName, int clientWidth, int clientHeight)
        {
            _screenDeviceName = screenDeviceName;

            var prevBounds = ClientBounds;
            var displayIndex = Sdl.Window.GetDisplayIndex(Handle);

            Sdl.Rectangle displayRect;
            Sdl.Display.GetBounds(displayIndex, out displayRect);

            // fullcreen mode needs to change
            var fullScreenChanged = _willBeFullScreen != IsFullScreen;
            var hardwareSwitchChanged = _hardwareSwitch != _game.graphicsDeviceManager.HardwareModeSwitch;
            _hardwareSwitch = _game.graphicsDeviceManager.HardwareModeSwitch;

            // set fullscreen to windowed mode
            if (!_willBeFullScreen && fullScreenChanged)
                Sdl.Window.SetFullscreen(Handle, 0);

            // set fullscreen to desktop fullscreen
            if (_willBeFullScreen && !_hardwareSwitch && (fullScreenChanged || hardwareSwitchChanged))
                Sdl.Window.SetFullscreen(Handle, Sdl.Window.State.FullscreenDesktop);

            // If going to exclusive full-screen mode, force the window to minimize on focus loss (Windows only)
            if (CurrentPlatform.OS == OS.Windows)
            {
                Sdl.SetHint("SDL_VIDEO_MINIMIZE_ON_FOCUS_LOSS", _willBeFullScreen && _hardwareSwitch ? "1" : "0");
            }

            if (!_willBeFullScreen || _hardwareSwitch)
            {
                Sdl.Window.SetSize(Handle, clientWidth, clientHeight);
                _width = clientWidth;
                _height = clientHeight;
            }
            else
            {
                _width = displayRect.Width;
                _height = displayRect.Height;
            }

            // set fullscreen to hardware fullscreen
            if (_willBeFullScreen && _hardwareSwitch  && (fullScreenChanged || hardwareSwitchChanged))
                Sdl.Window.SetFullscreen(Handle, Sdl.Window.State.Fullscreen);

            int ignore, minx = 0, miny = 0;
            Sdl.Window.GetBorderSize(_handle, out miny, out minx, out ignore, out ignore);

            var centerX = Math.Max(prevBounds.X + ((prevBounds.Width - clientWidth) / 2), minx);
            var centerY = Math.Max(prevBounds.Y + ((prevBounds.Height - clientHeight) / 2), miny);

            if (IsFullScreen && !_willBeFullScreen)
            {
                // We need to get the display information again in case
                // the resolution of it was changed.
                Sdl.Display.GetBounds (displayIndex, out displayRect);

                // This centering only occurs when exiting fullscreen
                // so it should center the window on the current display.
                centerX = displayRect.X + displayRect.Width / 2 - clientWidth / 2;
                centerY = displayRect.Y + displayRect.Height / 2 - clientHeight / 2;
            }

            // If this window is resizable, there is a bug in SDL 2.0.4 where
            // after the window gets resized, window position information
            // becomes wrong (for me it always returned 10 8). Solution is
            // to not try and set the window position because it will be wrong.
            if ((Sdl.version > new Sdl.Version() { Major = 2, Minor = 0, Patch = 4 }  || !AllowUserResizing) && !_wasMoved)
                Sdl.Window.SetPosition(Handle, centerX, centerY);

            // The window was sized in window units; the back buffer covers its drawable in pixels.
            if (_highDpi)
                ApplyDrawableToBackBuffer();

            if (IsFullScreen != _willBeFullScreen)
                OnClientSizeChanged();

            IsFullScreen = _willBeFullScreen;

            _supressMoved = true;
        }

        internal void Moved()
        {
            if (_supressMoved)
            {
                _supressMoved = false;
                return;
            }

            _wasMoved = true;
        }

        public void ClientResize(int width, int height)
        {
            if (_highDpi)
            {
                ClientResizeHighDpi();
                return;
            }

            // SDL reports many resize events even if the Size didn't change.
            // Only call the code below if it actually changed.
            if (_game.GraphicsDevice.PresentationParameters.BackBufferWidth == width &&
                _game.GraphicsDevice.PresentationParameters.BackBufferHeight == height)
            {
                return;
            }

            _game.GraphicsDevice.PresentationParameters.BackBufferWidth = width;
            _game.GraphicsDevice.PresentationParameters.BackBufferHeight = height;
            _game.GraphicsDevice.Viewport = new Viewport(0, 0, width, height);
            _game.GraphicsDevice.ScissorRectangle = new Rectangle(0, 0, width, height);

            Sdl.Window.GetSize(Handle, out _width, out _height);

            OnClientSizeChanged();
        }

        private void ClientResizeHighDpi()
        {
            // Read the size back from SDL instead of trusting the event: SDL sends size events with the
            // window size unchanged, or zero, when only the pixel density changed.
            int width, height;
            Sdl.Window.GetSize(Handle, out width, out height);

            var windowChanged = false;
            if (width > 0 && height > 0 && (width != _width || height != _height))
            {
                _width = width;
                _height = height;
                windowChanged = true;
            }

            if (ApplyDrawableToBackBuffer() || windowChanged)
                OnClientSizeChanged();
        }

        /// <summary>
        /// Keeps the back buffer on the drawable and raises <see cref="GameWindow.DisplayScaleChanged"/>
        /// when the display scale changed. The event loop calls this once per frame for high-DPI windows,
        /// because the drawable can change without a change of the window size in window units, for
        /// example when the window moves to a display with another scale.
        /// </summary>
        internal void PollDisplayMetrics()
        {
            if (!_highDpi || _handle == IntPtr.Zero)
                return;

            if (_x11Scale != null)
            {
                _x11Scale.Poll(_readScaleNow);
                _readScaleNow = false;
            }

            if (ApplyDrawableToBackBuffer())
                OnClientSizeChanged();

            var scale = MeasureDisplayScale();
            if (scale != _displayScale)
            {
                _displayScale = scale;
                OnDisplayScaleChanged();
            }
        }

        /// <summary>
        /// Asks the next <see cref="PollDisplayMetrics"/> to re-read a desktop scale that is not tracked
        /// through the drawable, for example after the window regained focus.
        /// </summary>
        internal void RequestDisplayScaleRead()
        {
            _readScaleNow = true;
        }

        /// <summary>
        /// Sizes the back buffer, the viewport and the scissor rectangle to the drawable.
        /// Returns true when the back buffer changed.
        /// </summary>
        private bool ApplyDrawableToBackBuffer()
        {
            var device = CurrentGraphicsDevice();
            if (device == null || _handle == IntPtr.Zero)
                return false;

            // A minimized window can report an empty drawable; keep the last back buffer.
            if ((Sdl.Window.GetWindowFlags(_handle) & Sdl.Window.State.Minimized) != 0)
                return false;

            int width, height;
            Sdl.GL.GetDrawableSize(_handle, out width, out height);
            if (width <= 0 || height <= 0)
                return false;

            var parameters = device.PresentationParameters;
            if (parameters.BackBufferWidth == width && parameters.BackBufferHeight == height)
                return false;

            parameters.BackBufferWidth = width;
            parameters.BackBufferHeight = height;
            device.Viewport = new Viewport(0, 0, width, height);
            device.ScissorRectangle = new Rectangle(0, 0, width, height);
            return true;
        }

        /// <summary>
        /// Converts a mouse position relative to the window, in window units, to back-buffer pixels.
        /// </summary>
        /// <param name="x">The position from the global pointer position minus the window position.</param>
        /// <param name="y">The position from the global pointer position minus the window position.</param>
        internal Point MouseToBackBuffer(int x, int y)
        {
            var window = WindowSize();
            var backBuffer = BackBufferSize();
            var scaled = backBuffer.X != window.X || backBuffer.Y != window.Y;

            // Wayland has no global pointer position, and SDL places a Wayland window at the origin of its
            // display, so use the position relative to the window there. Elsewhere use it while the pointer
            // is over this window, because it is rounded once instead of twice.
            if (_wayland || (scaled && Sdl.Mouse.GetFocus() == _handle))
                Sdl.Mouse.GetState(out x, out y);

            if (!scaled)
                return new Point(x, y);

            return new Point(
                DisplayScaleMath.ScaleCoordinate(x, window.X, backBuffer.X),
                DisplayScaleMath.ScaleCoordinate(y, window.Y, backBuffer.Y));
        }

        /// <summary>
        /// Converts a position in back-buffer pixels to window units relative to the window.
        /// </summary>
        internal Point BackBufferToWindow(int x, int y)
        {
            var window = WindowSize();
            var backBuffer = BackBufferSize();
            return new Point(
                DisplayScaleMath.ScaleCoordinate(x, backBuffer.X, window.X),
                DisplayScaleMath.ScaleCoordinate(y, backBuffer.Y, window.Y));
        }

        /// <summary>
        /// The window size SDL measures pointer positions against. While a fullscreen change completes it
        /// can be ahead of <see cref="ClientBounds"/>, which follows the size events.
        /// </summary>
        private Point WindowSize()
        {
            if (_handle != IntPtr.Zero)
            {
                int width, height;
                Sdl.Window.GetSize(_handle, out width, out height);
                if (width > 0 && height > 0)
                    return new Point(width, height);
            }

            return new Point(_width, _height);
        }

        private Point BackBufferSize()
        {
            var device = CurrentGraphicsDevice();
            if (device == null)
                return DrawableSize;

            var parameters = device.PresentationParameters;
            return new Point(parameters.BackBufferWidth, parameters.BackBufferHeight);
        }

        private GraphicsDevice CurrentGraphicsDevice()
        {
            // Game.GraphicsDevice throws when no graphics device service is registered.
            var service = _game.Services.GetService(typeof(IGraphicsDeviceService)) as IGraphicsDeviceService;
            return service != null ? service.GraphicsDevice : null;
        }

        private static bool IsHintEnabled(string value)
        {
            // Matches SDL_GetHintBoolean with a default of false.
            return !string.IsNullOrEmpty(value) && value != "0" &&
                !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
        }

        private float MeasureDisplayScale()
        {
            if (_x11)
                return _x11Scale != null ? _x11Scale.Scale : _displayScale;

            if (_windowsPixelWindows)
            {
                float dpi;
                var displayIndex = Sdl.Window.GetDisplayIndex(_handle);
                return displayIndex >= 0 && Sdl.Display.TryGetHorizontalDpi(displayIndex, out dpi)
                    ? DisplayScaleMath.QuantizeDesktopScale(dpi / DisplayScaleMath.ReferenceDpi)
                    : _displayScale;
            }

            int width, height, drawableWidth, drawableHeight;
            Sdl.Window.GetSize(_handle, out width, out height);
            Sdl.GL.GetDrawableSize(_handle, out drawableWidth, out drawableHeight);

            var scale = DisplayScaleMath.PointWindowScale(width, height, drawableWidth, drawableHeight);
            return scale > 0 ? scale : _displayScale;
        }

        protected internal override void SetSupportedOrientations(DisplayOrientation orientations)
        {
            // Nothing to do here
        }

        protected override void SetTitle(string title)
        {
            Sdl.Window.SetTitle(_handle, title);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
                return;

            Sdl.Window.Destroy(_handle);
            _handle = IntPtr.Zero;

            if (_icon != IntPtr.Zero)
                Sdl.FreeSurface(_icon);

            // The X connection belongs to the event loop thread; leave it to process exit otherwise.
            if (disposing && _x11Scale != null)
            {
                _x11Scale.Dispose();
                _x11Scale = null;
            }

            _disposed = true;
        }
    }
}
