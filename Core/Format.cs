using System.Globalization;

namespace NetTurnstile.Core;

/// <summary>The same units the interface shows, for text outside it: the tray icon and notifications.</summary>
public static class Format
{
    static readonly string[] Sizes = ["B", "KB", "MB", "GB", "TB"], BitRates = ["bit/s", "kbit/s", "Mbit/s", "Gbit/s"];

    public static string Size(double bytes) => Scale(bytes, Sizes);

    public static string Rate(double bytesPerSecond, bool bits) =>
        bytesPerSecond <= 0 ? "0" : bits ? Scale(bytesPerSecond * 8, BitRates) : Scale(bytesPerSecond, Sizes) + "/s";

    static string Scale(double value, string[] units)
    {
        var i = 0;
        while (value >= 1000 && i < units.Length - 1) { value /= 1000; i++; }
        return value.ToString(i == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + units[i];
    }
}
