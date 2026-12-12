namespace LMLocal.Tests.E2E.AppTests;

[TestFixture]
public class ScriptsSettingsTests : AppTestBase
{
    private const string ReadySandbox = "{ State: 'Ready', Text: 'Isolation works.', IsRunning: false }";
    private static readonly string[] ApprovalModes = { "ask", "session", "allow" };
    private const string FailedSandbox = "{ State: 'Failed', Text: 'AppContainer is not available (0x80070005).', IsRunning: false }";

    [Test]
    [Category("ScriptsSettings")]
    public async Task Open_FromTheMenu_ShowsTheDialog()
    {
        await StartAsync(Config(enabled: false));

        var dialog = await OpenDialogAsync();

        await Expect(dialog.Locator(".modal-header")).ToHaveTextAsync("C# Scripts (Beta)");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Configuration_IsShownOnlyWhileScriptsAreEnabled()
    {
        await StartAsync(Config(enabled: false));

        var dialog = await OpenDialogAsync();
        var config = dialog.Locator("#scripts-dialog-config-container");

        await Expect(config).ToBeHiddenAsync();

        await dialog.Locator("label.checkbox-container:has(#scripts-dialog-enable-checkbox)").ClickAsync();
        await Expect(config).ToBeVisibleAsync(new() { Timeout = 2000 });

        await dialog.Locator("label.checkbox-container:has(#scripts-dialog-enable-checkbox)").ClickAsync();
        await Expect(config).ToBeHiddenAsync(new() { Timeout = 2000 });
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ApprovalMode_OffersTheThreeModesAndShowsTheStoredOne()
    {
        await StartAsync(Config(approvalMode: "session"));

        var dialog = await OpenDialogAsync();
        var mode = dialog.Locator("#scripts-dialog-approval-mode");

        var values = await mode.Locator("option").EvaluateAllAsync<string[]>("els => els.map(el => el.value)");
        Assert.That(values, Is.EqualTo(ApprovalModes));
        await Expect(mode).ToHaveValueAsync("session", new() { Timeout = 2000 });
    }

    [TestCase("")]
    [TestCase("auto")]
    [TestCase(".claude/scripts")]
    [Category("ScriptsSettings")]
    public async Task StoredPreset_IsSelectedWithoutTheCustomRow(string folder)
    {
        await StartAsync(Config(folder: folder));

        var dialog = await OpenDialogAsync();

        await Expect(dialog.Locator("#scripts-dialog-folder-preset")).ToHaveValueAsync(folder, new() { Timeout = 2000 });
        await Expect(dialog.Locator("#scripts-dialog-custom-folder-row")).ToBeHiddenAsync();
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task StoredCustomFolder_ShowsTheCustomRowWithThePath()
    {
        await StartAsync(Config(folder: "C:\\\\Scripts"));

        var dialog = await OpenDialogAsync();

        await Expect(dialog.Locator("#scripts-dialog-folder-preset")).ToHaveValueAsync("custom", new() { Timeout = 2000 });
        await Expect(dialog.Locator("#scripts-dialog-custom-folder-row")).ToBeVisibleAsync();
        await Expect(dialog.Locator("#scripts-dialog-folder")).ToHaveValueAsync("C:\\Scripts");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ChoosingCustom_ShowsTheFolderRowAndAPresetHidesIt()
    {
        await StartAsync(Config(folder: ""));

        var dialog = await OpenDialogAsync();
        var preset = dialog.Locator("#scripts-dialog-folder-preset");
        var row = dialog.Locator("#scripts-dialog-custom-folder-row");

        await preset.SelectOptionAsync("custom");
        await Expect(row).ToBeVisibleAsync(new() { Timeout = 2000 });

        await preset.SelectOptionAsync(".lmlocal/scripts");
        await Expect(row).ToBeHiddenAsync(new() { Timeout = 2000 });
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Browse_PutsThePickedFolderIntoTheCustomRow()
    {
        await StartAsync(Config(folder: ""), browseResult: "{ SelectedPath: 'D:\\\\Tools\\\\Scripts' }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync("custom");
        await dialog.Locator("#scripts-dialog-browse-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-folder")).ToHaveValueAsync("D:\\Tools\\Scripts", new() { Timeout = 2000 });
        await Expect(dialog.Locator("#scripts-dialog-folder-preset")).ToHaveValueAsync("custom");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Browse_Error_IsShownInTheDialog()
    {
        await StartAsync(Config(folder: ""), browseResult: "{ Error: 'The folder picker could not be opened.' }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync("custom");
        await dialog.Locator("#scripts-dialog-browse-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-error")).ToContainTextAsync("could not be opened", new() { Timeout = 2000 });
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Save_SendsTheFormAndClosesTheDialog()
    {
        await StartAsync(Config(approvalMode: "ask", folder: ""));

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-approval-mode").SelectOptionAsync("allow");
        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync("custom");
        await dialog.Locator("#scripts-dialog-folder").FillAsync("Tools/Scripts");
        await dialog.Locator("#scripts-dialog-confirm").ClickAsync();

        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.ApprovalMode ?? null"), Is.EqualTo("allow"));
        Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.ScriptFolder ?? null"), Is.EqualTo("Tools/Scripts"));
        Assert.That(await Page.EvaluateAsync<bool>("() => window.__scriptsSaved?.EnableScripts === true"), Is.True);
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Save_WhenTheIsolationFails_KeepsTheDialogOpenWithTheReason()
    {
        await StartAsync(Config(), saveResult: $"{{ Success: true, Sandbox: {FailedSandbox} }}");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-confirm").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-sandbox-status")).ToContainTextAsync("0x80070005", new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-dialog-error")).ToBeVisibleAsync();
        await Expect(dialog).ToBeVisibleAsync();
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Save_HostError_IsShownAndTheDialogStaysOpen()
    {
        await StartAsync(Config(), saveResult: "{ Success: false, Error: 'The saved scripts folder could not be created: access denied.' }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-confirm").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-error")).ToContainTextAsync("could not be created", new() { Timeout = 3000 });
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator("#scripts-dialog-confirm")).ToBeEnabledAsync();
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Save_ErrorWithScriptsOff_IsShown()
    {
        await StartAsync(Config(enabled: false), saveResult: "{ Success: false, Error: 'Read folders, line 1: write alias = folder path.' }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-confirm").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-config-container")).ToBeHiddenAsync();
        await Expect(dialog.Locator("#scripts-dialog-error")).ToBeVisibleAsync(new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-dialog-error")).ToContainTextAsync("Read folders, line 1");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Check_ShowsTheNewIsolationState()
    {
        await StartAsync(Config(sandbox: "{ State: 'NotChecked', Text: 'Not checked yet.', IsRunning: false }"));

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-check-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-sandbox-status")).ToContainTextAsync("Isolation works.", new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-dialog-sandbox-status")).ToHaveClassAsync("mcp-badge success");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Reset_IsLockedWhileAScriptRuns()
    {
        await StartAsync(Config(sandbox: "{ State: 'Ready', Text: 'Isolation works.', IsRunning: true }"));

        var dialog = await OpenDialogAsync();

        await Expect(dialog.Locator("#scripts-dialog-reset-btn")).ToBeDisabledAsync(new() { Timeout = 2000 });
        await Expect(dialog.Locator("#scripts-dialog-check-btn")).ToBeEnabledAsync();
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task Cancel_ClosesWithoutSaving()
    {
        await StartAsync(Config());

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-approval-mode").SelectOptionAsync("allow");
        await dialog.Locator("#scripts-dialog-cancel").ClickAsync();

        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
        Assert.That(await Page.EvaluateAsync<bool>("() => window.__scriptsSaved === null"), Is.True);
    }

    private static string Config(bool enabled = true, string approvalMode = "ask", string folder = "", string sandbox = ReadySandbox)
    {
        return $"{{ EnableScripts: {(enabled ? "true" : "false")}, ApprovalMode: '{approvalMode}', ScriptFolder: '{folder}', " +
               $"ReadFolders: '', TimeoutSeconds: 60, MemoryLimitMb: 512, Sandbox: {sandbox} }}";
    }

    /// <summary>
    /// Loads the page and replaces the scripts host with one that returns <paramref name="config"/>; the saved form is kept in
    /// window.__scriptsSaved. Values are JavaScript object literals.
    /// </summary>
    private async Task StartAsync(string config, string? saveResult = null, string? browseResult = null)
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        string save = saveResult ?? $"{{ Success: true, Sandbox: {ReadySandbox} }}";
        string browse = browseResult ?? "{ }";

        await Page.EvaluateAsync($@"() => {{
            window.__scriptsSaved = null;
            window.__scriptsOverride = {{
                GetScriptsConfigAsync: async () => JSON.stringify({config}),
                UpdateScriptsConfigAsync: async (json) => {{ window.__scriptsSaved = JSON.parse(json); return JSON.stringify({save}); }},
                CheckSandboxAsync: async () => JSON.stringify({{ Sandbox: {ReadySandbox} }}),
                ResetSandboxAsync: async () => JSON.stringify({{ Sandbox: {ReadySandbox} }}),
                BrowseScriptFolderAsync: async () => JSON.stringify({browse})
            }};
        }}");
    }

    private async Task<ILocator> OpenDialogAsync()
    {
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='scripts-settings']").ClickAsync();

        var dialog = Page.Locator("#scripts-settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        return dialog;
    }
}
