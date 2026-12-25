using System.Net;
using NetTurnstile.Windows;

namespace NetTurnstile.Tests;

/// <summary>
/// The parts of blocking that need no firewall: what is written into a rule and read back,
/// and which addresses are refused. Making real rules is covered by tests/ui.
/// </summary>
public class BlockingTests
{
    static readonly DateTimeOffset End = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Theory]
    [InlineData("app", @"C:\Program Files\Some App\app.exe", "Some App")]
    [InlineData("ip", "203.0.113.0/24", "203.0.113.0/24")]
    [InlineData("ip", "2001:db8::1", "2001:db8::1")]
    [InlineData("country", "IS", "Iceland")]
    [InlineData("app", @"C:\a.exe", "Name > with - signs @ 5")]
    public void What_is_written_into_a_rule_is_read_back(string kind, string value, string name)
    {
        Assert.Equal(new BlockRule("0123456789ab", kind, name, value), FirewallBlocker.Parse("NetTurnstile-0123456789ab-out", FirewallBlocker.Describe(kind, value, name, null)));
        Assert.Equal(new BlockRule("0123456789ab", kind, name, value, End), FirewallBlocker.Parse("NetTurnstile-0123456789ab-in", FirewallBlocker.Describe(kind, value, name, End)));
    }

    [Fact]
    public void The_text_of_a_rule_has_a_fixed_form()
    {
        Assert.Equal("country>IS>Iceland", FirewallBlocker.Describe("country", "IS", "Iceland", null));
        Assert.Equal("country@1800000000>IS>Iceland", FirewallBlocker.Describe("country", "IS", "Iceland", End));
        Assert.Equal(@"app>C:\a.exe>A B", FirewallBlocker.Describe("app", @"C:\a.exe", "A|B", null)); // Windows Firewall rejects '|'
    }

    [Fact]
    public void The_rules_of_a_country_spread_over_several_belong_to_one_block()
    {
        var first = FirewallBlocker.Parse("NetTurnstile-0123456789ab-out", "country>CN>China");
        var later = FirewallBlocker.Parse("NetTurnstile-0123456789ab-in7", "country>CN>China");

        Assert.Equal(first, later);
    }

    [Theory]
    [InlineData("NetTurnstile-0123456789ab-out", null)]
    [InlineData("NetTurnstile-0123456789ab-out", "")]
    [InlineData("NetTurnstile-0123456789ab-out", "just a note")]
    [InlineData("NetTurnstile-0123456789ab-out", "app>only two parts")]
    [InlineData("NetTurnstile", "app>C:\\a.exe>A")]
    [InlineData("Some-other-rule-name", "app>C:\\a.exe>A")]
    public void A_rule_that_is_not_in_this_form_is_left_alone(string ruleName, string? description) =>
        Assert.Null(FirewallBlocker.Parse(ruleName, description));

    [Theory]
    [InlineData("ip@>203.0.113.5>203.0.113.5")]
    [InlineData("ip@soon>203.0.113.5>203.0.113.5")]
    [InlineData("ip@-5>203.0.113.5>203.0.113.5")]
    [InlineData("ip@99999999999999999>203.0.113.5>203.0.113.5")] // past the year 9999
    [InlineData("ip@1@2>203.0.113.5>203.0.113.5")]
    public void An_end_time_that_makes_no_sense_counts_as_none(string description)
    {
        var rule = FirewallBlocker.Parse("NetTurnstile-0123456789ab-out", description);

        Assert.Equal(new BlockRule("0123456789ab", "ip", "203.0.113.5", "203.0.113.5"), rule);
    }

    static readonly IPAddress[] Essential = [.. new[] { "127.0.0.1", "::1", "192.168.1.20", "192.168.1.1", "9.9.9.9", "2620:fe::fe" }.Select(IPAddress.Parse)];

    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5")]
    [InlineData("  203.0.113.5 ", "203.0.113.5")]
    [InlineData("203.0.113.5/32", "203.0.113.5")]
    [InlineData("203.0.113.0/24", "203.0.113.0/24")]
    [InlineData("203.0.113.5/24", "203.0.113.0/24")] // any address of a range names the range
    [InlineData("203.0.0.0/8", "203.0.0.0/8")] // the widest IPv4 range accepted
    [InlineData("2001:DB8::1", "2001:db8::1")]
    [InlineData("2001:db8::1/128", "2001:db8::1")]
    [InlineData("2001:db8::/32", "2001:db8::/32")]
    [InlineData("2001::/16", "2001::/16")] // the widest IPv6 range accepted
    [InlineData("192.168.2.0/24", "192.168.2.0/24")] // next to the local network, not in it
    public void An_address_or_range_is_written_the_way_the_firewall_takes_it(string typed, string value) =>
        Assert.Equal(value, FirewallBlocker.CheckAddress(typed, Essential));

    [Theory]
    [InlineData("")]
    [InlineData("example.com")]
    [InlineData("203.0.113")] // would be read as 203.0.0.113
    [InlineData("203.0.113/24")]
    [InlineData("1")]
    [InlineData("010.0.0.1")] // would be read as 8.0.0.1
    [InlineData("203.0.113.05")]
    [InlineData("0x10.1.1.1")]
    [InlineData("203.0.113.256")]
    [InlineData("203.0.113.5/33")]
    [InlineData("203.0.113.5-203.0.113.9")]
    [InlineData("203.0.113.5, 203.0.113.6")]
    public void What_is_not_an_address_is_refused(string typed) =>
        Assert.Contains("valid IP address", Assert.Throws<InvalidOperationException>(() => FirewallBlocker.CheckAddress(typed, Essential)).Message);

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("128.0.0.0/1")]
    [InlineData("202.0.0.0/7")]
    [InlineData("::/0")]
    [InlineData("2000::/3")]
    [InlineData("2000::/15")]
    public void A_range_that_would_block_a_large_part_of_the_internet_is_refused(string typed) =>
        Assert.Contains("too wide", Assert.Throws<InvalidOperationException>(() => FirewallBlocker.CheckAddress(typed, Essential)).Message);

    [Theory]
    [InlineData("192.168.1.1", "192.168.1.1")] // the router
    [InlineData("192.168.1.0/24", "192.168.1.20")] // this PC, the first one found in the range
    [InlineData("192.168.0.0/16", "192.168.1.20")]
    [InlineData("9.9.9.9", "9.9.9.9")] // the DNS server
    [InlineData("9.0.0.0/8", "9.9.9.9")]
    [InlineData("127.0.0.0/8", "127.0.0.1")]
    [InlineData("::1", "::1")]
    [InlineData("2620:fe::/48", "2620:fe::fe")]
    public void A_block_that_would_cut_this_PC_off_is_refused(string typed, string lost)
    {
        var error = Assert.Throws<InvalidOperationException>(() => FirewallBlocker.CheckAddress(typed, Essential));

        Assert.Contains($"That includes {lost} ", error.Message);
    }

    [Fact]
    public void The_programs_Windows_needs_for_its_connection_cannot_be_blocked()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);

        Assert.NotNull(WindowsAppResolver.ProtectedReason(Path.Combine(system, "svchost.exe")));
        Assert.NotNull(WindowsAppResolver.ProtectedReason(Path.Combine(system.ToUpperInvariant(), "LSASS.EXE")));
        Assert.NotNull(WindowsAppResolver.ProtectedReason(Path.Combine(system, "services.exe")));
        Assert.Null(WindowsAppResolver.ProtectedReason(Path.Combine(system, "notepad.exe")));
        Assert.Null(WindowsAppResolver.ProtectedReason(@"C:\Downloads\svchost.exe")); // a program that only borrows the name
        Assert.Null(WindowsAppResolver.ProtectedReason(system + @"-copy\svchost.exe"));
    }
}
