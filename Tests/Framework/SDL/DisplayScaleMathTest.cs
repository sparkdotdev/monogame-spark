// MonoGame - Copyright (C) MonoGame Foundation, Inc
// This file is subject to the terms and conditions defined in
// file 'LICENSE.txt', which is part of this source code package.

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using NUnit.Framework;

namespace MonoGame.Tests.Framework
{
    [TestFixture]
    internal class DisplayScaleMathTest
    {
        [TestCase(null, false)]
        [TestCase("", false)]
        [TestCase("0", false)]
        [TestCase("false", false)]
        [TestCase("yes", false)]
        [TestCase("1", true)]
        [TestCase(" 1 ", true)]
        [TestCase("true", true)]
        [TestCase("TRUE", true)]
        public void HighDpiEnvironmentValue(string value, bool expected)
        {
            Assert.AreEqual(expected, GameWindow.IsHighDpiRequested(value));
        }

        [TestCase(96.0 / 96.0, 1f)]
        [TestCase(120.0 / 96.0, 1.25f)]
        [TestCase(144.0 / 96.0, 1.5f)]
        [TestCase(168.0 / 96.0, 1.75f)]
        [TestCase(192.0 / 96.0, 2f)]
        [TestCase(288.0 / 96.0, 3f)]
        [TestCase(100.0 / 96.0, 1f)]   // within 0.05 of 1
        [TestCase(1.97, 2f)]           // within 0.05 of 2
        [TestCase(1.94, 1.9416666f)]   // 233/120
        [TestCase(0.75, 1f)]           // clamped up
        [TestCase(5.0, 4f)]            // clamped down
        [TestCase(0.0, 1f)]
        [TestCase(-2.0, 1f)]
        [TestCase(double.NaN, 1f)]
        [TestCase(double.PositiveInfinity, 1f)]
        public void QuantizeDesktopScale(double scale, float expected)
        {
            Assert.AreEqual(expected, DisplayScaleMath.QuantizeDesktopScale(scale), 1e-5f);
        }

        [Test]
        public void QuantizedScalesAreMultiplesOf120th()
        {
            for (var dpi = 96; dpi <= 384; dpi++)
            {
                var scale = DisplayScaleMath.QuantizeDesktopScale(dpi / 96.0);
                var steps = scale * 120.0;
                Assert.AreEqual(Math.Round(steps), steps, 1e-3, "dpi " + dpi);
                Assert.That(scale, Is.InRange(1f, 4f));
            }
        }

        [TestCase(800, 480, 800, 480, 1f)]
        [TestCase(800, 480, 1600, 960, 2f)]
        [TestCase(1280, 720, 1600, 900, 1.25f)]
        [TestCase(1001, 600, 1251, 750, 1.25f)]     // rounded drawable of a fractional scale
        [TestCase(1280, 720, 1920, 1080, 1.5f)]
        [TestCase(480, 800, 960, 1600, 2f)]         // portrait uses the height
        [TestCase(1440, 900, 1080, 675, 0.75f)]     // scales below 1 are reported as they are
        [TestCase(0, 0, 0, 0, 0f)]
        [TestCase(800, 480, 0, 0, 0f)]
        public void PointWindowScale(int windowWidth, int windowHeight, int drawableWidth, int drawableHeight, float expected)
        {
            Assert.AreEqual(expected, DisplayScaleMath.PointWindowScale(windowWidth, windowHeight, drawableWidth, drawableHeight), 1e-5f);
        }

        [TestCase(0, 800, 800, 0)]
        [TestCase(799, 800, 800, 799)]
        [TestCase(-5, 800, 800, -5)]
        [TestCase(0, 1440, 2880, 0)]
        [TestCase(1439, 1440, 2880, 2879)]   // the last point reaches the last pixel
        [TestCase(720, 1440, 2880, 1441)]
        [TestCase(1535, 1536, 1920, 1919)]   // 125%
        [TestCase(0, 1536, 1920, 0)]
        [TestCase(-10, 1440, 2880, -20)]     // outside the window the same line continues
        [TestCase(1450, 1440, 2880, 2901)]
        [TestCase(2879, 2880, 1440, 1439)]   // back-buffer pixels to window units
        [TestCase(2878, 2880, 1440, 1439)]
        [TestCase(3, 0, 1600, 3)]            // empty extents leave the value alone
        [TestCase(3, 800, 0, 3)]
        public void ScaleCoordinate(int value, int fromExtent, int toExtent, int expected)
        {
            Assert.AreEqual(expected, DisplayScaleMath.ScaleCoordinate(value, fromExtent, toExtent));
        }

