namespace LMLocal.Tests.E2E.AppTests;
using System.Text.RegularExpressions;
[TestFixture]
public partial class ChangesPanelTests : AppTestBase
{
    [GeneratedRegex(@"\bhidden\b")]
    private static partial Regex HiddenClassRegex();
    private static Regex HiddenClass => HiddenClassRegex();

    [GeneratedRegex(@"\bexpanded\b")]
    private static partial Regex ExpandedClassRegex();
    private static Regex ExpandedClass => ExpandedClassRegex();

    [GeneratedRegex(@"\bview-list\b")]
    private static partial Regex ViewListClassRegex();
    private static Regex ViewListClass => ViewListClassRegex();

    [GeneratedRegex(@"\bview-tree\b")]
    private static partial Regex ViewTreeClassRegex();
    private static Regex ViewTreeClass => ViewTreeClassRegex();

    private const string InjectPanelFiles = @"
        () => {
            const panel = document.getElementById('global-changes-panel');
            if (!panel) return false;
            panel.classList.remove('hidden');
            const comp = window.__changesPanel;
            if (!comp) return false;
            comp._cachedFiles = [
                { relativePath: 'src/Program.cs', status: 'modified' },
                { relativePath: 'src/Models/Customer.cs', status: 'modified' },
                { relativePath: 'src/Services/AuthService.cs', status: 'created' },
                { relativePath: 'tests/old_test.cs', status: 'deleted' }
            ];
            comp._isExpanded = true;
            panel.classList.add('expanded');
            comp._renderFiles();
            comp._updateUiState();
            return true;
        }
    ";

