namespace LMLocal.Tests.E2E.AppTests;

[TestFixture]
public class SettingsTests : AppTestBase
{
    [Test]
    [Category("Settings")]
    public async Task Open_SettingsDialog_IsVisible()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        // Wait for form to be populated
        await Page.WaitForFunctionAsync("() => document.querySelector('#settings-dialog form')?.children.length > 0");

        await Expect(dialog.Locator("input[data-setting='LmStudioBaseUrl']")).ToHaveCountAsync(1);
        await Expect(dialog.Locator("input[data-setting='StreamInactivityTimeoutSeconds']")).ToHaveCountAsync(1);
        await Expect(dialog.Locator("input[data-setting='AutoLoadOnStartup']")).ToHaveCountAsync(1);
    }

    [Test]
    [Category("Settings")]
    public async Task Save_Settings_CallsBridgeAndClosesDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Instrument settings mock to capture the settings passed to UpdateSettingsAsync
        await Page.EvaluateAsync("() => { window.__capturedSettings = null; if(window.__settingsOverride){ const orig = window.__settingsOverride.UpdateSettingsAsync; window.__settingsOverride.UpdateSettingsAsync = async (json) => { window.__capturedSettings = json; return orig(json); } } }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        // Wait for form to be populated
        await Page.WaitForFunctionAsync("() => document.querySelector('#settings-dialog form')?.children.length > 0");

        await Page.Locator("#settings-dialog input[data-setting='LmStudioBaseUrl']").FillAsync("https://example.test");
        await Page.Locator("#settings-dialog input[data-setting='StreamInactivityTimeoutSeconds']").FillAsync("0");

        var checkbox = Page.Locator("#settings-dialog input[data-setting='AutoLoadOnStartup']");
        var isChecked = await checkbox.EvaluateAsync<bool>("el => el.checked");
        if (isChecked)
        {
            await checkbox.ClickAsync();
        }

        await Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='chat']").ClickAsync();

        // Set theme radio to value 1
        await Page.Locator("#settings-dialog input[type='radio'][data-setting='Theme'][value='1']").CheckAsync();

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();

        // Wait for dialog to close
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var capturedRaw = await Page.EvaluateAsync<string>("() => { const v = window.__capturedSettings; if (v === undefined || v === null) return null; return (typeof v === 'string') ? v : JSON.stringify(v); }");
        Assert.That(capturedRaw, Is.Not.Null, "Bridge did not receive settings payload");

        var json = capturedRaw!;
        // If the captured value is a quoted JSON string, deserialize to get the inner JSON
        if (json.Length > 0 && json[0] == '"' && json[^1] == '"')
        {
            json = System.Text.Json.JsonSerializer.Deserialize<string>(json)!;
        }

        var doc = System.Text.Json.JsonDocument.Parse(json).RootElement;
        int GetInt(System.Text.Json.JsonElement el)
        {
            return el.ValueKind == System.Text.Json.JsonValueKind.Number
                ? el.GetInt32()
                : int.TryParse(el.GetString(), out var v) ? v : throw new InvalidOperationException("Expected numeric value");
        }

        bool GetBool(System.Text.Json.JsonElement el)
        {
            return el.ValueKind == System.Text.Json.JsonValueKind.True || el.ValueKind == System.Text.Json.JsonValueKind.False
                ? el.GetBoolean()
                : bool.TryParse(el.GetString(), out var v) ? v : throw new InvalidOperationException("Expected boolean value");
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(doc.GetProperty("LmStudioBaseUrl").GetString(), Is.EqualTo("https://example.test"));
            Assert.That(GetInt(doc.GetProperty("StreamInactivityTimeoutSeconds")), Is.Zero);
            Assert.That(GetBool(doc.GetProperty("AutoLoadOnStartup")), Is.False);
            Assert.That(GetInt(doc.GetProperty("Theme")), Is.EqualTo(1));
        }
    }

    [Test]
    [Category("Settings")]
    public async Task Save_InvalidUrl_DoesNotCloseDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync();

        await Page.Locator("#settings-dialog input[data-setting='LmStudioBaseUrl']").FillAsync("not-a-url");
        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();

        // Dialog should remain open due to validation failure
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 1000 });

        // Close the dialog via cancel
        await Page.Locator("#settings-dialog .modal-footer button#settings-dialog-cancel").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task CloseDialog_CancelButton_ClosesDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#settings-dialog form')?.children.length > 0");

        // Click Cancel
        await dialog.Locator("#settings-dialog-cancel").ClickAsync();

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("Settings")]
    public async Task CloseDialog_EscapeKey_ClosesDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#settings-dialog form')?.children.length > 0");

        // Press Escape
        await Page.Keyboard.PressAsync("Escape");

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("Settings")]
    public async Task TestConnection_Error_ShowsToast()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Provide settings with a provider + URL so the Test button works,
        // and make TestConnectionAsync fail with a reason.
        // Providers for the settings dialog come from GetProvidersAsync (not from settings).
        await Page.EvaluateAsync(@"() => {
            window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({
                AutoLoadOnStartup: true,
                Provider: 'openai',
                ProviderId: 0,
                LmStudioBaseUrl: 'http://test.local'
            });
            window.__settingsOverride.TestConnectionAsync = async (json) => JSON.stringify({
                success: false,
                error: { message: 'Connection refused by remote host' }
            });
            window.__providersOverride.GetProvidersAsync = async () => JSON.stringify({
                defaultProviders: [
                    { id: 0, providerType: 'openai', name: 'OpenAI', customBaseUrl: 'http://test.local', customApiKey: 'key' }
                ],
                providers: [],
                providerTypes: [
                    { key: 'openai', displayName: 'OpenAI' }
                ]
            });
        }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#settings-dialog form')?.children.length > 0");

        // Ensure the provider select is populated so the Test button can run
        await Expect(dialog.Locator("[data-setting='Provider'] option")).ToHaveCountAsync(1);

        // Click Test -> error toast near the button
        await dialog.Locator(".test-connection-btn").ClickAsync();

        var toast = Page.Locator("#app-toast.show");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(toast).ToContainTextAsync("Connection refused by remote host");
    }

    [Test]
    [Category("Settings")]
    public async Task TestConnection_Error_WithV1Url_ShowsUrlAndTip()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Provider + URL are configured, and TestConnection fails echoing the probed URL.
        await Page.EvaluateAsync(@"() => {
            window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({
                AutoLoadOnStartup: true,
                Provider: 'openai',
                ProviderId: 0,
                LmStudioBaseUrl: 'https://api.x.ai/v1'
            });
            window.__settingsOverride.TestConnectionAsync = async (json) => JSON.stringify({
                success: false,
                error: { message: '404 Not Found' },
                url: 'https://api.x.ai/v1'
            });
            window.__providersOverride.GetProvidersAsync = async () => JSON.stringify({
                defaultProviders: [
                    { id: 0, providerType: 'openai', name: 'OpenAI', customBaseUrl: 'https://api.x.ai/v1', customApiKey: 'key' }
                ],
                providers: [],
                providerTypes: [
                    { key: 'openai', displayName: 'OpenAI' }
                ]
            });
        }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#settings-dialog form')?.children.length > 0");
        await Expect(dialog.Locator("[data-setting='Provider'] option")).ToHaveCountAsync(1);

        await dialog.Locator(".test-connection-btn").ClickAsync();

        var toast = Page.Locator("#app-toast.show");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(toast).ToContainTextAsync("404 Not Found");
        await Expect(toast).ToContainTextAsync("https://api.x.ai/v1");
        await Expect(toast).ToContainTextAsync("added automatically");
    }

    /// <summary>
    /// The backend replaces the whole settings file with the payload it receives, so every value the dialog displays
    /// must travel back unchanged even when the user never touched it. The dialog therefore has to populate the form
    /// from the loaded settings before it collects them.
    /// </summary>
    [Test]
    [Category("Settings")]
    public async Task Save_Settings_KeepsValuesTheUserDidNotTouch()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // The dialog reloads the settings each time it opens, so overriding the source here is enough. The payload
        // carries the required fields so the form is valid without the test filling anything in.
        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20, AutoLoadOnStartup: true, EnableHistoryCompaction: true, ShowTokenStats: true, EnableRateLimitHandling: true }); } }");
        await Page.EvaluateAsync(
            "() => { window.__capturedSettings = null; if (window.__settingsOverride) { const orig = window.__settingsOverride.UpdateSettingsAsync; window.__settingsOverride.UpdateSettingsAsync = async (json) => { window.__capturedSettings = json; return orig(json); } } }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#settings-dialog form')?.children.length > 0");

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var capturedRaw = await Page.EvaluateAsync<string>(
            "() => { const v = window.__capturedSettings; if (v === undefined || v === null) return null; return (typeof v === 'string') ? v : JSON.stringify(v); }");
        Assert.That(capturedRaw, Is.Not.Null, "Bridge did not receive settings payload");

        var json = capturedRaw!;
        if (json.Length > 0 && json[0] == '"' && json[^1] == '"')
        {
            json = System.Text.Json.JsonSerializer.Deserialize<string>(json)!;
        }

        var doc = System.Text.Json.JsonDocument.Parse(json).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(doc.GetProperty("EnableHistoryCompaction").GetBoolean(), Is.True,
                "a setting the user did not touch must reach the bridge unchanged");
            Assert.That(doc.GetProperty("ShowTokenStats").GetBoolean(), Is.True);
            Assert.That(doc.GetProperty("EnableRateLimitHandling").GetBoolean(), Is.True);
        }
    }

    /// <summary>
    /// The tool call layout is a single select with three modes. Its value is resolved when the dialog opens, so an
    /// old settings file that only carries the CollapseToolCalls flag already shows the mode that flag stands for.
    /// </summary>
    [Test]
    [Category("Settings")]
    public async Task SettingsDialog_ToolCallsDisplay_ShowsTheModeTheLegacyFlagStandsFor()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20, AutoLoadOnStartup: true, CollapseToolCalls: true }); } }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        await Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='chat']").ClickAsync();

        var select = dialog.Locator("[data-setting='ToolCallsDisplay']");
        await Expect(select).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(select.Locator("option")).ToHaveCountAsync(3);
        await Expect(select).ToHaveValueAsync("expanded");
    }

    /// <summary>
    /// The checkbox is gone, so the dialog no longer sends CollapseToolCalls at all: the settings manager has to
    /// restore it from the mode, otherwise every save would reset it to false and an older build would lose the
    /// grouped layout.
    /// </summary>
    [Test]
    [Category("Settings")]
    public async Task Save_Settings_SendsTheChosenToolCallsDisplayMode()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20, AutoLoadOnStartup: true, ToolCallsDisplay: 'flat' }); } }");
        await Page.EvaluateAsync(
            "() => { window.__capturedSettings = null; if (window.__settingsOverride) { const orig = window.__settingsOverride.UpdateSettingsAsync; window.__settingsOverride.UpdateSettingsAsync = async (json) => { window.__capturedSettings = json; return orig(json); } } }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        await Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='chat']").ClickAsync();

        var select = dialog.Locator("[data-setting='ToolCallsDisplay']");
        await Expect(select).ToHaveValueAsync("flat", new() { Timeout = 2000 });
        await select.SelectOptionAsync("collapsed");

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var capturedRaw = await Page.EvaluateAsync<string>(
            "() => { const v = window.__capturedSettings; if (v === undefined || v === null) return null; return (typeof v === 'string') ? v : JSON.stringify(v); }");
        Assert.That(capturedRaw, Is.Not.Null, "Bridge did not receive settings payload");

        var json = capturedRaw!;
        if (json.Length > 0 && json[0] == '"' && json[^1] == '"')
        {
            json = System.Text.Json.JsonSerializer.Deserialize<string>(json)!;
        }

        var doc = System.Text.Json.JsonDocument.Parse(json).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(doc.GetProperty("ToolCallsDisplay").GetString(), Is.EqualTo("collapsed"),
                "the selected mode must reach the bridge");
            Assert.That(doc.TryGetProperty("CollapseToolCalls", out _), Is.False,
                "the checkbox is gone, so the legacy flag is no longer part of the payload");
        }
    }

    /// <summary>
    /// Review All is a select with three modes. A settings file written before the setting existed has no value for it,
    /// so the dialog opens on the default, which is the behaviour that file had.
    /// </summary>
    [Test]
    [Category("Settings")]
    public async Task SettingsDialog_ReviewMode_ShowsSeparateForAnOldFile()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20, AutoLoadOnStartup: true }); } }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        await Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='changes']").ClickAsync();

        var select = dialog.Locator("[data-setting='ReviewMode']");
        await Expect(select).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(select.Locator("option")).ToHaveCountAsync(3);
        await Expect(select).ToHaveValueAsync("separate");
    }

    [Test]
    [Category("Settings")]
    public async Task Save_Settings_SendsTheChosenReviewMode()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20, AutoLoadOnStartup: true, ReviewMode: 'separate' }); } }");
        await Page.EvaluateAsync(
            "() => { window.__capturedSettings = null; if (window.__settingsOverride) { const orig = window.__settingsOverride.UpdateSettingsAsync; window.__settingsOverride.UpdateSettingsAsync = async (json) => { window.__capturedSettings = json; return orig(json); } } }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        await Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='changes']").ClickAsync();

        var select = dialog.Locator("[data-setting='ReviewMode']");
        await Expect(select).ToHaveValueAsync("separate", new() { Timeout = 2000 });
        await select.SelectOptionAsync("combined-changes");

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var capturedRaw = await Page.EvaluateAsync<string>(
            "() => { const v = window.__capturedSettings; if (v === undefined || v === null) return null; return (typeof v === 'string') ? v : JSON.stringify(v); }");
        Assert.That(capturedRaw, Is.Not.Null, "Bridge did not receive settings payload");

        var json = capturedRaw!;
        if (json.Length > 0 && json[0] == '"' && json[^1] == '"')
        {
            json = System.Text.Json.JsonSerializer.Deserialize<string>(json)!;
        }

        var doc = System.Text.Json.JsonDocument.Parse(json).RootElement;

        Assert.That(doc.GetProperty("ReviewMode").GetString(), Is.EqualTo("combined-changes"),
            "the selected mode must reach the bridge");
    }

    /// <summary>
    /// The three changes panel settings keep the behaviour of an older settings file: the panel is shown, every change
    /// stays discardable until accepted and a replaced answer keeps its files.
    /// </summary>
    [Test]
    [Category("Settings")]
    public async Task SettingsDialog_ChangesPanelSettings_ShowDefaultsForAnOldFile()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20, AutoLoadOnStartup: true }); } }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        await Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='changes']").ClickAsync();

        var panelMode = dialog.Locator("[data-setting='ChangesPanelMode']");
        await Expect(panelMode).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(panelMode).ToHaveValueAsync("panel");

        await Expect(dialog.Locator("[data-setting='KeepChangesMode']")).ToHaveValueAsync("accepted");
        await Expect(dialog.Locator("[data-setting='ReplacedAnswerMode']")).ToHaveValueAsync("keep");
    }

    [Test]
    [Category("Settings")]
    public async Task Save_Settings_SendsTheChosenChangesPanelSettings()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20, AutoLoadOnStartup: true, ChangesPanelMode: 'panel', KeepChangesMode: 'accepted', ReplacedAnswerMode: 'keep' }); } }");
        await Page.EvaluateAsync(
            "() => { window.__capturedSettings = null; if (window.__settingsOverride) { const orig = window.__settingsOverride.UpdateSettingsAsync; window.__settingsOverride.UpdateSettingsAsync = async (json) => { window.__capturedSettings = json; return orig(json); } } }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        var dialog = Page.Locator("#settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        await Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='changes']").ClickAsync();

        var panelMode = dialog.Locator("[data-setting='ChangesPanelMode']");
        await Expect(panelMode).ToHaveValueAsync("panel", new() { Timeout = 2000 });
        await panelMode.SelectOptionAsync("button");
        await dialog.Locator("[data-setting='KeepChangesMode']").SelectOptionAsync("last-request");
        await dialog.Locator("[data-setting='ReplacedAnswerMode']").SelectOptionAsync("discard");

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var capturedRaw = await Page.EvaluateAsync<string>(
            "() => { const v = window.__capturedSettings; if (v === undefined || v === null) return null; return (typeof v === 'string') ? v : JSON.stringify(v); }");
        Assert.That(capturedRaw, Is.Not.Null, "Bridge did not receive settings payload");

        var json = capturedRaw!;
        if (json.Length > 0 && json[0] == '"' && json[^1] == '"')
        {
            json = System.Text.Json.JsonSerializer.Deserialize<string>(json)!;
        }

        var doc = System.Text.Json.JsonDocument.Parse(json).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(doc.GetProperty("ChangesPanelMode").GetString(), Is.EqualTo("button"),
                "the selected changes panel mode must reach the bridge");
            Assert.That(doc.GetProperty("KeepChangesMode").GetString(), Is.EqualTo("last-request"),
                "the selected keep-changes mode must reach the bridge");
            Assert.That(doc.GetProperty("ReplacedAnswerMode").GetString(), Is.EqualTo("discard"),
                "the selected replaced-answer mode must reach the bridge");
        }
    }

    [Test]
    [Category("Settings")]
    public async Task Tabs_OpenOnConnection_AndSwitch()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OpenSettingsDialogAsync();

        var baseUrl = Page.Locator("#settings-dialog input[data-setting='LmStudioBaseUrl']");
        var themeRadio = Page.Locator("#settings-dialog input[data-setting='Theme']").First;
        var connectionTab = Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='connection']");
        var chatTab = Page.Locator("#settings-dialog .settings-sidebar .tab-btn[data-tab='chat']");

        await Expect(baseUrl).ToBeVisibleAsync();
        await Expect(themeRadio).ToBeHiddenAsync();
        await Expect(connectionTab).ToHaveAttributeAsync("aria-selected", "true");

        await chatTab.ClickAsync();

        await Expect(themeRadio).ToBeVisibleAsync();
        await Expect(baseUrl).ToBeHiddenAsync();
        await Expect(chatTab).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(connectionTab).ToHaveAttributeAsync("aria-selected", "false");
    }

    [Test]
    [Category("Settings")]
    public async Task Tabs_ResetToConnection_OnReopen()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OpenSettingsDialogAsync();

        await SelectSettingsTabAsync("visual-studio");
        await Expect(Page.Locator("#settings-dialog .tab-content[data-tab='visual-studio']")).ToBeVisibleAsync();

        await Page.Locator("#settings-dialog-cancel").ClickAsync();
        await Expect(Page.Locator("#settings-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });

        await OpenSettingsDialogAsync();

        await Expect(Page.Locator("#settings-dialog .tab-content[data-tab='connection']")).ToBeVisibleAsync();
        await Expect(Page.Locator("#settings-dialog .tab-content[data-tab='visual-studio']")).ToBeHiddenAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task Tabs_NarrowWidth_ShowsTopTabs()
    {
        await Page.SetViewportSizeAsync(360, 800);
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OpenSettingsDialogAsync();

        var tabsAboveForm = await Page.EvaluateAsync<bool>(
            "() => { const tabs = document.querySelector('#settings-dialog .settings-sidebar').getBoundingClientRect(); const form = document.querySelector('#settings-dialog .modal-body').getBoundingClientRect(); return tabs.top + tabs.height <= form.top + 1 && tabs.width >= form.width - 1; }");

        Assert.That(tabsAboveForm, Is.True, "in a narrow window the tabs sit above the form, not next to it");
    }

    [Test]
    [Category("Settings")]
    public async Task Dependency_WriteTools_ResetWhenReadToolsOff()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20 }); } }");
        await CaptureSettingsAsync();
        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("tools");

        var readTools = Page.Locator("#settings-dialog input[data-setting='EnableAiTools']");
        var writeTools = Page.Locator("#settings-dialog input[data-setting='EnableAiWriteTools']");

        if (!await readTools.IsCheckedAsync()) await readTools.ClickAsync();
        await Expect(writeTools).ToBeEnabledAsync();
        if (!await writeTools.IsCheckedAsync()) await writeTools.ClickAsync();
        await Expect(writeTools).ToBeCheckedAsync();

        await readTools.ClickAsync();
        await Expect(writeTools).ToBeDisabledAsync();
        await Expect(writeTools).Not.ToBeCheckedAsync();

        await readTools.ClickAsync();
        await Expect(writeTools).ToBeEnabledAsync();
        await Expect(writeTools).Not.ToBeCheckedAsync();

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();
        await Expect(Page.Locator("#settings-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });

        var saved = await ReadCapturedSettingsAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.GetProperty("EnableAiTools").GetBoolean(), Is.True);
            Assert.That(saved.GetProperty("EnableAiWriteTools").GetBoolean(), Is.False,
                "after read-only tools were switched off, write tools must not come back on their own");
        }
    }

    [Test]
    [Category("Settings")]
    public async Task Dependency_WriteTools_ResetOnLoadWhenReadToolsOff()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20, EnableAiTools: false, EnableAiWriteTools: true }); } }");
        await CaptureSettingsAsync();
        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("tools");

        var readTools = Page.Locator("#settings-dialog input[data-setting='EnableAiTools']");
        var writeTools = Page.Locator("#settings-dialog input[data-setting='EnableAiWriteTools']");

        await Expect(readTools).Not.ToBeCheckedAsync();
        await Expect(writeTools).ToBeDisabledAsync();
        await Expect(writeTools).Not.ToBeCheckedAsync();

        await readTools.ClickAsync();
        await Expect(writeTools).ToBeEnabledAsync();
        await Expect(writeTools).Not.ToBeCheckedAsync();

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();
        await Expect(Page.Locator("#settings-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });

        var saved = await ReadCapturedSettingsAsync();
        Assert.That(saved.GetProperty("EnableAiWriteTools").GetBoolean(), Is.False,
            "a stored write flag without read-only tools must not come back when read-only is switched on");
    }

    [Test]
    [Category("Settings")]
    public async Task Dependency_SubAgents_KeepsValueWhenReadToolsOff()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20 }); } }");
        await CaptureSettingsAsync();
        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("tools");

        var readTools = Page.Locator("#settings-dialog input[data-setting='EnableAiTools']");
        var subAgents = Page.Locator("#settings-dialog input[data-setting='EnableSubAgents']");

        if (!await readTools.IsCheckedAsync()) await readTools.ClickAsync();
        await Expect(subAgents).ToBeEnabledAsync();
        if (!await subAgents.IsCheckedAsync()) await subAgents.ClickAsync();
        await Expect(subAgents).ToBeCheckedAsync();

        await readTools.ClickAsync();
        await Expect(subAgents).ToBeDisabledAsync();
        await Expect(subAgents).ToBeCheckedAsync();

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();
        await Expect(Page.Locator("#settings-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });

        var saved = await ReadCapturedSettingsAsync();
        Assert.That(saved.GetProperty("EnableSubAgents").GetBoolean(), Is.True,
            "the sub agents flag keeps its value while built-in tools are off");
    }

    [Test]
    [Category("Settings")]
    public async Task Dependency_AutoLoadHistory_DisabledWithoutChatLogging()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        var logging = Page.Locator("#settings-dialog input[data-setting='EnableChatLogging']");
        var autoLoad = Page.Locator("#settings-dialog input[data-setting='AutoLoadLastHistory']");

        if (await logging.IsCheckedAsync()) await logging.ClickAsync();
        await Expect(autoLoad).ToBeDisabledAsync();
        await Expect(Page.Locator("#settings-dialog .settings-sub.is-disabled").Locator("input[data-setting='AutoLoadLastHistory']"))
            .ToHaveCountAsync(1);

        await logging.ClickAsync();
        await Expect(autoLoad).ToBeEnabledAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task AutoLoadHistory_DescriptionNamesTheOpenSolution()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        var description = Page.Locator("#settings-dialog label:has(input[data-setting='AutoLoadLastHistory']) .checkbox-description");

        await Expect(description).ToHaveTextAsync(
            "Automatically restores the most recent conversation of the open solution or folder from saved history (excluding tool execution steps).");
    }

    [Test]
    [Category("Settings")]
    public async Task KeepChatOnSolutionChange_OffByDefault_AndDisabledWithoutChatLogging()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        var logging = Page.Locator("#settings-dialog input[data-setting='EnableChatLogging']");
        var keepChat = Page.Locator("#settings-dialog input[data-setting='KeepChatOnSolutionChange']");

        await Expect(keepChat).Not.ToBeCheckedAsync();

        if (!await logging.IsCheckedAsync()) await logging.ClickAsync();
        await Expect(keepChat).ToBeEnabledAsync();

        await logging.ClickAsync();
        await Expect(keepChat).ToBeDisabledAsync();
        await Expect(Page.Locator("#settings-dialog .settings-sub.is-disabled").Locator("input[data-setting='KeepChatOnSolutionChange']"))
            .ToHaveCountAsync(1);

        await logging.ClickAsync();
        await Expect(keepChat).ToBeEnabledAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task KeepChatOnSolutionChange_KeepsValueWhenChatLoggingIsOff()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await Page.EvaluateAsync(
            "() => { if (window.__settingsOverride) { window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({ LmStudioBaseUrl: 'http://localhost:1234', StreamInactivityTimeoutSeconds: 20 }); } }");
        await CaptureSettingsAsync();
        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        var logging = Page.Locator("#settings-dialog input[data-setting='EnableChatLogging']");
        var keepChat = Page.Locator("#settings-dialog input[data-setting='KeepChatOnSolutionChange']");

        if (!await logging.IsCheckedAsync()) await logging.ClickAsync();
        await Expect(keepChat).ToBeEnabledAsync();
        if (!await keepChat.IsCheckedAsync()) await keepChat.ClickAsync();
        await Expect(keepChat).ToBeCheckedAsync();

        if (await logging.IsCheckedAsync()) await logging.ClickAsync();
        await Expect(keepChat).ToBeDisabledAsync();
        await Expect(keepChat).ToBeCheckedAsync();

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();
        await Expect(Page.Locator("#settings-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });

        var saved = await ReadCapturedSettingsAsync();
        Assert.That(saved.GetProperty("KeepChatOnSolutionChange").GetBoolean(), Is.True,
            "the keep-chat flag keeps its value while chat history is off");
    }

    [Test]
    [Category("Settings")]
    public async Task Save_InvalidFieldOnHiddenTab_SwitchesToItsTab()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");
        await Expect(Page.Locator("#settings-dialog .tab-content[data-tab='chat']")).ToBeVisibleAsync();

        await Page.EvaluateAsync(
            "() => { document.querySelector(\"#settings-dialog input[data-setting='LmStudioBaseUrl']\").value = 'not-a-url'; }");

        await Page.Locator("#settings-dialog .modal-footer button.btn-primary").ClickAsync();

        await Expect(Page.Locator("#settings-dialog")).ToBeVisibleAsync(new() { Timeout = 1000 });
        await Expect(Page.Locator("#settings-dialog .tab-content[data-tab='connection']")).ToBeVisibleAsync();
        await Expect(Page.Locator("#settings-dialog .tab-content[data-tab='chat']")).ToBeHiddenAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task EarlierHistory_HostWithoutTheMethods_BlockHidden()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        await Expect(Page.Locator("#earlier-history-block")).ToBeHiddenAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task EarlierHistory_WithoutPendingLogs_BlockHidden()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync("() => { window.__chatSessionOverride.GetEarlierHistoryStateAsync = async () => JSON.stringify({ pending: false }); }");

        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        await Expect(Page.Locator("#earlier-history-block")).ToBeHiddenAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task EarlierHistory_WithPendingLogs_ShowsTheBlockAndTheImportButton()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync("() => { window.__chatSessionOverride.GetEarlierHistoryStateAsync = async () => JSON.stringify({ pending: true }); }");

        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        await Expect(Page.Locator("#earlier-history-block")).ToBeVisibleAsync();
        await Expect(Page.Locator("#earlier-history-import")).ToHaveTextAsync("Import");
    }

    [Test]
    [Category("Settings")]
    public async Task EarlierHistory_Import_ShowsImportingAndTheImportedCount()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"() => {
            window.__chatSessionOverride.GetEarlierHistoryStateAsync = async () => JSON.stringify({ pending: true });
            window.__chatSessionOverride.ImportEarlierHistoryAsync = () => new Promise(resolve => setTimeout(
                () => resolve(JSON.stringify({ imported: 42, nothingToImport: false })), 700));
        }");

        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");
        await Expect(Page.Locator("#earlier-history-block")).ToBeVisibleAsync();

        var importButton = Page.Locator("#earlier-history-import");
        await importButton.ClickAsync();

        await Expect(importButton).ToHaveTextAsync("Importing…", new() { Timeout = 500 });
        await Expect(Page.Locator("#earlier-history-status"))
            .ToHaveTextAsync("Imported 42 conversations. The old log files were moved to ChatHistory_Old.", new() { Timeout = 5000 });
        await Expect(importButton).ToBeHiddenAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task EarlierHistory_ImportFailure_ShowsTheErrorAndKeepsTheButton()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"() => {
            window.__chatSessionOverride.GetEarlierHistoryStateAsync = async () => JSON.stringify({ pending: true });
            window.__chatSessionOverride.ImportEarlierHistoryAsync = async () => JSON.stringify({
                imported: 0, nothingToImport: false, error: 'the old log files could not be read or the session files could not be written'
            });
        }");

        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        var importButton = Page.Locator("#earlier-history-import");
        await importButton.ClickAsync();

        await Expect(Page.Locator("#earlier-history-status")).ToHaveTextAsync(
            "Import failed: the old log files could not be read or the session files could not be written. Nothing was moved; you can try again.",
            new() { Timeout = 5000 });
        await Expect(importButton).ToBeVisibleAsync();
        await Expect(importButton).ToBeEnabledAsync();
        await Expect(importButton).ToHaveTextAsync("Import");
    }

    [Test]
    [Category("Settings")]
    public async Task EarlierHistory_NothingLeftToImport_ShowsTheNothingText()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"() => {
            window.__chatSessionOverride.GetEarlierHistoryStateAsync = async () => JSON.stringify({ pending: true });
            window.__chatSessionOverride.ImportEarlierHistoryAsync = async () => JSON.stringify({ imported: 0, nothingToImport: true });
        }");

        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        await Page.Locator("#earlier-history-import").ClickAsync();

        await Expect(Page.Locator("#earlier-history-status"))
            .ToHaveTextAsync("Nothing left to import.", new() { Timeout = 5000 });
    }

    [Test]
    [Category("Settings")]
    public async Task EarlierHistory_OldLogsLeft_ShowsTheCountAndKeepsTheButton()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"() => {
            window.__chatSessionOverride.GetEarlierHistoryStateAsync = async () => JSON.stringify({ pending: true });
            window.__chatSessionOverride.ImportEarlierHistoryAsync = async () => JSON.stringify({ imported: 3, nothingToImport: false, oldLogsLeft: true });
        }");

        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        var importButton = Page.Locator("#earlier-history-import");
        await importButton.ClickAsync();

        await Expect(Page.Locator("#earlier-history-status")).ToHaveTextAsync(
            "Imported 3 conversations. Some old log files could not be moved to ChatHistory_Old; press Import again.",
            new() { Timeout = 5000 });
        await Expect(importButton).ToBeVisibleAsync();
        await Expect(importButton).ToBeEnabledAsync();
    }

    [Test]
    [Category("Settings")]
    public async Task EarlierHistory_OnlyOldLogsLeft_AsksToPressImportAgain()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"() => {
            window.__chatSessionOverride.GetEarlierHistoryStateAsync = async () => JSON.stringify({ pending: true });
            window.__chatSessionOverride.ImportEarlierHistoryAsync = async () => JSON.stringify({ imported: 0, nothingToImport: false, oldLogsLeft: true });
        }");

        await OpenSettingsDialogAsync();
        await SelectSettingsTabAsync("chat");

        var importButton = Page.Locator("#earlier-history-import");
        await importButton.ClickAsync();

        await Expect(Page.Locator("#earlier-history-status")).ToHaveTextAsync(
            "Some old log files could not be moved to ChatHistory_Old; press Import again.",
            new() { Timeout = 5000 });
        await Expect(importButton).ToBeVisibleAsync();
    }

    private async Task OpenSettingsDialogAsync()
    {
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-settings']").ClickAsync();

        await Expect(Page.Locator("#settings-dialog")).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#settings-dialog form')?.children.length > 0");
    }

    private Task SelectSettingsTabAsync(string tab) =>
        Page.Locator($"#settings-dialog .settings-sidebar .tab-btn[data-tab='{tab}']").ClickAsync();

    private async Task CaptureSettingsAsync()
    {
        await Page.EvaluateAsync("() => { window.__capturedSettings = null; if (window.__settingsOverride) { const orig = window.__settingsOverride.UpdateSettingsAsync; window.__settingsOverride.UpdateSettingsAsync = async (json) => { window.__capturedSettings = json; return orig(json); }; } }");
    }

    private async Task<System.Text.Json.JsonElement> ReadCapturedSettingsAsync()
    {
        var capturedRaw = await Page.EvaluateAsync<string>(
            "() => { const v = window.__capturedSettings; if (v === undefined || v === null) return null; return (typeof v === 'string') ? v : JSON.stringify(v); }");
        Assert.That(capturedRaw, Is.Not.Null, "Bridge did not receive settings payload");

        var json = capturedRaw!;
        if (json.Length > 0 && json[0] == '"' && json[^1] == '"')
        {
            json = System.Text.Json.JsonSerializer.Deserialize<string>(json)!;
        }

        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

}
