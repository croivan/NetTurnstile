using System.Net;

namespace NetTurnstile.Tests;

/// <summary>Reading the tables nettop prints on a Mac.</summary>
public class NettopReaderTests
{
    const string Header = ",bytes_in,bytes_out,";

    readonly List<NetEvent> events = [];
    readonly List<int> gone = [];
    readonly NettopReader reader;

    public NettopReaderTests() => reader = new(events.Add, gone.Add);

    static string Line(string name, long down, long up) => $"{name},{down},{up},";

    /// <summary>Prints one table and lets it be counted, and returns what it reported.</summary>
    NetEvent[] Table(params string[] lines)
    {
        events.Clear();
        reader.Read(Header);
        foreach (var line in lines) reader.Read(line);
        reader.EndTable();
        return [.. events];
    }

    static NetEvent Event(int pid, string ip, int port, bool udp, bool down, int bytes) => new(pid, IPAddress.Parse(ip), port, udp, down, bytes);

    [Fact]
    public void What_was_transferred_before_the_first_table_does_not_count()
    {
        Assert.Empty(Table(Line("firefox.5356", 9000, 800), Line("tcp4 192.168.1.20:52429<->203.0.113.1:443", 9000, 800)));
        Assert.Equal([Event(5356, "203.0.113.1", 443, false, true, 500), Event(5356, "203.0.113.1", 443, false, false, 20)],
            Table(Line("firefox.5356", 9500, 820), Line("tcp4 192.168.1.20:52429<->203.0.113.1:443", 9500, 820)));
        Assert.Empty(Table(Line("firefox.5356", 9500, 820), Line("tcp4 192.168.1.20:52429<->203.0.113.1:443", 9500, 820)));
    }

    [Fact]
    public void A_connection_that_opens_later_counts_from_its_first_byte()
    {
        Table(Line("curl.77", 0, 0));
        Assert.Equal([Event(77, "203.0.113.5", 80, false, true, 1200), Event(77, "203.0.113.5", 80, false, false, 90)],
            Table(Line("curl.77", 1200, 90), Line("tcp4 192.168.1.20:50000<->203.0.113.5:80", 1200, 90)));
    }

    [Fact]
    public void A_table_counts_when_the_next_header_arrives()
    {
        Table(Line("curl.77", 0, 0));
        reader.Read(Header);
        reader.Read(Line("curl.77", 10, 0));
        reader.Read(Line("tcp4 192.168.1.20:50000<->203.0.113.5:80", 10, 0));
        Assert.Empty(events);
        reader.Read(Header);
        Assert.Equal([Event(77, "203.0.113.5", 80, false, true, 10)], events);
    }

    [Theory]
    [InlineData("tcp6 2001:db8::20.50000<->2001:db8:42::1a.443", "2001:db8:42::1a", 443, false)]
    [InlineData("udp6 fe80::1%en0.546<->fe80::2%en0.547", "fe80::2", 547, true)]
    [InlineData("tcp6 ::ffff:192.168.1.20.50000<->::ffff:203.0.113.9.443", "203.0.113.9", 443, false)]
    [InlineData("udp4 192.168.1.20:60000<->203.0.113.9:443", "203.0.113.9", 443, true)]
    [InlineData("quic4 192.168.1.20:62550<->203.0.113.9:443", "203.0.113.9", 443, true)]
    [InlineData("quic6 2001:db8::20.50000<->2001:db8:42::1a.443", "2001:db8:42::1a", 443, true)]
    [InlineData("udp4 *:5353<->*:*", "0.0.0.0", 0, true)]
    [InlineData("udp6 *.5353<->*.*", "0.0.0.0", 0, true)]
    [InlineData("udp6 ::.5353<->*.*", "0.0.0.0", 0, true)]
    public void Addresses_are_read_in_every_form(string connection, string ip, int port, bool udp)
    {
        Table(Line("app.9", 0, 0));
        Assert.Equal([Event(9, ip, port, udp, true, 7)], Table(Line("app.9", 7, 0), Line(connection, 7, 0)));
    }

    [Theory]
    [InlineData("tcp4 127.0.0.1:631<->127.0.0.1:50000")]
    [InlineData("tcp6 ::1.631<->::1.50000")]
    [InlineData("udp4 127.0.0.1:123<->*:*")]
    [InlineData("udp6 ::1.123<->*.*")]
    [InlineData("tcp4 192.168.1.20:50000<->192.168.1.20:8080")]
    [InlineData("tcp4 *:22<->*:*")]
    [InlineData("tcp6 *.22<->*.*")]
    [InlineData("tcp4 192.168.1.20:50000<->nonsense")]
    public void What_stays_on_this_Mac_or_only_waits_is_left_out(string connection)
    {
        Table(Line("app.9", 0, 0));
        Assert.Empty(Table(Line("app.9", 7, 7), Line(connection, 7, 7)));
    }

