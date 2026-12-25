#if DEBUG // only a Debug build of the app lets a test answer in place of GitHub
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetTurnstile.Tests;

/// <summary>The question about the newest version, with a local server standing in for GitHub.</summary>
public sealed class UpdateCheckTests : IDisposable
{
    const string Variable = "NETTURNSTILE_UPDATE_URL";

    readonly TcpListener server = new(IPAddress.Loopback, 0);
    readonly string? before = Environment.GetEnvironmentVariable(Variable);

    public UpdateCheckTests()
    {
        server.Start();
        Environment.SetEnvironmentVariable(Variable, $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/latest");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Variable, before);
        server.Dispose();
    }

    /// <summary>Asks once, answers with the given status and body, and returns the request together with the outcome.</summary>
    async Task<(string Request, Version? Latest)> Ask(string status, string body)
    {
        var asking = UpdateCheck.LatestAsync();
        using var client = await server.AcceptTcpClientAsync();
        using var stream = client.GetStream();
        var request = new StringBuilder();
        var buffer = new byte[4096];
        while (!request.ToString().Contains("\r\n\r\n"))
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0) break;
            request.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }
        var bytes = Encoding.UTF8.GetBytes(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(bytes);
        client.Client.Shutdown(SocketShutdown.Send);
        return (request.ToString(), await asking);
    }

    [Fact]
    public async Task The_tag_of_the_newest_release_is_its_version()
    {
        var (request, latest) = await Ask("200 OK", """{"tag_name":"v1.2.3","name":"NetTurnstile 1.2.3"}""");

        Assert.Equal(new Version(1, 2, 3), latest);
        Assert.StartsWith("GET /latest HTTP/1.1", request);
        Assert.Contains("User-Agent: NetTurnstile", request); // GitHub refuses requests that do not say who asks
        Assert.Contains("application/vnd.github+json", request);
    }

    [Theory]
    [InlineData("""{"tag_name":"1.2.3"}""", "1.2.3")] // a tag without the v
    [InlineData("""{"tag_name":"v10.0"}""", "10.0")]
    [InlineData("""{"tag_name":"nightly"}""", null)] // not a version: nothing to offer
    [InlineData("""{"tag_name":"v1.2.3-beta"}""", null)]
    [InlineData("""{"tag_name":null}""", null)]
    public async Task Only_a_tag_that_is_a_version_counts(string body, string? version)
    {
        var (_, latest) = await Ask("200 OK", body);

        Assert.Equal(version == null ? null : Version.Parse(version), latest);
    }

    [Fact]
    public async Task Nothing_published_yet_is_not_an_error()
    {
        var (_, latest) = await Ask("404 Not Found", """{"message":"Not Found"}""");

        Assert.Null(latest);
    }

    [Theory]
    [InlineData("500 Internal Server Error", "oops")]
    [InlineData("403 Forbidden", """{"message":"rate limit exceeded"}""")]
    public async Task A_refusal_or_failure_of_the_server_is_reported(string status, string body) =>
        await Assert.ThrowsAsync<HttpRequestException>(() => Ask(status, body));

    [Theory]
    [InlineData("<html>")]
    [InlineData("""{"name":"no tag here"}""")]
    public async Task An_answer_that_cannot_be_understood_is_reported(string body) =>
        await Assert.ThrowsAnyAsync<Exception>(() => Ask("200 OK", body));
}
#endif
