using System.IO.Compression;
using System.Net;
using System.Text;

namespace NetTurnstile.Tests;

/// <summary>Which country an address is in, from a small list made up for the test.</summary>
public class CountryDataTests : InFolder
{
    const string List = """
        # 2026-01-15
        130.208.0.0,130.208.255.255,IS
        1.0.0.0,1.0.0.255,AU
        1.0.1.0,1.0.3.255,CN

        8.8.8.0,8.8.8.255,US
        2a00:1450::,2a00:1450:ffff:ffff:ffff:ffff:ffff:ffff,IE
        2001:4860::,2001:4860:ffff:ffff:ffff:ffff:ffff:ffff,US
        """;

    static MemoryStream Packed(string text)
    {
        var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, true)) gzip.Write(Encoding.ASCII.GetBytes(text.ReplaceLineEndings("\n")));
        bytes.Position = 0;
        return bytes;
    }

    static CountryData Data(string text = List) => CountryData.Read(Packed(text));

    string Saved(string name, string text)
    {
        var file = Path.Combine(Dir, name);
        File.WriteAllBytes(file, Packed(text).ToArray());
        return file;
    }

    [Fact]
    public void The_list_knows_its_date_and_size()
    {
        var data = Data();

        Assert.Equal(new DateOnly(2026, 1, 15), data.Date);
        Assert.Equal(5, data.Countries);
        Assert.Equal(6, data.Ranges);
    }

    [Theory]
    [InlineData("130.208.0.0", "IS")] // the first address of a range
    [InlineData("130.208.165.186", "IS")]
    [InlineData("130.208.255.255", "IS")] // and the last
    [InlineData("130.209.0.0", null)] // just past it
    [InlineData("130.207.255.255", null)] // just before it
    [InlineData("1.0.0.255", "AU")]
    [InlineData("1.0.1.0", "CN")] // ranges that touch
    [InlineData("1.0.4.0", null)]
    [InlineData("8.8.8.8", "US")]
    [InlineData("0.255.255.255", "local")]
    [InlineData("223.255.255.255", null)] // after the last range
    [InlineData("2a00:1450:4001:81b::200e", "IE")]
    [InlineData("2001:4860:4860::8888", "US")]
    [InlineData("2001:4861::", null)]
    [InlineData("2000::1", null)] // before the first range
    [InlineData("::ffff:130.208.165.186", "IS")] // an IPv4 address written as IPv6
    [InlineData("::ffff:192.168.1.1", "local")]
    public void An_address_is_found_in_its_range(string address, string? country) =>
        Assert.Equal(country, Data().Find(IPAddress.Parse(address)));

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("127.0.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("169.254.10.10")]
    [InlineData("100.64.0.1")] // shared by providers
    [InlineData("100.127.255.255")]
    [InlineData("224.0.0.251")] // multicast
    [InlineData("255.255.255.255")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("ff02::fb")]
    public void Addresses_that_belong_to_no_country_are_local(string address) =>
        Assert.Equal(CountryData.Local, Data().Find(IPAddress.Parse(address)));

    [Theory]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("192.169.0.1")]
    [InlineData("169.253.0.1")]
    [InlineData("11.0.0.1")]
    public void Public_addresses_next_to_the_private_blocks_are_not_local(string address) =>
        Assert.Null(Data().Find(IPAddress.Parse(address)));

    [Fact]
    public void The_ranges_of_a_country_cover_both_kinds_of_addresses()
    {
        var data = Data();

        Assert.Equal(["8.8.8.0-8.8.8.255", "2001:4860::-2001:4860:ffff:ffff:ffff:ffff:ffff:ffff"], data.RangesOf("US").Select(r => r.ToString()));
        Assert.Equal(["1.0.1.0-1.0.3.255"], data.RangesOf("CN").Select(r => r.ToString()));
        Assert.Empty(data.RangesOf("XX"));
        Assert.Empty(data.RangesOf("us")); // codes are upper case, as in the list
    }

    [Theory]
    [InlineData("1.0.0.0,1.0.0.255,AU")] // no date line
    [InlineData("# 15.01.2026\n1.0.0.0,1.0.0.255,AU")]
    [InlineData("# 2026-01-15\n1.0.0.0,1.0.0.255")] // no country
    [InlineData("# 2026-01-15\n1.0.0.0,1.0.0.255,AUS")]
    [InlineData("# 2026-01-15\n1.0.0.0,1.0.0.255,A")]
    [InlineData("# 2026-01-15\n1.0.0.0;1.0.0.255;AU")]
    [InlineData("# 2026-01-15\nnot.an.address,1.0.0.255,AU")]
    [InlineData("# 2026-01-15\n1.0.0.0,nonsense,AU")]
    [InlineData("# 2026-01-15\n1.0.0.255,1.0.0.0,AU")] // ends before it starts
    [InlineData("# 2026-01-15\n1.0.0.0,2001:4860::,AU")] // two kinds of addresses in one range
    [InlineData("")]
    public void A_damaged_list_is_refused(string text) =>
        Assert.Throws<InvalidDataException>(() => Data(text));

    [Fact]
    public void Something_that_is_not_a_packed_file_is_refused() =>
        Assert.Throws<InvalidDataException>(() => CountryData.Read(new MemoryStream(Encoding.ASCII.GetBytes(List))));

    [Fact]
    public void An_empty_list_finds_nothing_but_local_addresses()
    {
        var data = Data("# 2026-01-15\n");

        Assert.Equal((0, 0), (data.Countries, data.Ranges));
        Assert.Null(data.Find(IPAddress.Parse("8.8.8.8")));
        Assert.Null(data.Find(IPAddress.Parse("2001:4860:4860::8888")));
        Assert.Equal(CountryData.Local, data.Find(IPAddress.Parse("10.0.0.1")));
    }

    [Fact]
    public void Of_several_copies_the_newest_readable_one_is_used()
    {
        var shipped = Saved("shipped.gz", "# 2026-01-15\n8.8.8.0,8.8.8.255,US");
        var downloaded = Saved("downloaded.gz", "# 2026-02-20\n8.8.8.0,8.8.8.255,CA");
        var damaged = Path.Combine(Dir, "damaged.gz");
        File.WriteAllText(damaged, "# 2026-12-31 this is no packed file");
        var missing = Path.Combine(Dir, "missing.gz");

        Assert.Equal("CA", CountryData.Load(shipped, downloaded)!.Find(IPAddress.Parse("8.8.8.8")));
        Assert.Equal("CA", CountryData.Load(downloaded, shipped)!.Find(IPAddress.Parse("8.8.8.8")));
        Assert.Equal(new DateOnly(2026, 1, 15), CountryData.Load(missing, damaged, shipped)!.Date);
        Assert.Null(CountryData.Load(missing, damaged));
        Assert.Null(CountryData.Load());
    }
}

