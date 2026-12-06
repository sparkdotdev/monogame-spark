// MonoGame - Copyright (C) MonoGame Foundation, Inc
// This file is subject to the terms and conditions defined in
// file 'LICENSE.txt', which is part of this source code package.

using System;
using System.Globalization;
using System.Text;

namespace Microsoft.Xna.Framework
{
    /// <summary>
    /// Platform-independent calculations behind display scaling on DesktopGL: the X11 desktop scale
    /// sources, scale quantization and the mapping between window units and back-buffer pixels.
    /// </summary>
    internal static class DisplayScaleMath
    {
        /// <summary>
        /// Scales are kept in steps of 1/120, the denominator used by the Wayland
        /// fractional-scale protocol.
        /// </summary>
        internal const int ScaleDenominator = 120;

        /// <summary>The smallest desktop scale reported for pixel windows.</summary>
        internal const float MinimumDesktopScale = 1f;

        /// <summary>The largest desktop scale reported for pixel windows.</summary>
        internal const float MaximumDesktopScale = 4f;

        /// <summary>A desktop scale this close to a whole number is snapped to it.</summary>
        internal const double WholeNumberSnap = 0.05;

        /// <summary>The DPI of a display at 100% scaling.</summary>
        internal const double ReferenceDpi = 96.0;

        /// <summary>XSETTINGS stores DPI values multiplied by 1024.</summary>
        internal const double XSettingsDpiUnit = 1024.0;

        internal const string XftDpiResource = "Xft.dpi";
        internal const string XSettingsWindowScalingFactor = "Gdk/WindowScalingFactor";
        internal const string XSettingsUnscaledDpi = "Gdk/UnscaledDPI";
        internal const string XSettingsXftDpi = "Xft/DPI";

        private const byte XSettingsTypeInteger = 0;
        private const byte XSettingsTypeString = 1;
        private const byte XSettingsTypeColor = 2;

        /// <summary>
        /// The scale-related values of an XSETTINGS block. A value of zero or less means the setting is absent.
        /// </summary>
        internal struct XSettingsScale
        {
            /// <summary>Gdk/WindowScalingFactor, a whole-number window scale.</summary>
            public int WindowScalingFactor;

            /// <summary>Gdk/UnscaledDPI, the font DPI before window scaling, times 1024.</summary>
            public int UnscaledDpi;

            /// <summary>Xft/DPI, the font DPI including window scaling, times 1024.</summary>
            public int XftDpi;
        }

        /// <summary>
        /// Quantizes a desktop scale for a pixel window: rounds it to 1/120, snaps it to a whole number
        /// when it is within 0.05 of one and clamps it to the range 1 to 4. Returns 1 for a value that is
        /// not a positive finite number.
        /// </summary>
        internal static float QuantizeDesktopScale(double scale)
        {
            if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0)
                return 1f;

            var quantized = Math.Round(scale * ScaleDenominator) / ScaleDenominator;
            var whole = Math.Round(quantized);
            if (Math.Abs(quantized - whole) <= WholeNumberSnap + 1e-9)
                quantized = whole;

            return (float)Math.Max(MinimumDesktopScale, Math.Min(MaximumDesktopScale, quantized));
        }

        /// <summary>
        /// Returns the drawable pixels per window unit of a point window, measured along its longer side
        /// and rounded to 1/120. Returns 0 when either size is empty.
        /// </summary>
        internal static float PointWindowScale(int windowWidth, int windowHeight, int drawableWidth, int drawableHeight)
        {
            double ratio;
            if (windowWidth >= windowHeight)
            {
                if (windowWidth <= 0 || drawableWidth <= 0)
                    return 0f;
                ratio = (double)drawableWidth / windowWidth;
            }
            else
            {
                if (windowHeight <= 0 || drawableHeight <= 0)
                    return 0f;
                ratio = (double)drawableHeight / windowHeight;
            }

            return (float)(Math.Round(ratio * ScaleDenominator) / ScaleDenominator);
        }

        /// <summary>
        /// Maps a coordinate from one extent to another, for example from window units to back-buffer
        /// pixels. The first and last positions of one extent map to the first and last positions of the
        /// other, every position lands inside the span it covers, and positions outside the extent continue
        /// the same line. Equal or empty extents leave the value unchanged.
        /// </summary>
        internal static int ScaleCoordinate(int value, int fromExtent, int toExtent)
        {
            if (fromExtent <= 0 || toExtent <= 0 || fromExtent == toExtent)
                return value;

            if (fromExtent == 1 || toExtent == 1)
                return (int)Math.Floor((double)value * toExtent / fromExtent);

            return (int)Math.Floor(value * (double)(toExtent - 1) / (fromExtent - 1) + 0.5);
        }

