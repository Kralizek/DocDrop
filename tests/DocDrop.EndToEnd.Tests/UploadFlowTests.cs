using System.Text;
using System.Text.Json;

using Microsoft.Playwright;

using static Microsoft.Playwright.Assertions;

namespace DocDrop.EndToEnd.Tests;

[Category("EndToEnd")]
[NonParallelizable]
public class UploadFlowTests
{
    private const string Email = "developer@docdrop.local";
    private const string Password = "Local-Only-Password-1";

    private Uri frontend = null!;
    private IPlaywright playwright = null!;
    private IBrowser browser = null!;
    private string screenshots = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        if (Environment.GetEnvironmentVariable("DOCDROP_E2E_FRONTEND") is not { Length: > 0 } running)
        {
            Assert.Ignore("Run scripts/test-browser.ps1, or set DOCDROP_E2E_FRONTEND for an existing local-mode AppHost.");
            return;
        }

        frontend = new Uri(running);
        screenshots = Path.Combine(TestContext.CurrentContext.WorkDirectory, "screenshots");
        Directory.CreateDirectory(screenshots);

        playwright = await Playwright.CreateAsync();
        browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        if (browser is not null)
        {
            await browser.DisposeAsync();
        }

        playwright?.Dispose();
    }

    private void Log(string line) => File.AppendAllText(Path.Combine(screenshots, "browser.log"), line + Environment.NewLine);

    // Don't retain OAuth codes, presigned query strings or capability tokens in browser diagnostics.
    private static string SafeUrl(string address)
    {
        var uri = new Uri(address);
        return uri.AbsolutePath.StartsWith("/api/shared/", StringComparison.Ordinal)
            ? $"{uri.GetLeftPart(UriPartial.Authority)}/api/shared/[redacted]"
            : uri.GetLeftPart(UriPartial.Path);
    }

    private async Task ScreenshotAsync(IPage page, string name, ILocator? mask = null)
    {
        var path = Path.Combine(screenshots, $"{name}.png");
        await page.ScreenshotAsync(new() { Path = path, FullPage = true, Mask = mask is null ? null : [mask], MaskColor = "#ccc" });
        TestContext.AddTestAttachment(path, name);
    }

    [Test]
    public async Task User_signs_in_uploads_a_document_and_shares_it()
    {
        await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1100, Height = 750 } });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(60_000);
        page.SetDefaultNavigationTimeout(60_000);
        page.Console += (_, message) => Log($"[browser {message.Type}] {message.Text}");
        page.Request += (_, request) => { if (!request.Url.Contains("/_framework/", StringComparison.Ordinal)) { Log($"[request] {request.Method} {SafeUrl(request.Url)}"); } };
        page.RequestFailed += (_, request) => Log($"[request failed] {request.Method} {SafeUrl(request.Url)} {request.Failure}");
        page.Response += (_, response) =>
        {
            if (response.Status >= 400)
            {
                Log($"[http {response.Status}] {response.Request.Method} {SafeUrl(response.Url)}");
            }
        };

        // Every page requires sign-in: the app redirects to the (local) Cognito managed login.
        await page.GotoAsync(frontend.ToString());
        await page.WaitForURLAsync("**/cognito-idp/login**", new() { Timeout = 60_000 });
        await ScreenshotAsync(page, "01-sign-in");

        await page.FillAsync("#username", Email);
        await page.FillAsync("#password", Password);
        await page.Locator("form button, form input[type=submit]").First.ClickAsync();

        var upload = page.Locator("input[type=file]");
        try
        {
            await Expect(upload).ToBeVisibleAsync(new() { Timeout = 30_000 });
        }
        catch
        {
            Log($"[failure] url={SafeUrl(page.Url)}");
            await page.ScreenshotAsync(new() { Path = Path.Combine(screenshots, "zz-failure.png"), Timeout = 10_000 });
            Log("[failure] screenshot taken");
            Log($"[failure] text={await page.Locator("body").InnerTextAsync(new() { Timeout = 5_000 })}");
            throw;
        }
        await Expect(page.GetByText(Email)).ToBeVisibleAsync();
        await ScreenshotAsync(page, "02-signed-in");

        if (Environment.GetEnvironmentVariable("DOCDROP_E2E_UPLOAD_LIMIT") is { } limit)
        {
            var maxSize = int.Parse(limit, System.Globalization.CultureInfo.InvariantCulture);
            await upload.SetInputFilesAsync(new FilePayload { Name = "too-large.txt", MimeType = "text/plain", Buffer = new byte[maxSize + 1] });
            await Expect(page.GetByText($"Documents cannot exceed {maxSize} bytes.")).ToBeVisibleAsync();
        }

        // Direct upload with a presigned URL, then S3 → SQS → Lambda → PostgreSQL, observed by polling.
        var fileName = $"e2e-{Guid.NewGuid():N}.txt";
        await upload.SetInputFilesAsync(new FilePayload { Name = fileName, MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes("hello docdrop\n") });

        var row = page.Locator("tr", new() { HasText = fileName });
        await Expect(row).ToContainTextAsync("Processed", new() { Timeout = 90_000 });
        await Expect(row).ToContainTextAsync("ca54cae7255ee9fc6d598a15ec15c04c7397c273f9d40255d1f97097fa107f09");
        await ScreenshotAsync(page, "03-processed");

        // Share links: signed by the API, resolved anonymously.
        await row.GetByRole(AriaRole.Button, new() { Name = "Share" }).ClickAsync();
        var link = page.Locator("a[href*='/api/shared/']");
        await Expect(link).ToBeVisibleAsync();
        await ScreenshotAsync(page, "04-share-link", link);
        await using var anonymous = await playwright.APIRequest.NewContextAsync();
        var shared = await anonymous.GetAsync((await link.GetAttributeAsync("href"))!);
        using var json = JsonDocument.Parse(await shared.TextAsync());

        Assert.Multiple(() =>
        {
            Assert.That(shared.Status, Is.EqualTo(200));
            Assert.That(json.RootElement.GetProperty("fileName").GetString(), Is.EqualTo(fileName));
            Assert.That(json.RootElement.GetProperty("status").GetString(), Is.EqualTo("Processed"));
        });

        // Sign-out: Blazor's local sign-out, then Cognito's hosted /logout, back to the app, which asks to sign in again.
        var providerSignOut = page.WaitForRequestAsync("**/cognito-idp/logout**");
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        var signOutRequest = await providerSignOut;
        Assert.That(signOutRequest.Url, Does.Contain("logout_uri="));
        await page.WaitForURLAsync("**/cognito-idp/login**");
        await Expect(page.Locator("#username")).ToBeVisibleAsync();
        await ScreenshotAsync(page, "05-signed-out");

    }
}
