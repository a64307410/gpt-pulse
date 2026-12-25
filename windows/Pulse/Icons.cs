using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulse
{
    public static class Icons
    {
        // Converted from lucide-static 0.468.0, preserving each 24 x 24 viewBox.
        public const string License = @"ISC License

Copyright (c) for portions of Lucide are held by Cole Bemis 2013-2022 as part of Feather (MIT). All other copyright (c) for Lucide are held by Lucide Contributors 2022.

Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above
copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED ""AS IS"" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.";

        private static Geometry Parse(params string[] paths)
        {
            var group = new GeometryGroup();
            foreach (string path in paths) group.Children.Add(Geometry.Parse(path));
            group.Freeze();
            return group;
        }

        private static readonly Dictionary<string, Geometry> Shapes = new Dictionary<string, Geometry>
        {
            { "activity", Parse("M 22 12 h -2.48 a 2 2 0 0 0 -1.93 1.46 l -2.35 8.36 a .25 .25 0 0 1 -.48 0 L 9.24 2.18 a .25 .25 0 0 0 -.48 0 l -2.35 8.36 A 2 2 0 0 1 4.49 12 H 2") },
            { "chart-no-axes-column", Parse("M18 20 L18 10", "M12 20 L12 4", "M6 20 L6 14") },
            { "check", Parse("M 20 6 9 17 l -5 -5") },
            { "chevron-down", Parse("m 6 9 6 6 6 -6") },
            { "clock-3", Parse("M2 12 A10 10 0 1 0 22 12 A10 10 0 1 0 2 12 Z", "M12 6 12 12 16.5 12") },
            { "database", Parse("M3 5 A9 3 0 1 0 21 5 A9 3 0 1 0 3 5 Z", "M 3 5 V 19 A 9 3 0 0 0 21 19 V 5", "M 3 12 A 9 3 0 0 0 21 12") },
            { "download", Parse("M 21 15 v 4 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 v -4", "m 7 10 5 5 5 -5", "M 12 15 V 3") },
            { "info", Parse("M2 12 A10 10 0 1 0 22 12 A10 10 0 1 0 2 12 Z", "M 12 16 v -4", "M 12 8 h .01") },
            { "layers", Parse("M 12.83 2.18 a 2 2 0 0 0 -1.66 0 L 2.6 6.08 a 1 1 0 0 0 0 1.83 l 8.58 3.91 a 2 2 0 0 0 1.66 0 l 8.58 -3.9 a 1 1 0 0 0 0 -1.83 z", "M 2 12 a 1 1 0 0 0 .58 .91 l 8.6 3.91 a 2 2 0 0 0 1.65 0 l 8.58 -3.9 A 1 1 0 0 0 22 12", "M 2 17 a 1 1 0 0 0 .58 .91 l 8.6 3.91 a 2 2 0 0 0 1.65 0 l 8.58 -3.9 A 1 1 0 0 0 22 17") },
            { "list", Parse("M 3 12 h .01", "M 3 18 h .01", "M 3 6 h .01", "M 8 12 h 13", "M 8 18 h 13", "M 8 6 h 13") },
            { "minus", Parse("M 5 12 h 14") },
            { "panel-top-close", Parse("M5 3 H19 A2 2 0 0 1 21 5 V19 A2 2 0 0 1 19 21 H5 A2 2 0 0 1 3 19 V5 A2 2 0 0 1 5 3 Z", "M 3 9 h 18", "m 9 16 3 -3 3 3") },
            { "panel-top-open", Parse("M5 3 H19 A2 2 0 0 1 21 5 V19 A2 2 0 0 1 19 21 H5 A2 2 0 0 1 3 19 V5 A2 2 0 0 1 5 3 Z", "M 3 9 h 18", "m 15 14 -3 3 -3 -3") },
            { "pause", Parse("M15 4 H17 A1 1 0 0 1 18 5 V19 A1 1 0 0 1 17 20 H15 A1 1 0 0 1 14 19 V5 A1 1 0 0 1 15 4 Z", "M7 4 H9 A1 1 0 0 1 10 5 V19 A1 1 0 0 1 9 20 H7 A1 1 0 0 1 6 19 V5 A1 1 0 0 1 7 4 Z") },
            { "pin-off", Parse("M 12 17 v 5", "M 15 9.34 V 7 a 1 1 0 0 1 1 -1 2 2 0 0 0 0 -4 H 7.89", "m 2 2 20 20", "M 9 9 v 1.76 a 2 2 0 0 1 -1.11 1.79 l -1.78 .9 A 2 2 0 0 0 5 15.24 V 16 a 1 1 0 0 0 1 1 h 11") },
            { "pin", Parse("M 12 17 v 5", "M 9 10.76 a 2 2 0 0 1 -1.11 1.79 l -1.78 .9 A 2 2 0 0 0 5 15.24 V 16 a 1 1 0 0 0 1 1 h 12 a 1 1 0 0 0 1 -1 v -.76 a 2 2 0 0 0 -1.11 -1.79 l -1.78 -.9 A 2 2 0 0 1 15 10.76 V 7 a 1 1 0 0 1 1 -1 2 2 0 0 0 0 -4 H 8 a 2 2 0 0 0 0 4 1 1 0 0 1 1 1 z") },
            { "play", Parse("M6 3 20 12 6 21 6 3 Z") },
            { "refresh-cw", Parse("M 3 12 a 9 9 0 0 1 9 -9 9.75 9.75 0 0 1 6.74 2.74 L 21 8", "M 21 3 v 5 h -5", "M 21 12 a 9 9 0 0 1 -9 9 9.75 9.75 0 0 1 -6.74 -2.74 L 3 16", "M 8 16 H 3 v 5") },
            { "settings-2", Parse("M 20 7 h -9", "M 14 17 H 5", "M14 17 A3 3 0 1 0 20 17 A3 3 0 1 0 14 17 Z", "M4 7 A3 3 0 1 0 10 7 A3 3 0 1 0 4 7 Z") },
            { "shield", Parse("M 20 13 c 0 5 -3.5 7.5 -7.66 8.95 a 1 1 0 0 1 -.67 -.01 C 7.5 20.5 4 18 4 13 V 6 a 1 1 0 0 1 1 -1 c 2 0 4.5 -1.2 6.24 -2.72 a 1.17 1.17 0 0 1 1.52 0 C 14.51 3.81 17 5 19 5 a 1 1 0 0 1 1 1 z", "m 9 12 2 2 4 -4") },
            { "square", Parse("M5 3 H19 A2 2 0 0 1 21 5 V19 A2 2 0 0 1 19 21 H5 A2 2 0 0 1 3 19 V5 A2 2 0 0 1 5 3 Z") },
            { "table-2", Parse("M 9 3 H 5 a 2 2 0 0 0 -2 2 v 4 m 6 -6 h 10 a 2 2 0 0 1 2 2 v 4 M 9 3 v 18 m 0 0 h 10 a 2 2 0 0 0 2 -2 V 9 M 9 21 H 5 a 2 2 0 0 1 -2 -2 V 9 m 0 0 h 18") },
            { "x", Parse("M 18 6 6 18", "m 6 6 12 12") },
            { "zap", Parse("M 4 14 a 1 1 0 0 1 -.78 -1.63 l 9.9 -10.2 a .5 .5 0 0 1 .86 .46 l -1.92 6.02 A 1 1 0 0 0 13 10 h 7 a 1 1 0 0 1 .78 1.63 l -9.9 10.2 a .5 .5 0 0 1 -.86 -.46 l 1.92 -6.02 A 1 1 0 0 0 11 14 z") },
        };

        public static FrameworkElement Make(string name, double size, Brush color)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new Path {
                Data = Shapes[name],
                Stroke = color,
                StrokeThickness = 1.9,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
            return new Viewbox { Width = size, Height = size, Child = canvas };
        }
    }
}
