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
        // The AppHost must already be running with DocDrop:Identity:Mode=Local: Floci provides S3, SQS and
        // Cognito, so no AWS account is involved. See README: "Browser tests".
        if (Environment.GetEnvironmentVariable("DOCDROP_E2E_FRONTEND") is not { Length: > 0 } running)
        {
            Assert.Ignore("Set DOCDROP_E2E_FRONTEND (for example http://localhost:5280) to run browser tests against a running AppHost.");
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

    private async Task ScreenshotAsync(IPage page, string name)
    {
        var path = Path.Combine(screenshots, $"{name}.png");
        await page.ScreenshotAsync(new() { Path = path, FullPage = true });
        TestContext.AddTestAttachment(path, name);
    }

    [Test]
    public async Task User_signs_in_uploads_a_document_and_shares_it()
    {
        var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1100, Height = 750 } });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(60_000);
        page.SetDefaultNavigationTimeout(60_000);
        page.Console += (_, message) => Log($"[browser {message.Type}] {message.Text}");
        page.Request += (_, request) => { if (!request.Url.Contains("/_framework/", StringComparison.Ordinal)) { Log($"[request] {request.Method} {request.Url}"); } };
        page.RequestFailed += (_, request) => Log($"[request failed] {request.Method} {request.Url} {request.Failure}");
        page.Response += (_, response) =>
        {
            if (response.Status >= 400)
            {
                Log($"[http {response.Status}] {response.Request.Method} {response.Url}");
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
            Log($"[failure] url={page.Url}");
            await page.ScreenshotAsync(new() { Path = Path.Combine(screenshots, "zz-failure.png"), Timeout = 10_000 });
            Log("[failure] screenshot taken");
            Log($"[failure] text={await page.Locator("body").InnerTextAsync(new() { Timeout = 5_000 })}");
            throw;
        }
        await Expect(page.GetByText(Email)).ToBeVisibleAsync();
        await ScreenshotAsync(page, "02-signed-in");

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
        await ScreenshotAsync(page, "04-share-link");

        var anonymous = await playwright.APIRequest.NewContextAsync();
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

        await context.DisposeAsync();
    }
}
