namespace LMLocal.Tests.E2E.AppTests;

using System.Text.RegularExpressions;

[TestFixture]
public partial class ChatHistoryDialogTests : AppTestBase
{
    [GeneratedRegex(@"\bshow\b")]
    private static partial Regex ShowClassRegex();
    private static Regex ShowClass => ShowClassRegex();

    [GeneratedRegex(@"\bspinning\b")]
    private static partial Regex SpinningClassRegex();
    private static Regex SpinningClass => SpinningClassRegex();

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_DialogOpens_FromMenu()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open menu
        await Page.Locator("#menu-btn").ClickAsync();
        await Expect(Page.Locator("#dropdown-menu")).ToHaveClassAsync(ShowClass);

        // Click "Chat history..." action
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        // Dialog must be visible
        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 3000 });

        // Menu must close after action
        await Expect(Page.Locator("#dropdown-menu")).Not.ToHaveClassAsync(ShowClass);
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_ShowsSessions_WhenSessionsExist()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 3000 });

        // Wait for loading to complete — cards appear
        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Verify first card content
        var firstCard = cards.First;
        await Expect(firstCard.Locator(".chat-history-prompt"))
            .ToContainTextAsync("How do I refactor this class to use dependency injection?");

        // Each card must have a "Load" button
        var loadButtons = Page.Locator("#chat-history-container .chat-history-load");
        await Expect(loadButtons).ToHaveCountAsync(3);
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Close_ClosesDialog()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 3000 });

        await Page.Locator("#chat-history-close").ClickAsync();

        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Filter_FiltersSessions()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 3000 });

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Type filter that matches only one session
        await Page.Locator("#chat-history-filter-input").FillAsync("CS1061");

        // Only one card should remain
        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Expect(cards.First.Locator(".chat-history-prompt"))
            .ToContainTextAsync("CS1061");

        // Clear filter — all 3 should return
        await Page.Locator("#chat-history-filter-input").FillAsync("");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Filter_NoMatch_ShowsEmptyState()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 3000 });

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Type filter that matches nothing
        await Page.Locator("#chat-history-filter-input").FillAsync("ZZZ_NONEXISTENT_ZZZ");

        // Cards disappear, empty placeholder visible
        await Expect(cards).ToHaveCountAsync(0, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-history-container .empty-placeholder"))
            .ToBeVisibleAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_LoadSession_TriggersLoadAndClosesDialog()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 3000 });

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Click "Load" on the first card (session-aaa-111)
        await cards.First.Locator(".chat-history-load").ClickAsync();

        // Dialog must close after successful load
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 5000 });

        // Messages must be rendered in chat container
        await Expect(Page.Locator("#chat-container > *")).Not.ToHaveCountAsync(0, new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_LoadThatFails_KeepsTheChatOnScreen()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        var dialog = Page.Locator("#chat-history-dialog");
        var cards = Page.Locator("#chat-history-container .chat-history-card");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });
        await cards.First.Locator(".chat-history-load").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 5000 });
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("Second answer", new() { Timeout = 5000 });

        await Page.EvaluateAsync("window.__unreadableSession = 'session-ccc-333'; window.__currentHistoryDelay = 1000");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });
        await cards.Nth(2).Locator(".chat-history-load").ClickAsync();

        // The input stays closed until the chat is drawn again, so a prompt cannot get above it.
        await Expect(Page.Locator("#userInput")).ToBeDisabledAsync(new() { Timeout = 500 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(0, new() { Timeout = 500 });

        await Expect(dialog.Locator(".error-placeholder")).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("Second answer", new() { Timeout = 5000 });
        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container")).Not.ToContainTextAsync("Here are the tests");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Refresh_ReloadsSessions()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 3000 });

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Click refresh — spinner should appear then disappear
        var refreshBtn = Page.Locator("#chat-history-refresh-btn");
        await refreshBtn.ClickAsync();

        // After refresh (same mock data), cards should still be 3
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Spinner should not persist (class removed after reload)
        await Expect(refreshBtn).Not.ToHaveClassAsync(SpinningClass, new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Reopen_ResetsFilter()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open chat history
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3);

        // Apply filter → 1 session remains
        await Page.Locator("#chat-history-filter-input").FillAsync("CS1061");
        await Expect(cards).ToHaveCountAsync(1);

        // Close
        await Page.Locator("#chat-history-close").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        // Reopen — filter must be reset, all sessions shown again
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();

        await Expect(Page.Locator("#chat-history-filter-input")).ToHaveValueAsync("");
        await Expect(cards).ToHaveCountAsync(3);
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Refresh_PreservesFilter()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3);

        // Apply filter → 1 session remains
        await Page.Locator("#chat-history-filter-input").FillAsync("CS1061");
        await Expect(cards).ToHaveCountAsync(1);

        // Refresh
        var refreshBtn = Page.Locator("#chat-history-refresh-btn");
        await refreshBtn.ClickAsync();
        await Expect(refreshBtn).Not.ToHaveClassAsync(SpinningClass, new() { Timeout = 3000 });

        // Filter must be preserved after refresh → still 1 session
        await Expect(Page.Locator("#chat-history-filter-input")).ToHaveValueAsync("CS1061");
        await Expect(cards).ToHaveCountAsync(1);
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Reopen_ResetsSort()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3);

        // Default sort: newest first → latest session (session-aaa-111) is first
        await Expect(cards.First.Locator(".chat-history-prompt"))
            .ToContainTextAsync("How do I refactor this class to use dependency injection?");

        // Toggle sort → oldest first → earliest session (session-ccc-333) is first
        await Page.Locator("#chat-history-sort-btn").ClickAsync();
        await Expect(cards.First.Locator(".chat-history-prompt"))
            .ToContainTextAsync("Generate unit tests for the OrderService class");

        // Close
        await Page.Locator("#chat-history-close").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        // Reopen — sort must be reset to newest first
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(cards).ToHaveCountAsync(3);

        await Expect(cards.First.Locator(".chat-history-prompt"))
            .ToContainTextAsync("How do I refactor this class to use dependency injection?");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Cards_ShowModelBadge()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var dialog = Page.Locator("#chat-history-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 3000 });

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // One model: shown as is
        await Expect(cards.First.Locator(".chat-history-model"))
            .ToHaveTextAsync("qwen3-coder", new() { Timeout = 3000 });

        // Several models: collapsed to "<first> +N", the full list lives in the tooltip
        var multiModelCard = cards.Nth(1);
        await Expect(multiModelCard.Locator(".chat-history-model"))
            .ToHaveTextAsync("qwen3-coder +1");
        await Expect(multiModelCard.Locator(".chat-history-model"))
            .ToHaveAttributeAsync("title", "qwen3-coder, deepseek-chat");

        // Legacy session without model information: no badge at all
        await Expect(cards.Nth(2).Locator(".chat-history-model"))
            .ToHaveCountAsync(0);
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Cards_ShowOneSolutionBadge()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeVisibleAsync(new() { Timeout = 3000 });

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // The solution of the first line of the session: its name, the path in the tooltip
        var badge = cards.First.Locator(".chat-history-solution");
        await Expect(badge).ToHaveCountAsync(1);
        await Expect(badge).ToHaveTextAsync("LMLocal");
        await Expect(badge).ToHaveAttributeAsync("title", @"D:\Work\lmlocal\LMLocal.sln");

        // A session that records no solution shows no badge
        await Expect(cards.Nth(1).Locator(".chat-history-solution")).ToHaveCountAsync(0);

        // The text filter also matches the solution name
        await Page.Locator("#chat-history-filter-input").FillAsync("lmlocal");
        await Expect(cards).ToHaveCountAsync(1);
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_Filter_MatchesModelIds()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // "deepseek-chat" appears only in the model list of the second session, never in a prompt
        await Page.Locator("#chat-history-filter-input").FillAsync("deepseek-chat");

        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Expect(cards.First.Locator(".chat-history-prompt"))
            .ToContainTextAsync("CS1061");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_LoadedSession_ShowsModelInStepsNote()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Load the session whose second answer was produced by a tool round
        await cards.First.Locator(".chat-history-load").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeHiddenAsync(new() { Timeout = 5000 });

        await Expect(Page.Locator("#chat-container"))
            .ToContainTextAsync("qwen3-coder · 1 step taken (history)", new() { Timeout = 5000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_LoadedSession_ShowsModelWithoutSteps()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        await cards.First.Locator(".chat-history-load").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeHiddenAsync(new() { Timeout = 5000 });

        // The first answer needed no tool round: the model alone is shown, still marked as restored history.
        await Expect(Page.Locator(".ai-message").First)
            .ToContainTextAsync("qwen3-coder (history)", new() { Timeout = 5000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_LoadedSession_ListsEveryModelOfTheCot()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Second session: the model was switched between the tool round and the answer.
        await cards.Nth(1).Locator(".chat-history-load").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeHiddenAsync(new() { Timeout = 5000 });

        await Expect(Page.Locator("#chat-container"))
            .ToContainTextAsync("qwen3-coder, deepseek-chat · 1 step taken (history)", new() { Timeout = 5000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_LoadedLegacySession_HasNoModelNote()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        // Third session stands for a log written before model ids were persisted: no model, no steps, no note.
        await cards.Nth(2).Locator(".chat-history-load").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeHiddenAsync(new() { Timeout = 5000 });

        await Expect(Page.Locator("#chat-container .ai-message")).ToHaveCountAsync(1, new() { Timeout = 5000 });
        await Expect(Page.Locator("#chat-container")).Not.ToContainTextAsync("(history)");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_SolutionSelection_DefaultsToTheOpenSolution()
    {
        await OpenChatHistoryWithSolutionsAsync();

        // The open solution is selected first and only its sessions are listed.
        await Expect(Page.Locator("#chat-history-solution-select"))
            .ToHaveValueAsync("mock-solution-lmlocal", new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-history-solution-select option:checked"))
            .ToHaveTextAsync("LMLocal (current)");

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Expect(cards.First.Locator(".chat-history-prompt"))
            .ToContainTextAsync("How do I refactor this class to use dependency injection?");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_SolutionSelection_AllSolutions_ShowsEverySession()
    {
        await OpenChatHistoryWithSolutionsAsync();

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });

        await Page.Locator("#chat-history-solution-select").SelectOptionAsync(new SelectOptionValue { Label = "All workspaces" });

        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-history-solution-select")).ToHaveValueAsync("");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_SolutionSelection_KeepsTheFilterInsideTheSolution()
    {
        await OpenChatHistoryWithSolutionsAsync();

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });

        // The session with that prompt belongs to another solution, so nothing matches inside the open one.
        await Page.Locator("#chat-history-filter-input").FillAsync("CS1061");
        await Expect(cards).ToHaveCountAsync(0, new() { Timeout = 3000 });

        await Page.Locator("#chat-history-solution-select").SelectOptionAsync(new SelectOptionValue { Label = "All workspaces" });
        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Expect(cards.First.Locator(".chat-history-prompt")).ToContainTextAsync("CS1061");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_SolutionSelection_Reopen_SelectsTheOpenSolutionAgain()
    {
        await OpenChatHistoryWithSolutionsAsync();

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Page.Locator("#chat-history-solution-select").SelectOptionAsync(new SelectOptionValue { Label = "All workspaces" });
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        await Page.Locator("#chat-history-close").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        await Expect(Page.Locator("#chat-history-solution-select"))
            .ToHaveValueAsync("mock-solution-lmlocal", new() { Timeout = 3000 });
        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_WithoutASolution_SelectsAllSolutions()
    {
        await GotoWithMockAsync("webview-mock-chat-history.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        await Expect(Page.Locator("#chat-history-solution-select")).ToHaveValueAsync("", new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-history-solution-select option:checked")).ToHaveTextAsync("All workspaces");
        await Expect(Page.Locator("#chat-history-container .chat-history-card")).ToHaveCountAsync(3, new() { Timeout = 3000 });
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_ClosedWhileLoading_LeavesNoHandlerBehind()
    {
        await GotoWithMockAsync("webview-mock-chat-history-solutions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // The first list is held back, so the dialog can be closed while it is still loading.
        await Page.EvaluateAsync("() => { window.__mockChatHistoryDelayMs = 1000; }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeVisibleAsync(new() { Timeout = 3000 });

        await Page.Locator("#chat-history-close").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });

        // The next open answers each action once: the closed dialog left no handler on the page.
        await Page.EvaluateAsync("() => { window.__mockChatHistoryDelayMs = 0; window.__mockChatHistoryCalls = { sessions: 0, session: 0 }; }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeVisibleAsync(new() { Timeout = 3000 });

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(1, new() { Timeout = 3000 });

        await Page.Locator("#chat-history-solution-select").SelectOptionAsync(new SelectOptionValue { Label = "All workspaces" });
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        await cards.First.Locator(".chat-history-load").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeHiddenAsync(new() { Timeout = 5000 });

        var calls = await Page.EvaluateAsync<int[]>("() => [window.__mockChatHistoryCalls.sessions, window.__mockChatHistoryCalls.session]");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(calls[0], Is.EqualTo(2), "one list request for the open dialog and one for the change of the solution");
            Assert.That(calls[1], Is.EqualTo(1), "the card is loaded once");
        }
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_ClosedWhileRefreshing_StopsTheSpinner()
    {
        var pageErrors = new List<string>();
        Page.PageError += (_, error) => pageErrors.Add(error);

        await OpenChatHistoryWithSolutionsAsync();
        await Expect(Page.Locator("#chat-history-container .chat-history-card")).ToHaveCountAsync(1, new() { Timeout = 3000 });

        // The refreshed list is held back, so the dialog closes before it arrives.
        await Page.EvaluateAsync("() => { window.__mockChatHistoryDelayMs = 1000; }");

        var refreshBtn = Page.Locator("#chat-history-refresh-btn");
        await refreshBtn.ClickAsync();
        await Expect(refreshBtn).ToHaveClassAsync(SpinningClass, new() { Timeout = 3000 });

        await Page.Locator("#chat-history-close").ClickAsync();
        await Expect(Page.Locator("#chat-history-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });

        await Page.EvaluateAsync("() => { window.__mockChatHistoryDelayMs = 0; }");
        await Page.WaitForFunctionAsync("() => window.__mockChatHistoryPending === 0", null, new() { Timeout = 5000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();
        await Expect(Page.Locator("#chat-history-container .chat-history-card")).ToHaveCountAsync(1, new() { Timeout = 3000 });

        await Expect(refreshBtn).Not.ToHaveClassAsync(SpinningClass, new() { Timeout = 3000 });
        Assert.That(pageErrors, Is.Empty, "the answer of the closed dialog throws nothing");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_SolutionSelection_KeepsTheSelectOptions()
    {
        await OpenChatHistoryWithSolutionsAsync();

        var select = Page.Locator("#chat-history-solution-select");
        var options = select.Locator("option");
        await Expect(options).ToHaveCountAsync(3, new() { Timeout = 3000 });
        var shownOptions = await options.AllTextContentsAsync();

        await Page.EvaluateAsync("() => { window.__mockChatHistoryCalls = { sessions: 0, session: 0 }; }");

        await select.SelectOptionAsync(new SelectOptionValue { Label = "All workspaces" });

        var cards = Page.Locator("#chat-history-container .chat-history-card");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 3000 });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await options.AllTextContentsAsync(), Is.EqualTo(shownOptions),
                "the selection keeps the options it already shows");
            Assert.That(await Page.EvaluateAsync<int>("() => window.__mockChatHistoryCalls.sessions"), Is.EqualTo(1),
                "a change of the solution reads the cards only");
        }

        var refreshBtn = Page.Locator("#chat-history-refresh-btn");
        await refreshBtn.ClickAsync();
        await Expect(refreshBtn).Not.ToHaveClassAsync(SpinningClass, new() { Timeout = 3000 });

        Assert.That(await Page.EvaluateAsync<int>("() => window.__mockChatHistoryCalls.sessions"), Is.EqualTo(2),
            "a refresh asks for the solutions again");
    }

    [Test]
    [Category("ChatHistory")]
    public async Task ChatHistory_SolutionWithoutSessions_ShowsTheEmptyStateOfThatSolution()
    {
        await GotoWithMockAsync("webview-mock-chat-history-solutions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync("() => { window.__mockChatHistoryEmptySolution = true; }");

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        var empty = Page.Locator("#chat-history-container .empty-placeholder");
        await Expect(empty).ToBeVisibleAsync(new() { Timeout = 3000 });
        await Expect(empty).ToContainTextAsync("No sessions for LMLocal yet.");
    }

    private async Task OpenChatHistoryWithSolutionsAsync()
    {
        await GotoWithMockAsync("webview-mock-chat-history-solutions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action=\"open-chat-history\"]").ClickAsync();

        await Expect(Page.Locator("#chat-history-dialog")).ToBeVisibleAsync(new() { Timeout = 3000 });
    }
}