/// <summary>Cutting single addresses out of ranges: how this PC's router and DNS stay reachable when their country is blocked.</summary>
public class AddressRangeTests
{
    static AddressRange Range(string first, string last)
    {
        var (a, v6) = AddressRange.Number(IPAddress.Parse(first));
        return new AddressRange(a, AddressRange.Number(IPAddress.Parse(last)).Value, v6);
    }

    static string[] Without(AddressRange[] ranges, out int cut, params string[] keep) =>
        [.. AddressRange.Without(ranges, keep.Select(IPAddress.Parse), out cut).Select(r => r.ToString())];

    [Fact]
    public void A_range_is_written_the_way_a_firewall_takes_it()
    {
        Assert.Equal("8.8.8.0-8.8.8.255", Range("8.8.8.0", "8.8.8.255").ToString());
        Assert.Equal("8.8.8.8", Range("8.8.8.8", "8.8.8.8").ToString());
        Assert.Equal("2001:db8::-2001:db8::ffff", Range("2001:db8::", "2001:db8::ffff").ToString());
        Assert.Equal("0.0.0.0-255.255.255.255", Range("0.0.0.0", "255.255.255.255").ToString());
    }

    [Fact]
    public void An_address_in_the_middle_splits_its_range_in_two()
    {
        var left = Without([Range("8.8.8.0", "8.8.8.255"), Range("9.9.9.0", "9.9.9.255")], out var cut, "8.8.8.8");

        Assert.Equal(1, cut);
        Assert.Equal(["8.8.8.0-8.8.8.7", "8.8.8.9-8.8.8.255", "9.9.9.0-9.9.9.255"], left);
    }

    [Fact]
    public void An_address_at_either_end_shortens_the_range()
    {
        Assert.Equal(["8.8.8.1-8.8.8.255"], Without([Range("8.8.8.0", "8.8.8.255")], out _, "8.8.8.0"));
        Assert.Equal(["8.8.8.0-8.8.8.254"], Without([Range("8.8.8.0", "8.8.8.255")], out _, "8.8.8.255"));
    }

    [Fact]
    public void A_range_of_one_address_disappears()
    {
        Assert.Empty(Without([Range("8.8.8.8", "8.8.8.8")], out var cut, "8.8.8.8"));
        Assert.Equal(1, cut);
    }

    [Fact]
    public void Several_addresses_can_come_out_of_the_same_range()
    {
        var left = Without([Range("8.8.8.0", "8.8.8.255")], out var cut, "8.8.8.8", "8.8.8.9", "8.8.8.200", "8.8.8.8");

        Assert.Equal(3, cut); // the one named twice counts once
        Assert.Equal(["8.8.8.0-8.8.8.7", "8.8.8.10-8.8.8.199", "8.8.8.201-8.8.8.255"], left);
    }

    [Fact]
    public void Addresses_outside_change_nothing()
    {
        var left = Without([Range("8.8.8.0", "8.8.8.255")], out var cut, "8.8.9.0", "8.8.7.255", "192.168.1.1", "::1");

        Assert.Equal(0, cut);
        Assert.Equal(["8.8.8.0-8.8.8.255"], left);
    }

    [Fact]
    public void The_two_kinds_of_addresses_are_kept_apart()
    {
        // ::808:808 is the same number as 8.8.8.8, but not the same address.
        var ranges = new[] { Range("8.8.8.0", "8.8.8.255"), Range("::808:800", "::808:8ff") };

        Assert.Equal(["8.8.8.0-8.8.8.255", "::8.8.8.0-::8.8.8.7", "::8.8.8.9-::8.8.8.255"], Without(ranges, out var cut, "::808:808"));
        Assert.Equal(1, cut);
        Assert.Equal(["8.8.8.0-8.8.8.7", "8.8.8.9-8.8.8.255", "::8.8.8.0-::8.8.8.255"], Without(ranges, out _, "::ffff:8.8.8.8")); // IPv4 written as IPv6
    }

    [Fact]
    public void An_address_becomes_a_number_that_orders_like_the_address()
    {
        Assert.Equal(((UInt128)0x08080808, false), AddressRange.Number(IPAddress.Parse("8.8.8.8")));
        Assert.Equal(((UInt128)0x08080808, false), AddressRange.Number(IPAddress.Parse("::ffff:8.8.8.8")));
        Assert.Equal(((UInt128)1, true), AddressRange.Number(IPAddress.IPv6Loopback));
        Assert.True(AddressRange.Number(IPAddress.Parse("2001:db8::1")).Value < AddressRange.Number(IPAddress.Parse("2001:db8:0:1::")).Value);
    }
}