    [Test]
    [Category("ChangesPanel")]
    public async Task Panel_IsHiddenByDefault()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        var panel = Page.Locator("#global-changes-panel");
        await Expect(panel).ToHaveClassAsync(HiddenClass);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task Panel_BecomesVisibleWithFiles()
    {
        await GotoWithMockAsync("webview-mock.js");

        await Page.EvaluateAsync("() => { import('/js/components/changes.panel.component.js').then(m => { window.__changesPanel = m.changesPanelComponent; window.__changesPanel.setup(); }); }");
        await Task.Delay(300);

        await Page.EvaluateAsync(InjectPanelFiles);

        var panel = Page.Locator("#global-changes-panel");
        await Expect(panel).Not.ToHaveClassAsync(HiddenClass);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task Panel_ShowsHeaderAndToolbar()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Page.EvaluateAsync("() => { import('/js/components/changes.panel.component.js').then(m => { window.__changesPanel = m.changesPanelComponent; window.__changesPanel.setup(); }); }");
        await Task.Delay(300);
        await Page.EvaluateAsync(InjectPanelFiles);

        var panel = Page.Locator("#global-changes-panel");

        // Header
        await Expect(panel.Locator(".changes-title")).ToHaveTextAsync("Changes");
        await Expect(panel.Locator("#global-changes-count")).ToHaveTextAsync("(4 files)");

        // Toolbar buttons
        await Expect(panel.Locator("#review-all-btn")).ToHaveCountAsync(1);
        await Expect(panel.Locator("#open-all-btn")).ToHaveCountAsync(1);
        await Expect(panel.Locator("#discard-all-btn")).ToHaveCountAsync(1);
        await Expect(panel.Locator("#accept-all-btn")).ToHaveCountAsync(1);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task Panel_RendersFileListInListView()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Page.EvaluateAsync("() => { import('/js/components/changes.panel.component.js').then(m => { window.__changesPanel = m.changesPanelComponent; window.__changesPanel.setup(); }); }");
        await Task.Delay(300);
        await Page.EvaluateAsync(InjectPanelFiles);

        var panel = Page.Locator("#global-changes-panel");
        var filesList = panel.Locator("#global-files-list");

        // Should be in list view by default
        await Expect(filesList).ToHaveClassAsync(ViewListClass);

        // Should have 4 file items
        var fileItems = filesList.Locator(".file-item");
        await Expect(fileItems).ToHaveCountAsync(4);

        // Verify first file
        await Expect(fileItems.Nth(0).Locator(".file-name")).ToHaveTextAsync("Program.cs");
        await Expect(fileItems.Nth(0).Locator(".file-path-dir")).ToHaveTextAsync("src");
        await Expect(fileItems.Nth(0).Locator(".file-status")).ToHaveTextAsync("Modified");

        // Verify created file
        await Expect(fileItems.Nth(2).Locator(".file-status")).ToHaveTextAsync("New");

        // Verify deleted file
        await Expect(fileItems.Nth(3).Locator(".file-status")).ToHaveTextAsync("Deleted");
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task Panel_CollapseToggle_HidesBody()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Page.EvaluateAsync("() => { import('/js/components/changes.panel.component.js').then(m => { window.__changesPanel = m.changesPanelComponent; window.__changesPanel.setup(); }); }");
        await Task.Delay(300);
        await Page.EvaluateAsync(InjectPanelFiles);

        var panel = Page.Locator("#global-changes-panel");

        // Expanded by our inject
        await Expect(panel).ToHaveClassAsync(ExpandedClass);

        // Click header to collapse
        await panel.Locator("#changes-header-trigger").ClickAsync();

        // Should be collapsed
        await Expect(panel).Not.ToHaveClassAsync(ExpandedClass);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task Panel_CollapseToggle_ReExpandBody()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Page.EvaluateAsync("() => { import('/js/components/changes.panel.component.js').then(m => { window.__changesPanel = m.changesPanelComponent; window.__changesPanel.setup(); }); }");
        await Task.Delay(300);
        // Start expanded
        await Page.EvaluateAsync(InjectPanelFiles);

        var panel = Page.Locator("#global-changes-panel");

        // Collapse
        await panel.Locator("#changes-header-trigger").ClickAsync();
        await Expect(panel).Not.ToHaveClassAsync(ExpandedClass);

        // Re-expand
        await panel.Locator("#changes-header-trigger").ClickAsync();
        await Expect(panel).ToHaveClassAsync(ExpandedClass);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task Panel_ToggleViewMode_SwitchesToTree()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Page.EvaluateAsync("() => { import('/js/components/changes.panel.component.js').then(m => { window.__changesPanel = m.changesPanelComponent; window.__changesPanel.setup(); }); }");
        await Task.Delay(300);
        await Page.EvaluateAsync(InjectPanelFiles);

        var panel = Page.Locator("#global-changes-panel");
        var filesList = panel.Locator("#global-files-list");

        // Default is list
        await Expect(filesList).ToHaveClassAsync(ViewListClass);

        // Click toggle view mode
        await panel.Locator("#toggle-view-mode-btn").ClickAsync();

        // Should switch to tree
        await Expect(filesList).ToHaveClassAsync(ViewTreeClass);

        // Tree should have at least one folder row
        await Expect(filesList.Locator(".tree-folder-row")).ToHaveCountAsync(4);

        // Click again to switch back
        await panel.Locator("#toggle-view-mode-btn").ClickAsync();
        await Expect(filesList).ToHaveClassAsync(ViewListClass);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task Panel_DiscardAllButton_HidesPanel()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Page.EvaluateAsync("() => { import('/js/components/changes.panel.component.js').then(m => { window.__changesPanel = m.changesPanelComponent; window.__changesPanel.setup(); const comp = window.__changesPanel; comp.onDiscardAll.on(async () => { comp._cachedFiles = []; comp.updateChangesState({ visible: false, changedFiles: [] }, {}); return true; }); comp.setup(); }); }");
        await Task.Delay(300);
        await Page.EvaluateAsync(InjectPanelFiles);

        var panel = Page.Locator("#global-changes-panel");
        await Expect(panel).Not.ToHaveClassAsync(HiddenClass);

        // Click Discard all
        await panel.Locator("#discard-all-btn").ClickAsync();

        // Panel should hide after discarding
        await Expect(panel).ToHaveClassAsync(HiddenClass);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ChangedFilesMessage_ShowsTheCollapsedPanelWithTheCount()
    {
        await GotoConnectedAsync();

        var panel = Page.Locator("#global-changes-panel");
        await Expect(panel).ToHaveClassAsync(HiddenClass);

        await SendChangedFilesAsync("src/Program.cs", "src/Models/Customer.cs", "src/Services/AuthService.cs");

        await Expect(panel).Not.ToHaveClassAsync(HiddenClass);
        await Expect(panel).Not.ToHaveClassAsync(ExpandedClass);
        await Expect(panel.Locator("#global-changes-count")).ToHaveTextAsync("(3 files)");
        await Expect(panel.Locator("#global-files-list .file-item")).ToHaveCountAsync(3);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ChangedFilesMessage_WithAnEmptyList_HidesThePanel()
    {
        await GotoConnectedAsync();
        await SendChangedFilesAsync("src/Program.cs");

        var panel = Page.Locator("#global-changes-panel");
        await Expect(panel).Not.ToHaveClassAsync(HiddenClass);

        await SendChangedFilesAsync();

        await Expect(panel).ToHaveClassAsync(HiddenClass);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ChangedFilesMessage_WhileThePanelIsExpanded_KeepsItExpanded()
    {
        await GotoConnectedAsync();
        await SendChangedFilesAsync("src/Program.cs");

        var panel = Page.Locator("#global-changes-panel");
        await panel.Locator(".changes-title").ClickAsync();
        await Expect(panel).ToHaveClassAsync(ExpandedClass);

        await SendChangedFilesAsync("src/Program.cs", "src/Models/Customer.cs");

        await Expect(panel.Locator("#global-changes-count")).ToHaveTextAsync("(2 files)");
        await Expect(panel).ToHaveClassAsync(ExpandedClass);
        await Expect(panel).Not.ToHaveClassAsync(HiddenClass);
    }

    // ---------- Modes: the button under the last answer, no panel, the menu item ----------

    private ILocator PromptInput => Page.Locator("#userInput");
    private ILocator SendButton => Page.Locator("#mainBtn");
    private ILocator ChangesPanel => Page.Locator("#global-changes-panel");
    private ILocator ChangesButton => Page.Locator(".message-changes-btn");

    [Test]
    [Category("ChangesPanel")]
    public async Task ButtonMode_ShowsTheChangesButtonUnderTheLastAnswer_AndNoPanel()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();

        await SetChangesSettingsAsync(changesPanelMode: "button");
        await SendChangedFilesAsync("src/Program.cs", "src/A.cs", "src/B.cs");

        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);

        var answer = Page.Locator(".ai-message").Last;
        await Expect(answer.Locator(".message-copy-btn")).ToHaveCountAsync(1, new() { Timeout = 3000 });

        var button = answer.Locator(".message-changes-btn");
        await Expect(button).ToHaveCountAsync(1);
        await Expect(button.Locator(".message-changes-count")).ToHaveTextAsync("3");
        await Expect(button).ToHaveAttributeAsync("title", "Show changes (3 files)");
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ButtonMode_ClickOpensTheExpandedPanel_AndTheSecondClickHidesIt()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();
        await SetChangesSettingsAsync(changesPanelMode: "button");
        await SendChangedFilesAsync("src/Program.cs", "src/A.cs", "src/B.cs");

        var button = Page.Locator(".ai-message").Last.Locator(".message-changes-btn");
        await Expect(button).ToHaveCountAsync(1, new() { Timeout = 3000 });

        await Page.Locator(".ai-message").Last.HoverAsync();
        await button.ClickAsync();

        await Expect(ChangesPanel).Not.ToHaveClassAsync(HiddenClass);
        await Expect(ChangesPanel).ToHaveClassAsync(ExpandedClass);
        await Expect(button).ToHaveAttributeAsync("title", "Hide changes");

        await Page.Locator(".ai-message").Last.HoverAsync();
        await button.ClickAsync();

        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);
        await Expect(button).ToHaveAttributeAsync("title", "Show changes (3 files)");
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ButtonMode_WhileTheAnswerIsProduced_NoButton_ThenOneButtonUnderTheNewAnswer()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();
        await SetChangesSettingsAsync(changesPanelMode: "button");
        await SendChangedFilesAsync("src/Program.cs");
        await Expect(ChangesButton).ToHaveCountAsync(1, new() { Timeout = 3000 });

        await SendPromptAsync("Second");
        int duringAnswer = await Page.EvaluateAsync<int>("() => document.querySelectorAll('.message-changes-btn').length");
        Assert.That(duringAnswer, Is.Zero, "the button is not shown while the answer is produced");

        await WaitForIdleAsync();

        await Expect(ChangesButton).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Expect(Page.Locator(".ai-message").Last.Locator(".message-changes-btn")).ToHaveCountAsync(1);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ButtonMode_TwoIdenticalMessages_KeepOneButton()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();
        await SetChangesSettingsAsync(changesPanelMode: "button");

        await SendChangedFilesAsync("src/Program.cs", "src/A.cs");
        await SendChangedFilesAsync("src/Program.cs", "src/A.cs");

        await Expect(ChangesButton).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Expect(ChangesButton.Locator(".message-changes-count")).ToHaveTextAsync("2");
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ButtonMode_OneOfThreeFilesAccepted_ShowsTwo()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();
        await SetChangesSettingsAsync(changesPanelMode: "button");
        await SendChangedFilesAsync("src/Program.cs", "src/A.cs", "src/B.cs");
        await Expect(ChangesButton.Locator(".message-changes-count")).ToHaveTextAsync("3", new() { Timeout = 3000 });

        await SendChangedFilesAsync("src/Program.cs", "src/A.cs");

        await Expect(ChangesButton).ToHaveCountAsync(1);
        await Expect(ChangesButton.Locator(".message-changes-count")).ToHaveTextAsync("2");
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ButtonMode_ChatLoadedFromHistory_ShowsTheButtonUnderTheLastAnswer()
    {
        await GotoWithRegenerateMockAsync();
        await SetChangesSettingsAsync(changesPanelMode: "button");
        await LoadHistoryAsync();
        await SendChangedFilesAsync("src/Program.cs");

        await Expect(Page.Locator(".ai-message").Last.Locator(".message-changes-btn")).ToHaveCountAsync(1, new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ButtonMode_AnswerStoppedByTheUser_ShowsTheButtonOnceTheChangesArrive()
    {
        await GotoWithMockAsync("webview-mock-slow-streaming.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await SetChangesSettingsAsync(changesPanelMode: "button");

        await SendPromptAsync("Hello");
        await Expect(SendButton).ToHaveTextAsync("Stop", new() { Timeout = 3000 });
        await Page.EvaluateAsync("() => { window.__emitBridgeMessage({ Type: 'ChatSessionStart' }); window.__emitBridgeMessage({ Type: 'StreamContent', Payload: 'partial answer', Count: 1, TokensPerSecond: 1 }); }");
        await SendButton.ClickAsync();
        await WaitForIdleAsync();
        await SendChangedFilesAsync("src/Program.cs");

        await Expect(Page.Locator(".ai-message").Last.Locator(".message-changes-btn")).ToHaveCountAsync(1, new() { Timeout = 3000 });
    }

    /// <summary>Puts a stopped exchange into the chat the way a chat loaded from the history arrives.</summary>
    private async Task LoadHistoryAsync()
    {
        await Page.EvaluateAsync(
            "() => import('/js/services/app.manager.js').then(m => m.default.onHistoryLoaded.emit([" +
            "{ role: 'user', content: 'stopped prompt' }, { role: 'assistant', content: 'stopped response' }]))");
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ButtonMode_ListEmptiedWhileThePanelIsOpen_ThenNewChanges_ShowsOnlyTheButton()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();
        await SetChangesSettingsAsync(changesPanelMode: "button");
        await SendChangedFilesAsync("src/Program.cs");

        var button = Page.Locator(".ai-message").Last.Locator(".message-changes-btn");
        await Expect(button).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Page.Locator(".ai-message").Last.HoverAsync();
        await button.ClickAsync();
        await Expect(ChangesPanel).Not.ToHaveClassAsync(HiddenClass);

        await SendChangedFilesAsync();

        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);
        await Expect(ChangesButton).ToHaveCountAsync(0);

        await SendChangedFilesAsync("src/Program.cs");

        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);
        await Expect(ChangesButton).ToHaveCountAsync(1, new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task HiddenMode_ShowsNoPanelAndNoButton_TheMenuItemOpensAndHidesThePanel()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();
        await SetChangesSettingsAsync(changesPanelMode: "hidden");
        await SendChangedFilesAsync("src/Program.cs", "src/A.cs");

        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);
        await Expect(ChangesButton).ToHaveCountAsync(0);

        await Page.Locator("#menu-btn").ClickAsync();
        var item = Page.Locator("#dropdown-menu button[data-action='changes']");
        await Expect(item).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(item).ToContainTextAsync("Changes (2)");
        await item.ClickAsync();

        await Expect(ChangesPanel).Not.ToHaveClassAsync(HiddenClass);
        await Expect(ChangesPanel).ToHaveClassAsync(ExpandedClass);
        await Expect(ChangesButton).ToHaveCountAsync(0);
        Assert.That(await ChangesButton.CountAsync(), Is.Zero, "the hidden mode has no button in the chat");

        await Page.Locator("#menu-btn").ClickAsync();
        await item.ClickAsync();

        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);
    }

    [TestCase("button")]
    [TestCase("hidden")]
    [Category("ChangesPanel")]
    public async Task EmptyChat_PanelOpensFromTheMenu_InButtonAndHiddenModes(string mode)
    {
        await GotoConnectedAsync();
        await SetChangesSettingsAsync(changesPanelMode: mode);
        await SendChangedFilesAsync("src/Program.cs");

        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);
        await Expect(ChangesButton).ToHaveCountAsync(0);

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("#dropdown-menu button[data-action='changes']").ClickAsync();

        await Expect(ChangesPanel).Not.ToHaveClassAsync(HiddenClass);
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task HiddenMode_WithoutChanges_TheMenuItemLooksInactive()
    {
        await GotoConnectedAsync();
        await SetChangesSettingsAsync(changesPanelMode: "hidden");

        await Page.Locator("#menu-btn").ClickAsync();
        var item = Page.Locator("#dropdown-menu button[data-action='changes']");
        await Expect(item).ToBeDisabledAsync();
        await item.HoverAsync();

        await Expect(item).ToHaveCSSAsync("opacity", "0.5");
        await Expect(item).ToHaveCSSAsync("cursor", "default");
        await Expect(item).ToHaveCSSAsync("background-color", "rgba(0, 0, 0, 0)");
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task PanelMode_HasNoChangesMenuItem()
    {
        await GotoConnectedAsync();
        await SendChangedFilesAsync("src/Program.cs");

        await Page.Locator("#menu-btn").ClickAsync();

        await Expect(Page.Locator("#dropdown-menu button[data-action='changes']")).ToBeHiddenAsync(new() { Timeout = 2000 });
    }

    [Test]
    [Category("ChangesPanel")]
    public async Task ChangingTheMode_WhileThePanelIsOpenedByTheButton_AppliesAtOnce()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();
        await SetChangesSettingsAsync(changesPanelMode: "button");
        await SendChangedFilesAsync("src/Program.cs", "src/A.cs");

        var button = Page.Locator(".ai-message").Last.Locator(".message-changes-btn");
        await Expect(button).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Page.Locator(".ai-message").Last.HoverAsync();
        await button.ClickAsync();
        await Expect(ChangesPanel).Not.ToHaveClassAsync(HiddenClass);

        await SetChangesSettingsAsync(changesPanelMode: "panel");

        await Expect(ChangesPanel).Not.ToHaveClassAsync(HiddenClass);
        await Expect(ChangesButton).ToHaveCountAsync(0);

        await SetChangesSettingsAsync(changesPanelMode: "button");
        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);

        await Page.Locator(".ai-message").Last.HoverAsync();
        await Page.Locator(".ai-message").Last.Locator(".message-changes-btn").ClickAsync();
        await Expect(ChangesPanel).Not.ToHaveClassAsync(HiddenClass);

        await SetChangesSettingsAsync(changesPanelMode: "hidden");

        await Expect(ChangesPanel).ToHaveClassAsync(HiddenClass);
        await Expect(ChangesButton).ToHaveCountAsync(0);
    }