        /// <summary>
        /// Reads the last valid <c>Xft.dpi</c> entry from the text of the root window's
        /// RESOURCE_MANAGER property, as written by xrdb.
        /// </summary>
        internal static bool TryParseXftDpi(string resources, out double dpi)
        {
            dpi = 0;
            if (string.IsNullOrEmpty(resources))
                return false;

            var found = false;
            foreach (var rawLine in resources.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '!')
                    continue;

                var colon = line.IndexOf(':');
                if (colon <= 0)
                    continue;

                var name = line.Substring(0, colon).Trim();
                if (name != XftDpiResource && name != "Xft*dpi")
                    continue;

                double value;
                if (TryParsePositive(line.Substring(colon + 1), out value))
                {
                    dpi = value;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>
        /// Parses the <c>GDK_SCALE</c> environment variable.
        /// </summary>
        internal static bool TryParseGdkScale(string value, out double scale)
        {
            return TryParsePositive(value, out scale);
        }

        /// <summary>
        /// Reads the scale-related settings from the binary _XSETTINGS_SETTINGS property of the
        /// XSETTINGS manager. Returns false, with no settings, when the block is malformed.
        /// </summary>
        internal static bool TryParseXSettings(byte[] data, out XSettingsScale settings)
        {
            settings = default(XSettingsScale);
            if (data == null || data.Length < 12)
                return false;

            bool bigEndian;
            if (data[0] == 0)
                bigEndian = false;
            else if (data[0] == 1)
                bigEndian = true;
            else
                return false;

            var count = ReadCard32(data, 8, bigEndian);
            long offset = 12;
            var result = default(XSettingsScale);

            for (uint i = 0; i < count; i++)
            {
                if (offset + 4 > data.Length)
                    return false;

                var type = data[offset];
                var nameLength = ReadCard16(data, offset + 2, bigEndian);
                offset += 4;

                if (offset + nameLength > data.Length)
                    return false;

                var name = Encoding.ASCII.GetString(data, (int)offset, nameLength);
                offset += Pad4(nameLength) + 4; // name padding and last-change-serial

                switch (type)
                {
                    case XSettingsTypeInteger:
                        if (offset + 4 > data.Length)
                            return false;

                        var value = unchecked((int)ReadCard32(data, offset, bigEndian));
                        offset += 4;

                        if (name == XSettingsWindowScalingFactor)
                            result.WindowScalingFactor = value;
                        else if (name == XSettingsUnscaledDpi)
                            result.UnscaledDpi = value;
                        else if (name == XSettingsXftDpi)
                            result.XftDpi = value;
                        break;

                    case XSettingsTypeString:
                        if (offset + 4 > data.Length)
                            return false;

                        long length = ReadCard32(data, offset, bigEndian);
                        offset += 4 + Pad4(length);
                        break;

                    case XSettingsTypeColor:
                        offset += 8;
                        break;

                    default:
                        return false;
                }

                if (offset > data.Length)
                    return false;
            }

            settings = result;
            return true;
        }

        /// <summary>
        /// Resolves the desktop scale of an X11 session from its sources, in order:
        /// <c>Xft.dpi</c> / 96 from RESOURCE_MANAGER; the XSETTINGS
        /// <c>Gdk/WindowScalingFactor</c> times <c>Gdk/UnscaledDPI</c> / (1024 * 96), or
        /// <c>Xft/DPI</c> / (1024 * 96); <c>GDK_SCALE</c>; and finally 1. The result is quantized
        /// with <see cref="QuantizeDesktopScale"/>.
        /// </summary>
        internal static float ResolveX11Scale(string resources, byte[] xsettings, string gdkScale)
        {
            double dpi;
            if (TryParseXftDpi(resources, out dpi))
                return QuantizeDesktopScale(dpi / ReferenceDpi);

            XSettingsScale settings;
            if (TryParseXSettings(xsettings, out settings))
            {
                if (settings.WindowScalingFactor > 0)
                {
                    var textScale = settings.UnscaledDpi > 0
                        ? settings.UnscaledDpi / XSettingsDpiUnit / ReferenceDpi
                        : 1.0;
                    return QuantizeDesktopScale(settings.WindowScalingFactor * textScale);
                }

                if (settings.XftDpi > 0)
                    return QuantizeDesktopScale(settings.XftDpi / XSettingsDpiUnit / ReferenceDpi);
            }

            double scale;
            if (TryParseGdkScale(gdkScale, out scale))
                return QuantizeDesktopScale(scale);

            return 1f;
        }

        private static bool TryParsePositive(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            double parsed;
            if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                return false;

            if (double.IsNaN(parsed) || double.IsInfinity(parsed) || parsed <= 0)
                return false;

            value = parsed;
            return true;
        }

        private static long Pad4(long length)
        {
            return (length + 3) & ~3L;
        }

        private static ushort ReadCard16(byte[] data, long offset, bool bigEndian)
        {
            return bigEndian
                ? (ushort)((data[offset] << 8) | data[offset + 1])
                : (ushort)(data[offset] | (data[offset + 1] << 8));
        }

        private static uint ReadCard32(byte[] data, long offset, bool bigEndian)
        {
            return bigEndian
                ? ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3]
                : data[offset] | ((uint)data[offset + 1] << 8) | ((uint)data[offset + 2] << 16) | ((uint)data[offset + 3] << 24);
        }
    }
}
