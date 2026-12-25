using System.Globalization;

namespace NetTurnstile.Tests;

/// <summary>Sizes and speeds as the tray icon and notifications show them.</summary>
public class FormatTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(999, "999 B")]
    [InlineData(1000, "1 KB")]
    [InlineData(1500, "1.5 KB")]
    [InlineData(1_260_000, "1.3 MB")]
    [InlineData(2_000_000_000, "2 GB")]
    [InlineData(5e12, "5 TB")]
    [InlineData(5e15, "5000 TB")] // there is no larger unit
    public void Sizes_use_decimal_units(double bytes, string text) => Assert.Equal(text, Format.Size(bytes));

    [Theory]
    [InlineData(0, false, "0")]
    [InlineData(-5, false, "0")]
    [InlineData(0, true, "0")]
    [InlineData(800, false, "800 B/s")]
    [InlineData(1500, false, "1.5 KB/s")]
    [InlineData(100, true, "800 bit/s")]
    [InlineData(1500, true, "12 kbit/s")]
    [InlineData(12_500_000, true, "100 Mbit/s")]
    [InlineData(2.5e9, true, "20 Gbit/s")]
    public void Speeds_come_in_bytes_or_bits(double bytesPerSecond, bool bits, string text) => Assert.Equal(text, Format.Rate(bytesPerSecond, bits));

    [Fact]
    public void The_decimal_point_does_not_depend_on_the_language_of_Windows()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("hr-HR"); // writes 1,5
            Assert.Equal("1.5 KB", Format.Size(1500));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }
}