        [Test]
        public void ScaleCoordinateStaysInsideEachPointAndRoundTrips()
        {
            var windows = new[] { 2, 3, 7, 640, 800, 1001, 1280, 1366, 1440, 1536, 1920 };
            var scales = new[] { 1.1, 1.25, 1.5, 1.75, 2.0, 2.25, 3.0, 4.0 };

            foreach (var window in windows)
            {
                foreach (var scale in scales)
                {
                    var pixels = (int)Math.Floor(window * scale + 0.5);
                    for (var point = 0; point < window; point++)
                    {
                        var pixel = DisplayScaleMath.ScaleCoordinate(point, window, pixels);
                        var first = (int)Math.Floor((double)point * pixels / window);
                        var last = (int)Math.Ceiling((double)(point + 1) * pixels / window) - 1;

                        Assert.That(pixel, Is.InRange(first, last), "window " + window + " scale " + scale + " point " + point);
                        Assert.AreEqual(point, DisplayScaleMath.ScaleCoordinate(pixel, pixels, window));
                    }
                }
            }
        }

        [TestCase("Xft.dpi:\t144\n", 144.0)]
        [TestCase("Xft.antialias:\t1\nXft.dpi:\t120\nXft.hinting:\t1\n", 120.0)]
        [TestCase("Xft.dpi: 96.5", 96.5)]
        [TestCase("Xft*dpi:\t192\n", 192.0)]
        [TestCase("Xft.dpi:\t120\r\n", 120.0)]
        [TestCase("Xft.dpi:\t96\nXft.dpi:\t144\n", 144.0)]       // the last entry wins
        [TestCase("Xft.dpi:\t144\nXft.dpi:\tbroken\n", 144.0)]   // an invalid entry is skipped
        public void ParseXftDpi(string resources, double expected)
        {
            double dpi;
            Assert.IsTrue(DisplayScaleMath.TryParseXftDpi(resources, out dpi));
            Assert.AreEqual(expected, dpi, 1e-9);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("*customization:\t-color\nXcursor.size:\t24\n")]
        [TestCase("! Xft.dpi:\t144\n")]
        [TestCase("Xft.dpi:\n")]
        [TestCase("Xft.dpi:\t0\n")]
        [TestCase("Xft.dpi:\t-96\n")]
        [TestCase("Xft.dpi:\tNaN\n")]
        [TestCase("Xft.dpix:\t144\n")]
        [TestCase("MyApp.Xft.dpi:\t144\n")]
        public void ParseXftDpiRejects(string resources)
        {
            double dpi;
            Assert.IsFalse(DisplayScaleMath.TryParseXftDpi(resources, out dpi));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ParseXSettings(bool bigEndian)
        {
            var data = new XSettingsBuilder(bigEndian)
                .String("Net/ThemeName", "Adwaita")
                .Integer("Gdk/WindowScalingFactor", 2)
                .Color("Gtk/ColorScheme", 1, 2, 3, 4)
                .Integer("Gdk/UnscaledDPI", 98304)
                .String("Gtk/FontName", "Cantarell 11")
                .Integer("Xft/DPI", 196608)
                .Build();

            DisplayScaleMath.XSettingsScale settings;
            Assert.IsTrue(DisplayScaleMath.TryParseXSettings(data, out settings));
            Assert.AreEqual(2, settings.WindowScalingFactor);
            Assert.AreEqual(98304, settings.UnscaledDpi);
            Assert.AreEqual(196608, settings.XftDpi);
        }

        [Test]
        public void ParseXSettingsRejectsMalformedData()
        {
            var valid = new XSettingsBuilder(false).Integer("Xft/DPI", 147456).Build();
            DisplayScaleMath.XSettingsScale settings;

            Assert.IsFalse(DisplayScaleMath.TryParseXSettings(null, out settings));
            Assert.IsFalse(DisplayScaleMath.TryParseXSettings(new byte[4], out settings));

            var wrongOrder = (byte[])valid.Clone();
            wrongOrder[0] = 7;
            Assert.IsFalse(DisplayScaleMath.TryParseXSettings(wrongOrder, out settings));

            for (var length = 12; length < valid.Length; length++)
            {
                var truncated = new byte[length];
                Array.Copy(valid, truncated, length);
                Assert.IsFalse(DisplayScaleMath.TryParseXSettings(truncated, out settings), "length " + length);
                Assert.AreEqual(0, settings.XftDpi);
            }

            var unknownType = (byte[])valid.Clone();
            unknownType[12] = 9;
            Assert.IsFalse(DisplayScaleMath.TryParseXSettings(unknownType, out settings));

            var tooMany = (byte[])valid.Clone();
            tooMany[8] = 200;
            Assert.IsFalse(DisplayScaleMath.TryParseXSettings(tooMany, out settings));
        }

        [Test]
        public void ResolveX11ScaleSourceOrder()
        {
            var gnome200 = new XSettingsBuilder(false)
                .Integer("Gdk/WindowScalingFactor", 2)
                .Integer("Gdk/UnscaledDPI", 96 * 1024)
                .Integer("Xft/DPI", 192 * 1024)
                .Build();
            var xftOnly150 = new XSettingsBuilder(false).Integer("Xft/DPI", 144 * 1024).Build();
            var factorOnly = new XSettingsBuilder(true).Integer("Gdk/WindowScalingFactor", 3).Build();
            var textScaled = new XSettingsBuilder(false)
                .Integer("Gdk/WindowScalingFactor", 1)
                .Integer("Gdk/UnscaledDPI", 120 * 1024)
                .Build();
            var defaults = new XSettingsBuilder(false).Integer("Xft/DPI", -1).Build();

            // Xft.dpi from RESOURCE_MANAGER wins over everything else.
            Assert.AreEqual(1.25f, DisplayScaleMath.ResolveX11Scale("Xft.dpi:\t120\n", gnome200, "3"));
            Assert.AreEqual(1f, DisplayScaleMath.ResolveX11Scale("Xft.dpi:\t96\n", gnome200, "3"));

            // Then XSETTINGS.
            Assert.AreEqual(2f, DisplayScaleMath.ResolveX11Scale("Xcursor.size:\t24\n", gnome200, "3"));
            Assert.AreEqual(1.5f, DisplayScaleMath.ResolveX11Scale(null, xftOnly150, "3"));
            Assert.AreEqual(3f, DisplayScaleMath.ResolveX11Scale(null, factorOnly, null));
            Assert.AreEqual(1.25f, DisplayScaleMath.ResolveX11Scale(null, textScaled, null));

            // Then GDK_SCALE.
            Assert.AreEqual(2f, DisplayScaleMath.ResolveX11Scale(null, defaults, "2"));
            Assert.AreEqual(2f, DisplayScaleMath.ResolveX11Scale(null, new byte[] { 1, 2, 3 }, "2"));
            Assert.AreEqual(2f, DisplayScaleMath.ResolveX11Scale("Xft.dpi:\tbroken\n", null, " 2 "));

            // Then 1.
            Assert.AreEqual(1f, DisplayScaleMath.ResolveX11Scale(null, null, null));
            Assert.AreEqual(1f, DisplayScaleMath.ResolveX11Scale(null, null, "0"));
            Assert.AreEqual(1f, DisplayScaleMath.ResolveX11Scale(null, null, "two"));

            // Every source is clamped.
            Assert.AreEqual(4f, DisplayScaleMath.ResolveX11Scale("Xft.dpi:\t960\n", null, null));
            Assert.AreEqual(1f, DisplayScaleMath.ResolveX11Scale(null, null, "0.5"));
        }

        private sealed class XSettingsBuilder
        {
            private readonly bool _bigEndian;
            private readonly List<byte> _settings = new List<byte>();
            private uint _count;

            public XSettingsBuilder(bool bigEndian)
            {
                _bigEndian = bigEndian;
            }

            public XSettingsBuilder Integer(string name, int value)
            {
                Header(0, name);
                Card32(unchecked((uint)value), _settings);
                return this;
            }

            public XSettingsBuilder String(string name, string value)
            {
                Header(1, name);
                var bytes = Encoding.ASCII.GetBytes(value);
                Card32((uint)bytes.Length, _settings);
                Padded(bytes);
                return this;
            }

            public XSettingsBuilder Color(string name, ushort red, ushort green, ushort blue, ushort alpha)
            {
                Header(2, name);
                Card16(red);
                Card16(green);
                Card16(blue);
                Card16(alpha);
                return this;
            }

            public byte[] Build()
            {
                var data = new List<byte> { (byte)(_bigEndian ? 1 : 0), 0, 0, 0 };
                Card32(42, data);       // serial
                Card32(_count, data);
                data.AddRange(_settings);
                return data.ToArray();
            }

            private void Header(byte type, string name)
            {
                _count++;
                _settings.Add(type);
                _settings.Add(0);
                Card16((ushort)name.Length);
                Padded(Encoding.ASCII.GetBytes(name));
                Card32(7, _settings);   // last-change serial
            }

            private void Padded(byte[] bytes)
            {
                _settings.AddRange(bytes);
                while (_settings.Count % 4 != 0)
                    _settings.Add(0);
            }

            private void Card16(ushort value)
            {
                if (_bigEndian)
                {
                    _settings.Add((byte)(value >> 8));
                    _settings.Add((byte)value);
                }
                else
                {
                    _settings.Add((byte)value);
                    _settings.Add((byte)(value >> 8));
                }
            }

            private void Card32(uint value, List<byte> target)
            {
                var bytes = new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) };
                if (_bigEndian)
                    Array.Reverse(bytes);
                target.AddRange(bytes);
            }
        }
    }
}
