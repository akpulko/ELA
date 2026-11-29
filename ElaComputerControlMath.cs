using System.Drawing;

namespace Ela.Desktop;

/// <summary>Pure, validated coordinate mapping used by Windows mouse actions.</summary>
internal static class ElaComputerControlMath
{
    internal static Point ToScreenPoint(int left, int top, int width, int height, int x, int y)
    {
        if (x is < 0 or > 1000 || y is < 0 or > 1000)
            throw new InvalidOperationException("Mauskoordinaten müssen zwischen 0 und 1000 liegen.");
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Das Zielfenster hat keine gültige Größe.");

        // Win32 RECT.Right and RECT.Bottom are exclusive; 1000 must land on the last pixel.
        var screenX = checked((int)(left + (long)(width - 1) * x / 1000));
        var screenY = checked((int)(top + (long)(height - 1) * y / 1000));
        return new Point(screenX, screenY);
    }
}
