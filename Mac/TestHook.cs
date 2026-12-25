using System.Diagnostics;
using NetTurnstile.Core;
using WebKit;

namespace NetTurnstile.Mac;

/// <summary>
/// Lets a test drive the page. A Debug build started with NETTURNSTILE_TEST_SCRIPT runs the steps in that file one after another
/// and then quits. The file holds blocks that start with a line "// step: name". Each is the body of an async function: what it
/// returns is printed as passed, what it throws as failed, and a picture of the window's page is saved next to the file.
/// Release builds do none of this.
/// </summary>
static class TestHook
{
    [Conditional("DEBUG")]
    public static void Start(Session session, WKWebView web)
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("NETTURNSTILE_TEST_SCRIPT") is { } file) _ = Run(file, session, web);
#endif
    }

#if DEBUG
    static async Task Run(string file, Session session, WKWebView web)
    {
        var failed = 0;
        try
        {
            for (var i = 0; !session.Ready; i++)
            {
                if (i == 100) throw new TimeoutException("the page did not load: " + await web.EvaluateJavaScriptAsync("document.URL + ' ' + document.readyState + ' ' + typeof receive + ' ' + document.title"));
                await Task.Delay(200);
            }
            const string Mark = "// step: ";
            foreach (var block in (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n").Split(Mark).Skip(1))
            {
                var name = block[..block.IndexOf('\n')];
                try
                {
                    var result = await web.CallAsyncJavaScriptAsync(block[name.Length..], new NSDictionary<NSString, NSObject>(), null, WKContentWorld.Page);
                    Console.WriteLine($"PASS  {name}  — {result}");
                }
                catch (NSErrorException ex)
                {
                    failed++;
                    Console.WriteLine($"FAIL  {name}  — {ex.Error.UserInfo["WKJavaScriptExceptionMessage"] ?? ex.Error}");
                }
                await Picture(web, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, $"{name.Replace(' ', '-')}.png"));
            }
        }
        catch (Exception ex) { failed++; Console.WriteLine("FAIL  " + ex); }
        Console.WriteLine($"{failed} failed");
        Environment.ExitCode = failed == 0 ? 0 : 1;
        NSApplication.SharedApplication.Terminate(web); // ends the process with that code
    }

    static async Task Picture(WKWebView web, string file)
    {
        using var image = await web.TakeSnapshotAsync(new WKSnapshotConfiguration());
        using var bitmap = new NSBitmapImageRep(image.AsTiff()!);
        bitmap.RepresentationUsingTypeProperties(NSBitmapImageFileType.Png)!.Save(NSUrl.CreateFileUrl(file, null), true);
    }
#endif
}
