# Spark patches

This branch carries a small series of patches on top of an upstream MonoGame release. The patches are
kept in this fork and are not intended for upstream submission. MonoGame and these patches are licensed
under the Microsoft Public License (see [LICENSE.txt](LICENSE.txt)).

| | |
|---|---|
| Upstream base | `v3.8.6.1` (commit `76ed1c2`) |
| Branch | `spark/3.8.6-hq-042` |
| Affected platform | DesktopGL, iOS, Android and tvOS; each patch below says which. |

## Opt-in display scaling (high DPI) for DesktopGL

Stock DesktopGL creates its SDL window without `SDL_WINDOW_ALLOW_HIGHDPI`. On a Retina Mac, under a scaled
Wayland compositor or on a scaled Windows display, the game therefore renders at the window size in points
and the system stretches it, and X11 offers no way to discover the desktop scale. These patches add an
opt-in mode in which the back buffer always covers every pixel the window presents, and in which the game
can query the display scale on every backend.

**Nothing changes unless the switch is on.** With the switch off, no SDL hint is set, the window flags,
window sizing, back buffer, mouse positions and events are those of the upstream release, and
`DisplayScale` is 1.

### Turning it on

Either set the environment variable before the process starts:

```sh
MONOGAME_ENABLE_HIGHDPI=1   # "1" or "true" (any case); anything else is off
```

The name matches the one used by the upstream draft pull request #9462, so a launcher written for either
works with both. Or set the property in code before the `Game` is constructed:

```csharp
GameWindow.AllowHighDpi = true;
using var game = new MyGame();
game.Run();
```

A value set in code takes precedence over the environment variable. The switch is read once, when the
platform is created; changing it later does not affect an existing window.

### Public API

All members are on `Microsoft.Xna.Framework.GameWindow`:

```csharp
public static bool AllowHighDpi { get; set; }

public virtual float DisplayScale { get; }
public virtual Point DrawableSize { get; }

public event EventHandler<EventArgs> DisplayScaleChanged;
```

- `AllowHighDpi` - the switch described above. Defaults to the environment variable, otherwise `false`.
- `DisplayScale` - drawable pixels per point, where a point is one pixel of a 96 DPI (100%) display.
  Multiply sizes designed at 100% by this value. It is 1 unless the switch was on when the window was
  created. The base implementation returns 1, so other platforms always report 1.
- `DrawableSize` - the size in pixels of the area the window presents. With the switch on the back buffer
  is kept at this size. The base implementation returns the size of `ClientBounds`.
- `DisplayScaleChanged` - raised when `DisplayScale` changes. DesktopGL raises it from the game loop
  before `Game.Update`, never while the graphics device is being reset. A change of `DrawableSize` raises
  the existing `ClientSizeChanged` event; `DisplayScaleChanged` follows when the scale itself changed.
  `DisplayScale` already returns the new value inside the `ClientSizeChanged` handler.

The number of window units per point is `DisplayScale * ClientBounds.Width / DrawableSize.X`: 1 for point
windows and `DisplayScale` for pixel windows. Use it to size a window in points on every backend.

### Units with the switch on

| Backend | Window units | `ClientBounds`, preferred size | Back buffer, viewport, mouse | `DisplayScale` |
|---|---|---|---|---|
| macOS (Cocoa) | points | points | drawable pixels | drawable / window |
| Wayland (native, `SDL_VIDEODRIVER=wayland`) | points | points | drawable pixels | drawable / window |
| Windows (SDL DPI scaling, the default with the switch) | points | points | drawable pixels | drawable / window |
| Windows with `SDL_WINDOWS_DPI_SCALING=0` in the environment | pixels | pixels | pixels | monitor DPI / 96 |
| X11 and XWayland | pixels | pixels | pixels | desktop scale (below) |
| Any backend, switch off | upstream behaviour | | | 1 |

The drawable / window ratio is measured on the longer side and rounded to 1/120. Desktop scales are
rounded to 1/120 (the Wayland fractional-scale denominator), snapped to a whole number within 0.05 and
clamped to 1-4.

### `PreferredBackBufferWidth`/`Height` and `ApplyChanges`

With the switch on, the preferred back buffer size of `GraphicsDeviceManager` means **the window's client
size in window units**, and the back buffer is **the window's drawable in pixels**:

- `ApplyChanges()` sizes the window to the preferred size, then sets the back buffer, viewport and scissor
  rectangle to `DrawableSize`. On a 2x display, a preferred 1280x720 gives `ClientBounds` 1280x720 and a
  2560x1440 back buffer on macOS, Wayland and Windows; on X11 the window and back buffer are both
  1280x720 and `DisplayScale` is 2, so multiply by the scale to size the window in points.
- The usual "copy `ClientBounds` into the preferred size after a user resize" pattern keeps working,
  because both are in window units. Do not copy the back buffer size into the preferred size: on a point
  window that would grow the window by the scale on every call.
