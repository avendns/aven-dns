using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexus.Aurora;

internal static class ProviderBrand
{
    private static readonly ImageSource Generic = MakeGeneric();
    internal static ImageSource Get(string? providerId) => Generic;

    private static ImageSource MakeGeneric()
    {
        var line = new Pen(Brushes.LightSkyBlue, 1.6);
        var globe = new DrawingGroup();
        using (var d = globe.Open())
        {
            d.DrawEllipse(null, line, new System.Windows.Point(12, 12), 9, 9);
            d.DrawEllipse(null, line, new System.Windows.Point(12, 12), 4, 9);
            d.DrawLine(line, new System.Windows.Point(3, 12), new System.Windows.Point(21, 12));
        }
        var image = new DrawingImage(globe);
        image.Freeze();
        return image;
    }
}