    [Fact]
    public void Each_connection_belongs_to_the_process_above_it()
    {
        Table(Line("one.1", 0, 0), Line("two.2", 0, 0));
        Assert.Equal([Event(1, "203.0.113.1", 443, false, true, 5), Event(2, "203.0.113.1", 443, false, true, 6)],
            Table(Line("one.1", 5, 0), Line("tcp4 192.168.1.20:1001<->203.0.113.1:443", 5, 0), Line("two.2", 6, 0), Line("tcp4 192.168.1.20:1002<->203.0.113.1:443", 6, 0)));
    }

    [Theory]
    [InlineData("com.apple.WebKi.812", 812)]
    [InlineData("My App, Inc.813", 813)]
    [InlineData("kernel_task.0", 0)]
    public void Process_names_may_hold_dots_spaces_and_commas(string name, int pid)
    {
        Table(Line("other.5", 0, 0));
        Assert.Equal([Event(pid, "203.0.113.1", 443, false, true, 5)], Table(Line(name, 5, 0), Line("tcp4 192.168.1.20:1001<->203.0.113.1:443", 5, 0)));
    }

    [Fact]
    public void A_new_socket_in_the_place_of_a_closed_one_starts_from_zero()
    {
        const string Dns = "udp4 192.168.1.20:5000<->203.0.113.53:53";
        Table(Line("app.9", 1000, 0), Line(Dns, 1000, 0));
        Assert.Empty(Table(Line("app.9", 40, 0), Line(Dns, 40, 0)));
        Assert.Equal([Event(9, "203.0.113.53", 53, true, true, 10)], Table(Line("app.9", 50, 0), Line(Dns, 50, 0)));
    }

    [Fact]
    public void A_connection_missing_from_one_table_is_not_counted_twice()
    {
        const string Web = "tcp4 192.168.1.20:5000<->203.0.113.1:443";
        Table(Line("app.9", 1000, 0), Line(Web, 1000, 0));
        Table(Line("app.9", 1000, 0));
        Assert.Equal([Event(9, "203.0.113.1", 443, false, true, 1)], Table(Line("app.9", 1001, 0), Line(Web, 1001, 0)));
    }

    [Fact]
    public void Sockets_that_look_the_same_are_added_up()
    {
        const string Any = "udp4 *:5353<->*:*";
        Table(Line("mdns.9", 30, 0), Line(Any, 10, 0), Line(Any, 20, 0));
        Assert.Equal([Event(9, "0.0.0.0", 0, true, true, 5)], Table(Line("mdns.9", 35, 0), Line(Any, 12, 0), Line(Any, 23, 0)));
    }

    [Fact]
    public void A_process_that_is_no_longer_listed_has_ended()
    {
        Table(Line("one.1", 0, 0), Line("two.2", 0, 0));
        Assert.Empty(gone);
        Table(Line("two.2", 0, 0));
        Assert.Equal([1], gone);
        Table(Line("two.2", 0, 0));
        Assert.Equal([1], gone);
    }

    [Fact]
    public void More_than_two_gigabytes_in_one_second_are_split()
    {
        Table(Line("app.9", 0, 0));
        var got = Table(Line("app.9", 5_000_000_000, 0), Line("tcp4 192.168.1.20:5000<->203.0.113.1:443", 5_000_000_000, 0));
        Assert.Equal(5_000_000_000, got.Sum(e => (long)e.Bytes));
        Assert.All(got, e => Assert.True(e.Bytes > 0));
    }

    [Fact]
    public void The_columns_are_found_by_their_headings()
    {
        void Print(int down) { reader.Read("time,,interface,state,bytes_in,bytes_out,rx_dupe,"); reader.Read($"12:00:00.0,app.9,,,{down},0,0,"); reader.Read($"12:00:00.0,tcp4 192.168.1.20:5000<->203.0.113.1:443,en0,Established,{down},0,3,"); }
        Print(100);
        Print(150);
        reader.EndTable();
        Assert.Equal([Event(9, "203.0.113.1", 443, false, true, 50)], events);
    }

    [Fact]
    public void Sockets_without_numbers_do_not_disturb_the_rest()
    {
        Table("airportd.187,0,0,");
        Assert.Equal([Event(187, "203.0.113.1", 443, false, true, 5)], Table("airportd.187,5,0,", "udp6 *.*<->*.*,,,", "udp4 *:*<->*:*,,,", "tcp4 192.168.1.20:5000<->203.0.113.1:443,5,0,"));
    }

    [Fact]
    public void Lines_that_make_no_sense_are_skipped()
    {
        reader.Read("");
        reader.Read("tcp4 192.168.1.20:5000<->203.0.113.1:443,1,1,");
        reader.EndTable();
        Table(Line("app.9", 0, 0));
        Assert.Empty(Table("", "garbage", Line("no number", 1, 1), Line("tcp4 192.168.1.20:5000<->203.0.113.1:443", 1, 1)));
    }
}
