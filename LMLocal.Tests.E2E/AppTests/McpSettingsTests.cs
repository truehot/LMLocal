namespace LMLocal.Tests.E2E.AppTests;

[TestFixture]
public class McpSettingsTests : AppTestBase
{
    private static readonly string[] ApprovalModes = { "ask", "session", "allow" };

    [Test]
    [Category("McpSettings")]
    public async Task Open_McpSettingsDialog_IsVisible()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open MCP settings dialog from menu
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='mcp-settings']").ClickAsync();

        var dialog = Page.Locator("#mcp-settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        // Verify header exists
        await Expect(dialog.Locator(".modal-header")).ToHaveTextAsync("MCP Extensions");
    }

    [Test]
    [Category("McpSettings")]
    public async Task McpSettingsDialog_HasRequiredElements()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open MCP settings dialog
        await Page.EvaluateAsync("() => { const dialog = document.getElementById('mcp-settings-dialog'); if (dialog) dialog.showModal(); }");

        var dialog = Page.Locator("#mcp-settings-dialog");
        await Expect(dialog).ToBeVisibleAsync();

        // Verify cancel button exists
        var cancelBtn = dialog.Locator("#mcp-dialog-cancel");
        await Expect(cancelBtn).ToHaveCountAsync(1);
        await Expect(cancelBtn).ToHaveTextAsync("Cancel");
    }

    [Test]
    [Category("McpSettings")]
    public async Task McpSettingsDialog_HasSaveButton()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open MCP settings dialog
        await Page.EvaluateAsync("() => { const dialog = document.getElementById('mcp-settings-dialog'); if (dialog) dialog.showModal(); }");

        var dialog = Page.Locator("#mcp-settings-dialog");
        await Expect(dialog).ToBeVisibleAsync();

        // Verify save button exists
        var saveBtn = dialog.Locator("#mcp-dialog-confirm");
        await Expect(saveBtn).ToHaveCountAsync(1);
        await Expect(saveBtn).ToHaveTextAsync("Save");
    }

    [Test]
    [Category("McpSettings")]
    public async Task CloseDialog_CancelButton_ClosesDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open MCP settings dialog via app controller
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='mcp-settings']").ClickAsync();

        var dialog = Page.Locator("#mcp-settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        // Click Cancel
        await dialog.Locator("#mcp-dialog-cancel").ClickAsync();

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("McpSettings")]
    public async Task CloseDialog_EscapeKey_ClosesDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open MCP settings dialog via app controller
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='mcp-settings']").ClickAsync();

        var dialog = Page.Locator("#mcp-settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        // Press Escape
        await Page.Keyboard.PressAsync("Escape");

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("McpSettings")]
    public async Task CloseDialog_SaveButton_ClosesDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open MCP settings dialog via app controller
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='mcp-settings']").ClickAsync();

        var dialog = Page.Locator("#mcp-settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });

        // Click Save
        await dialog.Locator("#mcp-dialog-confirm").ClickAsync();

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    /// <summary>
    /// Replaces the MCP host of the mock with one that returns <paramref name="config"/> and keeps the saved payload in
    /// window.__mcpSaved; the page looks the host up on every call, so this works after startup.
    /// </summary>
    private async Task UseMcpConfigAsync(string config)
    {
        await Page.EvaluateAsync($@"() => {{
            window.__mcpSaved = null;
            window.__mcpOverride = {{
                GetMcpConfigAsync: async () => JSON.stringify({{ success: true, data: {config} }}),
                UpdateMcpConfigAsync: async (json) => {{ window.__mcpSaved = JSON.parse(json); return true; }},
                TestMcpConnectionAsync: async () => JSON.stringify({{ success: true, data: {{ servers: [], hasErrors: false, hasSuccesses: false }} }})
            }};
        }}");
    }

    private async Task<ILocator> OpenMcpDialogAsync()
    {
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='mcp-settings']").ClickAsync();

        var dialog = Page.Locator("#mcp-settings-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        return dialog;
    }

    [Test]
    [Category("McpSettings")]
    public async Task ApprovalMode_IsShownOnlyWhileMcpIsEnabled()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await UseMcpConfigAsync("{ EnableMcp: false, McpApprovalMode: 'ask', McpServersJson: '{}' }");

        var dialog = await OpenMcpDialogAsync();
        var mode = dialog.Locator("#mcp-dialog-approval-mode");

        await Expect(mode).ToBeHiddenAsync();

        await dialog.Locator("label.checkbox-container:has(#mcp-dialog-enable-checkbox)").ClickAsync();
        await Expect(mode).ToBeVisibleAsync(new() { Timeout = 2000 });

        await dialog.Locator("label.checkbox-container:has(#mcp-dialog-enable-checkbox)").ClickAsync();
        await Expect(mode).ToBeHiddenAsync(new() { Timeout = 2000 });
    }

    [Test]
    [Category("McpSettings")]
    public async Task ApprovalMode_OffersTheThreeModes()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await UseMcpConfigAsync("{ EnableMcp: true, McpApprovalMode: 'ask', McpServersJson: '{}' }");

        var dialog = await OpenMcpDialogAsync();

        var values = await dialog.Locator("#mcp-dialog-approval-mode option").EvaluateAllAsync<string[]>(
            "els => els.map(el => el.value)");
        Assert.That(values, Is.EqualTo(ApprovalModes));
    }

    [TestCase("ask")]
    [TestCase("session")]
    [TestCase("allow")]
    [Category("McpSettings")]
    public async Task ApprovalMode_ShowsTheStoredValue(string stored)
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await UseMcpConfigAsync($"{{ EnableMcp: true, McpApprovalMode: '{stored}', McpServersJson: '{{}}' }}");

        var dialog = await OpenMcpDialogAsync();

        await Expect(dialog.Locator("#mcp-dialog-approval-mode")).ToHaveValueAsync(stored, new() { Timeout = 2000 });
    }

    [Test]
    [Category("McpSettings")]
    public async Task ApprovalMode_IsSavedWithTheConfiguration()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await UseMcpConfigAsync("{ EnableMcp: true, McpApprovalMode: 'ask', McpServersJson: '{}' }");

        var dialog = await OpenMcpDialogAsync();
        await Expect(dialog.Locator("#mcp-dialog-approval-mode")).ToHaveValueAsync("ask", new() { Timeout = 2000 });

        await dialog.Locator("#mcp-dialog-approval-mode").SelectOptionAsync("session");
        await dialog.Locator("#mcp-dialog-confirm").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var saved = await Page.EvaluateAsync<string?>("() => window.__mcpSaved?.McpApprovalMode ?? null");
        Assert.That(saved, Is.EqualTo("session"));
    }
}