    /// <summary>
    /// Regenerate and Edit end their tooltip with what happens to the files of the answer they replace; the text follows
    /// the settings and comes back after an edit was cancelled.
    /// </summary>
    [Test]
    [Category("ChangesPanel")]
    public async Task ExchangeActionTooltips_FollowTheFileChangeSettings()
    {
        await GotoWithRegenerateMockAsync();
        await SendPromptAsync("Hello");
        await WaitForIdleAsync();

        var regenerate = Page.Locator(".ai-message").First.Locator(".message-regenerate-btn");
        var edit = Page.Locator(".user-message").First.Locator(".message-edit-btn");
        await Expect(regenerate).ToHaveCountAsync(1, new() { Timeout = 5000 });

        await Expect(regenerate).ToHaveAttributeAsync("title",
            "Regenerate response with the selected model. File edits are not undone.");
        await Expect(edit).ToHaveAttributeAsync("title",
            "Edit prompt. Sending replaces the last response. File edits are not undone.");

        await SetChangesSettingsAsync(keepChangesMode: "last-request");

        await Expect(regenerate).ToHaveAttributeAsync("title",
            "Regenerate response with the selected model. File edits are not undone. If the new response edits files, they can no longer be discarded.");
        await Expect(edit).ToHaveAttributeAsync("title",
            "Edit prompt. Sending replaces the last response. File edits are not undone. If the new response edits files, they can no longer be discarded.");

        await SetChangesSettingsAsync(replacedAnswerMode: "discard");

        const string discardedRegenerate = "Regenerate response with the selected model. File edits of the replaced response are discarded.";
        const string discardedEdit = "Edit prompt. Sending replaces the last response. File edits of the replaced response are discarded.";
        await Expect(regenerate).ToHaveAttributeAsync("title", discardedRegenerate);
        await Expect(edit).ToHaveAttributeAsync("title", discardedEdit);

        await Page.Locator(".user-message").First.HoverAsync();
        await edit.ClickAsync();
        await Expect(regenerate).ToBeDisabledAsync(new() { Timeout = 3000 });

        await PromptInput.PressAsync("Escape");

        await Expect(regenerate).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Expect(regenerate).ToHaveAttributeAsync("title", discardedRegenerate);
        await Expect(edit).ToHaveAttributeAsync("title", discardedEdit);
    }

