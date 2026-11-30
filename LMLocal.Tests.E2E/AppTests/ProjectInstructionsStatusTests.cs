namespace LMLocal.Tests.E2E.AppTests;

/// <summary>Project instructions line in the tools mode status tip.</summary>
[TestFixture]
public partial class ProjectInstructionsStatusTests : AppTestBase
{
    private const string ToolsModeStatus = "#tools-mode-status";

    [GeneratedRegex(@"Project instructions: AGENTS\.md \(1200 characters\)")]
    private static partial Regex FileLineRegex();

    [GeneratedRegex("Project instructions")]
    private static partial Regex AnyLineRegex();

    [GeneratedRegex(@"Project instructions: AGENTS\.md \(truncated, first 40000 of 52000 characters\)")]
    private static partial Regex TruncatedLineRegex();

    [GeneratedRegex(@"Project instructions: AGENTS\.md \(cannot read: the file is locked\)")]
    private static partial Regex ErrorLineRegex();

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_TipNamesTheInstructionFile()
    {
        await GotoWithMockAsync("webview-mock-streaming.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await InstallHostAsync("JSON.stringify({ fileName: 'AGENTS.md', size: 1200, used: 1200, truncated: false })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", FileLineRegex(), new() { Timeout = 5000 });
        await Expect(Page.Locator(ToolsModeStatus)).Not.ToContainTextAsync("AGENTS.md");
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_WithoutAnInstructionFile_TipHasNoLine()
    {
        await GotoWithMockAsync("webview-mock-streaming.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await InstallHostAsync("null");

        await SendAsync();

        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 5000 });
        await Expect(Page.Locator(ToolsModeStatus))
            .Not.ToHaveAttributeAsync("data-tooltip", AnyLineRegex());
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_TruncatedFile_TipSaysHowMuchWentIn()
    {
        await GotoWithMockAsync("webview-mock-streaming.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await InstallHostAsync("JSON.stringify({ fileName: 'AGENTS.md', size: 52000, used: 40000, truncated: true })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", TruncatedLineRegex(), new() { Timeout = 5000 });
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_UnreadableFile_TipShowsTheError()
    {
        await GotoWithMockAsync("webview-mock-streaming.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await InstallHostAsync("JSON.stringify({ fileName: 'AGENTS.md', size: 0, used: 0, truncated: false, error: 'the file is locked' })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", ErrorLineRegex(), new() { Timeout = 5000 });
    }

    private async Task SendAsync()
    {
        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
    }

    /// <summary>Merges GetProjectInstructionsInfoAsync into the mock host controller.</summary>
    private async Task InstallHostAsync(string infoExpression)
    {
        await Page.EvaluateAsync(
            "() => { window.__hostOverride = Object.assign({}, window.__hostOverride, {" +
            "  GetProjectInstructionsInfoAsync: async () => " + infoExpression +
            "}); }");
    }
}