- Borderless (desktop) fullscreen covers the display; the back buffer is the display in pixels.
- With `HardwareModeSwitch`, SDL picks the display mode closest to the preferred size. SDL reports display
  modes in pixels on Windows (also with DPI scaling) and the back buffer follows whatever drawable the mode
  produces. On Wayland SDL emulates the mode change: while fullscreen, `ClientBounds` takes the mode size
  and `DisplayScale` can change (to 1 for a mode of the output's pixel size), and both return on leaving.
- When the drawable changes without a change of the window size in window units (a fractional scale
  change, a move to another monitor, `SDL_WINDOWEVENT_DISPLAY_CHANGED`), the back buffer follows it on the
  next frame and `ClientSizeChanged` is raised. The preferred size is not changed.

Games that position things in the back buffer should use the back buffer (or `DrawableSize`), not
`ClientBounds`, as their coordinate space: `Mouse.GetState()` reports back-buffer pixels with the switch on,
and `Mouse.SetPosition` takes back-buffer pixels.

### Per-backend notes

**macOS.** The application bundle must declare high-resolution support in `Info.plist`, or the system keeps
the drawable at the window size and `DisplayScale` stays 1:

```xml
<key>NSHighResolutionCapable</key>
<true/>
```

SDL forces a resize event when the backing scale changes (moving between a Retina and a standard display);
the back buffer follows it. Because the back buffer always equals the real drawable, the default
framebuffer viewport covers the whole window after render-target switches, which addresses the
bottom-left quarter rendering reported in upstream issue #6936 for games that enable the switch.

**Wayland.** SDL 2 uses X11 (XWayland) by default; set `SDL_VIDEODRIVER=wayland` in the real process
environment (or call `SDL_SetHint` before SDL starts) to get a native Wayland window. When the compositor
offers the fractional-scale and viewporter protocols, SDL 2.32 makes the drawable the window size times the
output scale, rounded, so a 1.25 or 1.5 scale gives a drawable of the matching pixel size; without them it
uses the next whole scale. Wayland has no global pointer position, so with the switch on the mouse is read
relative to the window, which also corrects positions on secondary outputs.

**Windows.** With the switch on, DesktopGL sets `SDL_WINDOWS_DPI_AWARENESS=permonitorv2` and
`SDL_WINDOWS_DPI_SCALING=1` before SDL starts. SDL 2.32 then handles `WM_DPICHANGED` itself: the window keeps
its size in points and the back buffer follows the new drawable. Values of either hint set in the
environment take precedence. The application should still declare PerMonitorV2 awareness in its manifest,
so that the process is aware from its first window:

```xml
<application xmlns="urn:schemas-microsoft-com:asm.v3">
  <windowsSettings>
    <dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true/pm</dpiAware>
    <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
  </windowsSettings>
</application>
```

**X11 and XWayland.** Windows are in pixels and SDL 2 does not report a desktop scale, so DesktopGL reads it
from the X server, in this order:

1. `Xft.dpi` / 96 from the root window's `RESOURCE_MANAGER` property (as set by `xrdb`);
2. the XSETTINGS manager: `Gdk/WindowScalingFactor` x `Gdk/UnscaledDPI` / (1024 x 96), or `Xft/DPI` /
   (1024 x 96);
3. the `GDK_SCALE` environment variable;
4. 1.

`libX11.so.6` is loaded at run time through its own display connection; without it only `GDK_SCALE` is
used. The reader watches property changes on the root window and the XSETTINGS manager (checked at most
every 100 ms), re-reads once a second to notice a new manager and re-reads when the window regains focus.
`DisplayScaleChanged` is raised when the result changes.

**Touch.** DesktopGL does not deliver SDL finger events in this release, so there is no touch input to
convert. `TouchPanel.DisplayWidth`/`Height` follow the back buffer on device reset as upstream.

## Patches

Listed oldest first.

1. **Add an opt-in high-DPI switch and display scale queries to GameWindow** - `AllowHighDpi`,
   `DisplayScale`, `DrawableSize` and `DisplayScaleChanged` with neutral base implementations, and the
   documentation of the preferred back buffer size. No behaviour change.
2. **Add SDL bindings needed for display scaling** - `SDL_GetCurrentVideoDriver`, `SDL_GL_GetDrawableSize`,
   `SDL_GetMouseFocus`, `SDL_GetDisplayDPI` and the window event IDs up to `DISPLAY_CHANGED`.
3. **Add display scale calculations with unit tests** - `DisplayScaleMath`: quantization, point-window
   ratio, coordinate mapping, and parsing of `Xft.dpi`, `GDK_SCALE` and the binary XSETTINGS block, with
   NUnit tests in `Tests/Framework/SDL/DisplayScaleMathTest.cs`.
4. **DesktopGL: size the back buffer to the drawable when high DPI is enabled** - creates the window with
   `SDL_WINDOW_ALLOW_HIGHDPI`, keeps the back buffer, viewport and scissor rectangle on the drawable after
   `ApplyChanges`, resizes and display changes, polls the drawable once per frame, and sizes the window from
   the preferred size in window units.
5. **DesktopGL: use per-monitor DPI scaling on Windows when high DPI is enabled** - sets the two SDL hints
   and measures the scale from the monitor DPI when SDL's DPI scaling is disabled in the environment.
6. **DesktopGL: report mouse positions in back-buffer pixels with high DPI** - maps the pointer from window
   units to back-buffer pixels (first and last positions map to first and last pixels), reads it relative
   to the window on Wayland and while the pointer is over the window elsewhere, and maps
   `Mouse.SetPosition` back.
7. **DesktopGL: read the X11 desktop scale when high DPI is enabled** - the `X11DisplayScale` reader.
8. **Document the Spark patches** - this file.
9. **DesktopGL: do not wait for the GPU after a texture upload** - `Texture2D.SetData` no longer ends with
   `GL.Finish()` on DesktopGL. The call is there for platforms that upload from a second context; DesktopGL
   has one context and runs every upload on the UI thread, so the wait only stalled the CPU until the GPU
   had drawn everything queued in the frame. Not behind the high-DPI switch: it applies to every DesktopGL
   game. Other platforms keep the call.

10. **iOS: make `Game.IsMouseVisible` hide the system pointer** - a trackpad or mouse on iPadOS draws the
   system pointer over the game whatever `IsMouseVisible` says, so a game that draws its own cursor shows
   two. The iOS view now owns a `UIPointerInteraction` whose style is the hidden pointer while
   `IsMouseVisible` is false and the system default while it is true, and the platform asks UIKit for the
   style again when the value changes. iOS 13.4 or later; earlier versions and tvOS are unchanged. Not
   behind a switch: it applies to every iOS game, which matches DesktopGL, where `IsMouseVisible` already
   hides the cursor.
11. **DesktopGL: target .NET 11** - `MonoGame.Framework.DesktopGL` targets `net11.0`, and so do the projects
    that reference it: the tools, the content pipeline, the developer tools and the desktop tests. Building
    them needs the .NET 11 SDK.
12. **iOS: target .NET 11 and iOS 26** - `MonoGame.Framework.iOS` and the iOS interactive test runner target
    `net11.0-ios`, and their minimum OS rises to 26.0. The fixed platform version 18.0 is gone, so the
    installed iOS workload chooses the SDK version.
13. **Android: target .NET 11 and API 36** - `MonoGame.Framework.Android` targets `net11.0-android`; the
    minimum OS rises from API 23 to API 36.
14. **iOS: ask the display link for frames per second** - the display link was given a number of refreshes,
    worked out as if every display refreshed 60 times a second, so on a display with another refresh rate, such
    as a 120 Hz iPad, the game could run at a different rate than `TargetElapsedTime` asks for. The link now gets
    the rate itself through `PreferredFramesPerSecond`. Not behind a switch: it applies to every iOS game. A
    display that refreshes 60 times a second behaves as before.

## Upstream references

- [#4802](https://github.com/MonoGame/MonoGame/issues/4802) - Retina/high-DPI support on DesktopGL, open
  and labelled as needing a design.
- [#8296](https://github.com/MonoGame/MonoGame/pull/8296) - high-DPI work for DesktopVK, closed without
  merging in July 2025.
- [#9462](https://github.com/MonoGame/MonoGame/pull/9462) - draft that enables `SDL_WINDOW_ALLOW_HIGHDPI`
  through `MONOGAME_ENABLE_HIGHDPI`; closed unmerged. The environment variable name is kept compatible.
- [#6936](https://github.com/MonoGame/MonoGame/issues/6936) - on macOS the scene renders into the bottom-left
  quarter after drawing to render targets with a high-DPI drawable.
- [#7004](https://github.com/MonoGame/MonoGame/issues/7004) - DPI not scaling on DesktopGL/Linux.

## Rebasing onto a new upstream tag

```sh
git remote add upstream https://github.com/MonoGame/MonoGame.git   # once
git fetch upstream tag vNEW --no-tags
git switch -c spark/NEW spark/3.8.6
git rebase --onto vNEW v3.8.6.1 spark/NEW
```

Then:

1. Resolve conflicts. The touched upstream files are `GameWindow.cs`, `GraphicsDeviceManager.cs`,
   `MonoGame.Framework.DesktopGL.csproj`, `Platform/SDL/SDL2.cs`, `Platform/SDL/SDLGamePlatform.cs`,
   `Platform/SDL/SDLGameWindow.cs` and `Platform/Input/Mouse.SDL.cs`. `SDL2.cs`, `Mouse.SDL.cs` and the
   DesktopGL project file start with a UTF-8 byte order mark; keep it.
2. If upstream gained its own high-DPI support, compare it with this series before keeping either; keep
   the environment variable and the public members above, or document their replacements here.
3. Check the SDL version shipped by `MonoGame.Library.SDL`. The Windows behaviour needs SDL 2.24 or later
   (the DPI hints); the series was written against SDL 2.32.10.
4. Build `MonoGame.Framework/MonoGame.Framework.DesktopGL.csproj` in Release, build
   `Tests/MonoGame.Tests.DesktopGL.csproj` and run the unit tests:
   `dotnet <test output>/MonoGame.Tests.dll --where "class == MonoGame.Tests.Framework.DisplayScaleMathTest"`.
5. Repeat the runtime checks below with the switch off and on, update the base and branch in the table at
   the top, and add a line for any new patch.

## Runtime checks

What can be checked without hardware, with a small game that logs `ClientBounds`, the back buffer,
`DrawableSize`, `DisplayScale` and the mouse position, and reads back corner pixels:

- X11 under Xvfb with a window manager: `Xft.dpi` 96, 120, 144 and 192 set with `xrdb`, an XSETTINGS
  daemon (`xsettingsd`) with `Gdk/WindowScalingFactor`, and `GDK_SCALE`; a change while running raises
  `DisplayScaleChanged`. With the switch off the log matches the upstream package.
- Wayland with a headless compositor (`weston --backend=headless --scale=2`, or `sway` with a headless
  output and `swaymsg output ... scale 1.5`) and `SDL_VIDEODRIVER=wayland`: the drawable is the window times
  the scale, the corners of the back buffer are drawn, the mouse (moved with a wlr virtual-pointer client)
  maps to back-buffer pixels, and a scale change resizes the back buffer.

## Device checklist

These need real hardware and are not covered by the checks above:

- [ ] macOS, Retina display, bundle with `NSHighResolutionCapable`: back buffer twice `ClientBounds`, sharp
      text, mouse reaches every corner, render targets fill the window (#6936).
- [ ] macOS: drag the window between a Retina and a standard display; back buffer and `DisplayScale` follow.
- [ ] macOS: borderless fullscreen and `HardwareModeSwitch` fullscreen, entering and leaving.
- [ ] macOS without `NSHighResolutionCapable`: `DisplayScale` 1, no regression.
- [ ] Windows 10/11 at 100%, 125%, 150% and 200%, with and without the PerMonitorV2 manifest.
- [ ] Windows: move between monitors of different scale (`WM_DPICHANGED`); window keeps its size in points.
- [ ] Windows: change the scale in Settings while the game runs.
- [ ] Windows: borderless and exclusive fullscreen at 150%; Alt+Tab out and back.
- [ ] Windows with `SDL_WINDOWS_DPI_SCALING=0`: pixel window, `DisplayScale` from the monitor DPI.
- [ ] GNOME on Wayland with fractional scaling (125%, 150%), `SDL_VIDEODRIVER=wayland` and the default
      XWayland path.
- [ ] KDE Plasma on Wayland with fractional scaling, both drivers; multi-monitor with different scales.
- [ ] GNOME and KDE on Xorg with a scale set in their settings (XSETTINGS and `Xft.dpi`).
- [ ] A Linux machine without `libX11.so.6` (Wayland only): starts, falls back to `GDK_SCALE`.
- [ ] Every platform with the switch off: identical to the upstream package, apart from patch 9.
- [ ] Windows, macOS and Linux with a real GPU: a texture updated every frame with `SetData` shows the new
      pixels in the same frame, and the frame no longer waits for the GPU at the upload.

## Apple TV framework

`MonoGame.Framework.tvOS.csproj` targets .NET 11 and tvOS 26, with the existing Apple GLES game window and GCEventViewController. The tvOS build omits motion sensors and orientation conversion. It uses the default keyboard dialog, message box and media implementations and the existing NO_AUDIO path. A host that needs audio must provide it separately. The tvOS controller adapter reserves the four slots for extended pads, leaving the remote to the system. Unhandled Menu presses go to UIKit. A handled press stays with the registered platform back service.

## Native texture blocks on the four OpenGL heads

The Drums detail cache can query support for DXT5 on DesktopGL, or ASTC 4×4
and ETC2 RGBA8 on GLES. Each query also checks both upload entry points.
A DXT3 extension alone cannot enable DXT5. Unavailable formats use RGBA.
Keep the logical extent of an odd mip at the right and bottom edges while
allocating and transferring complete blocks, including the last 1×1 level.
Desktop readback handles those same extents. GLES has no compressed block
readback through a framebuffer. Test with Texture2DNonVisualTest on DesktopGL.