    private async Task GotoWithRegenerateMockAsync()
    {
        await GotoWithMockAsync("webview-mock-regenerate.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 3000 });
    }

    private async Task SendPromptAsync(string text)
    {
        await PromptInput.FillAsync(text);
        await SendButton.ClickAsync();
    }

    private async Task WaitForIdleAsync()
    {
        await Expect(SendButton).ToHaveTextAsync("Send", new() { Timeout = 10000 });
    }

    /// <summary>Changes the settings the chat reads, the way a saved settings file does.</summary>
    private async Task SetChangesSettingsAsync(string? changesPanelMode = null, string? keepChangesMode = null, string? replacedAnswerMode = null)
    {
        var fields = new List<string>();
        if (changesPanelMode != null) fields.Add("ChangesPanelMode: '" + changesPanelMode + "'");
        if (keepChangesMode != null) fields.Add("KeepChangesMode: '" + keepChangesMode + "'");
        if (replacedAnswerMode != null) fields.Add("ReplacedAnswerMode: '" + replacedAnswerMode + "'");

        string patch = "{ " + string.Join(", ", fields) + " }";

        await Page.EvaluateAsync("() => import('/js/store/settings.store.js').then(m => m.default.setState(" + patch + "))");
    }

    private async Task GotoConnectedAsync()
    {
        await GotoWithMockAsync("webview-mock-streaming.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
    }

    /// <summary>Sends the message the host sends when the list of changed files changes.</summary>
    private async Task SendChangedFilesAsync(params string[] paths)
    {
        await Page.EvaluateAsync(
            "paths => window.__emitBridgeMessage({ Type: 'SnapshotFilesChanged', ChangedFiles: paths.map(p => ({ relativePath: p, status: 'modified' })) })",
            paths);
    }
}
