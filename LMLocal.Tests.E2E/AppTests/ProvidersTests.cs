namespace LMLocal.Tests.E2E.AppTests;

[TestFixture]
public class ProvidersTests : AppTestBase
{
    [Test]
    [Category("Providers")]
    public async Task Open_ProvidersDialog_IsVisible()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open providers dialog from menu
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        // Wait for list to be populated
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");

        // Verify header and content
        await Expect(dialog.Locator(".modal-header")).ToHaveTextAsync("Providers");
        await Expect(dialog.Locator("#provider-add-btn")).ToHaveCountAsync(1);
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_HasAddProfileButton()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open providers dialog
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        // Wait for list to be populated
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");

        // Verify "Add Profile" button exists and is visible
        var addBtn = dialog.Locator("#provider-add-btn");
        await Expect(addBtn).ToHaveCountAsync(1);
        await Expect(addBtn).ToHaveTextAsync("+ Add Profile");
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_HasCancelAndSaveButtons()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open providers dialog
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        // Wait for list to be populated
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");

        // Verify cancel button
        var cancelBtn = dialog.Locator("#providers-modal-cancel");
        await Expect(cancelBtn).ToHaveCountAsync(1);
        await Expect(cancelBtn).ToHaveTextAsync("Cancel");

        // Verify save button
        var saveBtn = dialog.Locator("#providers-modal-confirm");
        await Expect(saveBtn).ToHaveCountAsync(1);
        await Expect(saveBtn).ToHaveTextAsync("Save");
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_ClicksAddButton_ShowsFormAndReturnsToList()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open providers dialog
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        // Wait for list to be populated
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");

        // Verify list view is visible
        var listView = dialog.Locator("#providers-list-view");
        var formView = dialog.Locator("#provider-form-view");

        // List should be visible, form should be hidden
        await Expect(listView).Not.ToHaveClassAsync("hidden");
        await Expect(formView).ToHaveClassAsync("hidden");

        // Click "Add Profile" button
        var addBtn = dialog.Locator("#provider-add-btn");
        await addBtn.ClickAsync();

        // Verify form view is now visible
        await Expect(formView).Not.ToHaveClassAsync("hidden");
        await Expect(listView).ToHaveClassAsync("hidden");

        // Verify form fields are empty for new provider
        var nameInput = dialog.Locator("[data-setting='name']");
        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");
        var keyInput = dialog.Locator("[data-setting='customApiKey']");

        await Expect(nameInput).ToHaveValueAsync("");
        await Expect(typeSelect).ToHaveValueAsync("openai");
        await Expect(urlInput).ToHaveValueAsync("");
        await Expect(keyInput).ToHaveValueAsync("");

        // Fill in the form
        await nameInput.FillAsync("My Test Provider");
        await typeSelect.SelectOptionAsync("ollama");
        await urlInput.FillAsync("http://localhost:11434");
        await keyInput.FillAsync("test-api-key");

        // Verify form fields have values
        await Expect(nameInput).ToHaveValueAsync("My Test Provider");
        await Expect(typeSelect).ToHaveValueAsync("ollama");
        await Expect(urlInput).ToHaveValueAsync("http://localhost:11434");
        await Expect(keyInput).ToHaveValueAsync("test-api-key");

        // Click cancel to go back to list without saving
        var formCancelBtn = dialog.Locator("#provider-form-cancel");
        await formCancelBtn.ClickAsync();

        // Verify list view is visible again
        await Expect(listView).Not.ToHaveClassAsync("hidden");
        await Expect(formView).ToHaveClassAsync("hidden");
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_FillsFormAndApplies_AddsProviderToList()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open providers dialog
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        // Wait for list to be populated
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");

        // Click "Add Profile" button
        var addBtn = dialog.Locator("#provider-add-btn");
        await addBtn.ClickAsync();

        var formView = dialog.Locator("#provider-form-view");
        await Expect(formView).Not.ToHaveClassAsync("hidden");

        // Fill in the form
        var nameInput = dialog.Locator("[data-setting='name']");
        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");
        var keyInput = dialog.Locator("[data-setting='customApiKey']");

        await nameInput.FillAsync("Test OpenAI Provider");
        await typeSelect.SelectOptionAsync("openai");
        await urlInput.FillAsync("https://api.openai.com/v1");
        await keyInput.FillAsync("sk-test-key-123");

        // Click Apply button (form-save — commits to in-memory list, does NOT close dialog)
        var formSaveBtn = dialog.Locator("#provider-form-save");
        await formSaveBtn.ClickAsync();

        // Verify form closes and list view is shown (dialog still open)
        var listView = dialog.Locator("#providers-list-view");
        await Expect(listView).Not.ToHaveClassAsync("hidden");
        await Expect(formView).ToHaveClassAsync("hidden");

        // Verify the provider was added to the in-memory list
        var listContainer = dialog.Locator("#providers-list-container");
        var providerCards = listContainer.Locator(".provider-card");
        await Expect(providerCards).ToHaveCountAsync(1);

        // Verify provider details in the card
        var providerCard = providerCards.First;
        await Expect(providerCard.Locator(".provider-card-name")).ToHaveTextAsync("Test OpenAI Provider");
        await Expect(providerCard.Locator(".provider-card-type")).ToHaveTextAsync("OpenAI");
        await Expect(providerCard.Locator(".provider-card-meta")).ToHaveTextAsync("https://api.openai.com/v1");

        // Now click the main Save button to persist and close the dialog
        await dialog.Locator("#providers-modal-confirm").ClickAsync();

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("Providers")]
    public async Task CloseDialog_CancelButton_ClosesDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open providers dialog
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");

        // Click Cancel
        await dialog.Locator("#providers-modal-cancel").ClickAsync();

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("Providers")]
    public async Task CloseDialog_EscapeKey_ClosesDialog()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open providers dialog
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");

        // Press Escape
        await Page.Keyboard.PressAsync("Escape");

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("Providers")]
    public async Task CloseDialog_SaveButton_ClosesDialogWithChanges()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Open providers dialog
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");

        // Add a provider first (unlike the empty-dialog test above)
        await dialog.Locator("#provider-add-btn").ClickAsync();

        var nameInput = dialog.Locator("[data-setting='name']");
        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");
        var keyInput = dialog.Locator("[data-setting='customApiKey']");

        await nameInput.FillAsync("My Ollama Provider");
        await typeSelect.SelectOptionAsync("ollama");
        await urlInput.FillAsync("http://localhost:11434");
        await keyInput.FillAsync("ollama-key");

        // Apply in form (commits to in-memory list, returns to list view)
        await dialog.Locator("#provider-form-save").ClickAsync();
        await Expect(dialog.Locator("#providers-list-view")).Not.ToHaveClassAsync("hidden");

        // Click main Save to persist changes and close dialog
        await dialog.Locator("#providers-modal-confirm").ClickAsync();

        // Verify dialog is closed
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    /// <summary>
    /// Overrides the providers bridge mock to return 3 custom providers
    /// in a deliberately unsorted order (Bravo, Charlie, Alpha).
    /// </summary>
    private async Task OverrideProvidersWithThreeAsync()
    {
        await Page.EvaluateAsync(@"() => {
            window.__providersOverride = {
                GetProvidersAsync: async () => JSON.stringify({
                    success: true,
                    data: {
                        providers: [
                            { id: 1, name: 'Bravo', providerType: 'ollama', customBaseUrl: 'http://192.168.1.10:11434', customApiKey: '' },
                            { id: 2, name: 'Charlie', providerType: 'lmstudio', customBaseUrl: 'http://192.168.1.11:1234', customApiKey: '' },
                            { id: 3, name: 'Alpha', providerType: 'openai', customBaseUrl: 'https://10.0.0.3:8443', customApiKey: '' }
                        ],
                        providerTypes: [
                            { key: 'openai', displayName: 'OpenAI' },
                            { key: 'ollama', displayName: 'Ollama' },
                            { key: 'lmstudio', displayName: 'LM Studio' }
                        ]
                    }
                }),
                UpdateProvidersAsync: async (json) => true,
            };
        }");
    }

    private async Task OpenProvidersDialogAsync()
    {
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator("button[data-action='open-providers']").ClickAsync();
        await Expect(Page.Locator("#providers-dialog")).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => document.querySelector('#providers-list-container')?.children.length > 0");
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_Filter_FiltersByNameTypeUrl()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersWithThreeAsync();

        await OpenProvidersDialogAsync();

        var cards = Page.Locator("#providers-list-container .provider-card");
        await Expect(cards).ToHaveCountAsync(3);

        // By name
        await Page.Locator("#provider-filter-input").FillAsync("alpha");
        await Expect(cards).ToHaveCountAsync(1);
        await Expect(cards.First.Locator(".provider-card-name")).ToHaveTextAsync("Alpha");

        // By provider type
        await Page.Locator("#provider-filter-input").FillAsync("ollama");
        await Expect(cards).ToHaveCountAsync(1);
        await Expect(cards.First.Locator(".provider-card-name")).ToHaveTextAsync("Bravo");

        // By URL only: "192.168.1.11" appears only in Charlie's customBaseUrl,
        // not in its name or type — proves URL matching.
        await Page.Locator("#provider-filter-input").FillAsync("192.168.1.11");
        await Expect(cards).ToHaveCountAsync(1);
        await Expect(cards.First.Locator(".provider-card-name")).ToHaveTextAsync("Charlie");

        // No match -> empty list
        await Page.Locator("#provider-filter-input").FillAsync("zzz");
        await Expect(cards).ToHaveCountAsync(0);

        // Clear -> all back
        await Page.Locator("#provider-filter-input").FillAsync("");
        await Expect(cards).ToHaveCountAsync(3);
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_Sort_CyclesStates()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersWithThreeAsync();

        await OpenProvidersDialogAsync();

        var cards = Page.Locator("#providers-list-container .provider-card");
        await Expect(cards).ToHaveCountAsync(3);

        // Default (no sort): backend order Bravo, Charlie, Alpha
        await Expect(cards.Nth(0).Locator(".provider-card-name")).ToHaveTextAsync("Bravo");
        await Expect(cards.Nth(1).Locator(".provider-card-name")).ToHaveTextAsync("Charlie");
        await Expect(cards.Nth(2).Locator(".provider-card-name")).ToHaveTextAsync("Alpha");

        // Asc by name: Alpha, Bravo, Charlie
        await Page.Locator("#providers-sort-btn").ClickAsync();
        await Expect(cards.Nth(0).Locator(".provider-card-name")).ToHaveTextAsync("Alpha");
        await Expect(cards.Nth(1).Locator(".provider-card-name")).ToHaveTextAsync("Bravo");
        await Expect(cards.Nth(2).Locator(".provider-card-name")).ToHaveTextAsync("Charlie");

        // Desc by name: Charlie, Bravo, Alpha
        await Page.Locator("#providers-sort-btn").ClickAsync();
        await Expect(cards.Nth(0).Locator(".provider-card-name")).ToHaveTextAsync("Charlie");
        await Expect(cards.Nth(1).Locator(".provider-card-name")).ToHaveTextAsync("Bravo");
        await Expect(cards.Nth(2).Locator(".provider-card-name")).ToHaveTextAsync("Alpha");

        // Back to null -> backend order restored
        await Page.Locator("#providers-sort-btn").ClickAsync();
        await Expect(cards.Nth(0).Locator(".provider-card-name")).ToHaveTextAsync("Bravo");
        await Expect(cards.Nth(1).Locator(".provider-card-name")).ToHaveTextAsync("Charlie");
        await Expect(cards.Nth(2).Locator(".provider-card-name")).ToHaveTextAsync("Alpha");
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_Reopen_ResetsFilterAndSort()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersWithThreeAsync();

        await OpenProvidersDialogAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Page.Locator("#provider-filter-input").FillAsync("alpha");
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(1);

        // Switch sort to 'asc' (Alpha, Bravo, Charlie) — must be reset on reopen
        await Page.Locator("#providers-sort-btn").ClickAsync();
        await Expect(dialog.Locator("#providers-list-container .provider-card").Nth(0).Locator(".provider-card-name")).ToHaveTextAsync("Alpha");

        // Close via Cancel
        await dialog.Locator("#providers-modal-cancel").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        // Reopen — filter and sort must be reset: all providers shown in backend order
        await OpenProvidersDialogAsync();
        await Expect(Page.Locator("#provider-filter-input")).ToHaveValueAsync("");
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(3);

        // Sort reset to null (backend order): Bravo, Charlie, Alpha
        await Expect(dialog.Locator("#providers-list-container .provider-card").Nth(0).Locator(".provider-card-name")).ToHaveTextAsync("Bravo");
        await Expect(dialog.Locator("#providers-list-container .provider-card").Nth(1).Locator(".provider-card-name")).ToHaveTextAsync("Charlie");
        await Expect(dialog.Locator("#providers-list-container .provider-card").Nth(2).Locator(".provider-card-name")).ToHaveTextAsync("Alpha");
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_FormCancel_PreservesFilter()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersWithThreeAsync();

        await OpenProvidersDialogAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Page.Locator("#provider-filter-input").FillAsync("alpha");
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(1);

        // Open edit form for Alpha
        await dialog.Locator(".provider-card .provider-card-btn", new() { HasText = "Edit" }).First.ClickAsync();
        await Expect(dialog.Locator("#provider-form-view")).Not.ToHaveClassAsync("hidden");

        // Cancel the form -> back to list, filter preserved
        await dialog.Locator("#provider-form-cancel").ClickAsync();
        await Expect(dialog.Locator("#providers-list-view")).Not.ToHaveClassAsync("hidden");

        await Expect(Page.Locator("#provider-filter-input")).ToHaveValueAsync("alpha");
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(1);
        await Expect(dialog.Locator("#providers-list-container .provider-card .provider-card-name")).ToHaveTextAsync("Alpha");
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_ApplyMatching_PreservesFilter()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersWithThreeAsync();

        await OpenProvidersDialogAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Page.Locator("#provider-filter-input").FillAsync("alpha");
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(1);

        // Add a provider that still matches "alpha"
        await dialog.Locator("#provider-add-btn").ClickAsync();
        await dialog.Locator("[data-setting='name']").FillAsync("Alpha 2");
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("http://alpha2.local");
        await dialog.Locator("#provider-form-save").ClickAsync();

        // Filter preserved, both Alpha providers visible
        await Expect(Page.Locator("#provider-filter-input")).ToHaveValueAsync("alpha");
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(2);
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_ApplyNonMatching_ResetsFilter()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersWithThreeAsync();

        await OpenProvidersDialogAsync();

        var dialog = Page.Locator("#providers-dialog");
        await Page.Locator("#provider-filter-input").FillAsync("alpha");
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(1);

        // Add a provider that does NOT match "alpha" -> filter must be reset so it's visible
        await dialog.Locator("#provider-add-btn").ClickAsync();
        await dialog.Locator("[data-setting='name']").FillAsync("Zulu");
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("http://zulu.local");
        await dialog.Locator("#provider-form-save").ClickAsync();

        await Expect(Page.Locator("#provider-filter-input")).ToHaveValueAsync("");
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(4);
        await Expect(dialog.Locator("#providers-list-container .provider-card", new() { HasText = "Zulu" })).ToHaveCountAsync(1);
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_SaveError_KeepsDialogOpenAndShowsToast()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Make UpdateProvidersAsync fail
        await Page.EvaluateAsync(@"() => {
            window.__providersOverride.UpdateProvidersAsync = async (json) => { throw new Error('providers save boom'); };
        }");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        // Add a provider (local change must survive the failed save)
        await dialog.Locator("#provider-add-btn").ClickAsync();
        await dialog.Locator("[data-setting='name']").FillAsync("Persist Me");
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("http://persist.local");
        await dialog.Locator("#provider-form-save").ClickAsync();
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(1);

        // Save -> fails -> dialog stays open, toast shows the reason
        await dialog.Locator("#providers-modal-confirm").ClickAsync();

        await Expect(dialog).ToBeVisibleAsync();
        var toast = Page.Locator("#app-toast.show");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(toast).ToContainTextAsync("providers save boom");

        // Provider still in list for retry
        await Expect(dialog.Locator("#providers-list-container .provider-card")).ToHaveCountAsync(1);

        // Now succeed and save again -> dialog closes
        await Page.EvaluateAsync(@"() => {
            window.__providersOverride.UpdateProvidersAsync = async (json) => true;
        }");
        await dialog.Locator("#providers-modal-confirm").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_TestConnectionError_ShowsToast()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // Make TestConnectionAsync fail with a reason
        await Page.EvaluateAsync(@"() => {
            window.__settingsOverride.TestConnectionAsync = async (json) => JSON.stringify({
                success: false,
                error: { message: 'Connection refused by remote host' }
            });
        }");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        // Open form and fill required fields so the Test button works
        await dialog.Locator("#provider-add-btn").ClickAsync();
        await dialog.Locator("[data-setting='name']").FillAsync("Test Prov");
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("http://test.local");
        await dialog.Locator("[data-setting='customApiKey']").FillAsync("key");

        // Click Test -> error toast near the button
        await dialog.Locator(".test-connection-btn").ClickAsync();

        var toast = Page.Locator("#app-toast.show");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(toast).ToContainTextAsync("Connection refused by remote host");
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_TestConnectionError_WithV1Url_ShowsTip()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // TestConnection fails and echoes a probed URL that contains "/v1".
        await Page.EvaluateAsync(@"() => {
            window.__settingsOverride.TestConnectionAsync = async (json) => JSON.stringify({
                success: false,
                error: { message: '404 Not Found' },
                url: 'https://api.openai.com/v1'
            });
        }");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();
        await dialog.Locator("[data-setting='name']").FillAsync("Test Prov");
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("https://api.openai.com/v1");
        await dialog.Locator("[data-setting='customApiKey']").FillAsync("key");

        await dialog.Locator(".test-connection-btn").ClickAsync();

        var toast = Page.Locator("#app-toast.show");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(toast).ToContainTextAsync("404 Not Found");
        await Expect(toast).ToContainTextAsync("https://api.openai.com/v1");
        await Expect(toast).ToContainTextAsync("added automatically");
    }

    [Test]
    [Category("Providers")]
    public async Task ProvidersDialog_DeprecatedProviderType_HiddenOnAdd_VisibleOnEdit()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"() => {
            window.__providersOverride = {
                GetProvidersAsync: async () => JSON.stringify({
                    success: true,
                    data: {
                        providers: [
                            { id: 9, name: 'Legacy Github', providerType: 'githubmodelsazure', customBaseUrl: 'https://models.inference.ai.azure.com', customApiKey: '' }
                        ],
                        providerTypes: [
                            { key: 'openai', displayName: 'OpenAI compatible' },
                            { key: 'ollama', displayName: 'Ollama (local)' },
                            { key: 'githubmodelsazure', displayName: 'Deprecated!!! Github Models via Azure (cloud)' }
                        ]
                    }
                }),
                UpdateProvidersAsync: async (json) => true,
            };
        }");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");
        var typeSelect = dialog.Locator("[data-setting='providerType']");

        // Add form: deprecated type must be hidden
        await dialog.Locator("#provider-add-btn").ClickAsync();
        await Expect(dialog.Locator("#provider-form-view")).Not.ToHaveClassAsync("hidden");
        await Expect(typeSelect.Locator("option[value='githubmodelsazure']")).ToHaveCountAsync(0);
        await Expect(typeSelect.Locator("option[value='openai']")).ToHaveCountAsync(1);

        // Cancel add form
        await dialog.Locator("#provider-form-cancel").ClickAsync();
        await Expect(dialog.Locator("#providers-list-view")).Not.ToHaveClassAsync("hidden");

        // Edit form: existing deprecated provider keeps its type selectable
        await dialog.Locator(".provider-card .provider-card-btn", new() { HasText = "Edit" }).First.ClickAsync();
        await Expect(dialog.Locator("#provider-form-view")).Not.ToHaveClassAsync("hidden");
        await Expect(typeSelect.Locator("option[value='githubmodelsazure']")).ToHaveCountAsync(1);
        await Expect(typeSelect).ToHaveValueAsync("githubmodelsazure");
    }

    /// <summary>
    /// Overrides the providers bridge mock with the built-in profiles and the full provider type list used by base URL suggestions.
    /// </summary>
    private async Task OverrideProvidersForBaseUrlAsync()
    {
        await Page.EvaluateAsync(@"() => {
            window.__providersOverride = {
                GetProvidersAsync: async () => JSON.stringify({
                    success: true,
                    data: {
                        defaultProviders: [
                            { id: 0, name: 'LM Studio', providerType: 'lmstudio', customBaseUrl: 'http://localhost:1234', customApiKey: '' },
                            { id: 1, name: 'Ollama', providerType: 'ollama', customBaseUrl: 'http://localhost:11434', customApiKey: '' },
                            { id: 2, name: 'Jan', providerType: 'jan', customBaseUrl: 'http://localhost:1337', customApiKey: '' },
                            { id: 4, name: 'Llama.cpp', providerType: 'llamacpp', customBaseUrl: 'http://localhost:9931', customApiKey: '' },
                            { id: 5, name: 'Unsloth', providerType: 'unsloth', customBaseUrl: 'http://localhost:8888/', customApiKey: '' },
                            { id: 3, name: 'OpenAI', providerType: 'openai', customBaseUrl: '', customApiKey: '' }
                        ],
                        providers: [
                            { id: 10, name: 'Existing OpenAI', providerType: 'openai', customBaseUrl: 'https://api.openai.com', customApiKey: '' }
                        ],
                        providerTypes: [
                            { key: 'lmstudio', displayName: 'LM Studio' },
                            { key: 'ollama', displayName: 'Ollama' },
                            { key: 'jan', displayName: 'Jan' },
                            { key: 'llamacpp', displayName: 'Llama.cpp' },
                            { key: 'unsloth', displayName: 'Unsloth' },
                            { key: 'openai', displayName: 'OpenAI compatible' },
                            { key: 'deepseek', displayName: 'DeepSeek' },
                            { key: 'gemini', displayName: 'Gemini' },
                            { key: 'togetherai', displayName: 'Together AI' }
                        ]
                    }
                }),
                UpdateProvidersAsync: async (json) => true,
            };
        }");
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_OpenAiType_HasBaseUrlSuggestions()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersForBaseUrlAsync();

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();
        await Expect(dialog.Locator("[data-setting='providerType']")).ToHaveValueAsync("openai");

        await Expect(dialog.Locator("#provider-base-url-suggestions option[value='https://openrouter.ai/api/']"))
            .ToHaveCountAsync(1);
        await Expect(dialog.Locator("#provider-base-url-suggestions option[value='https://api.groq.com/openai/']"))
            .ToHaveCountAsync(1);
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_SelectDeepSeekType_FillsBaseUrl()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersForBaseUrlAsync();

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();

        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");

        await typeSelect.SelectOptionAsync("deepseek");

        await Expect(urlInput).ToHaveValueAsync("https://api.deepseek.com");
        await Expect(dialog.Locator("#provider-base-url-suggestions option")).ToHaveCountAsync(0);
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_SelectLocalType_FillsLocalUrl()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersForBaseUrlAsync();

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();

        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");

        await typeSelect.SelectOptionAsync("lmstudio");

        await Expect(urlInput).ToHaveValueAsync("http://localhost:1234");
        await Expect(dialog.Locator("#provider-base-url-suggestions option")).ToHaveCountAsync(0);
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_TypedUrl_NotOverwrittenOnTypeChange()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersForBaseUrlAsync();

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();

        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");

        const string customUrl = "http://192.168.1.10:1234";
        await urlInput.FillAsync(customUrl);
        await typeSelect.SelectOptionAsync("lmstudio");

        await Expect(urlInput).ToHaveValueAsync(customUrl);
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_TypedUrl_ReplacedByFixedTypeUrl()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersForBaseUrlAsync();

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();

        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");

        await urlInput.FillAsync("https://my-gateway.example.com/api/");
        await typeSelect.SelectOptionAsync("deepseek");

        await Expect(urlInput).ToHaveValueAsync("https://api.deepseek.com");
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_BaseUrlSuggestions_SortedByName()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersForBaseUrlAsync();

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();
        await Expect(dialog.Locator("#provider-base-url-suggestions option[value='https://openrouter.ai/api/']"))
            .ToHaveCountAsync(1);

        var values = await Page.EvaluateAsync<string[]>(
            "() => Array.from(document.querySelectorAll('#provider-base-url-suggestions option')).map(o => o.value)");

        // Name order puts DigitalOcean before Mistral, URL order would put Mistral first.
        Assert.That(Array.IndexOf(values, "https://inference.do-ai.run/"),
            Is.LessThan(Array.IndexOf(values, "https://api.mistral.ai/")));
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_SwitchFromDeepSeekToOpenAi_ClearsUrl()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersForBaseUrlAsync();

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();

        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");

        await typeSelect.SelectOptionAsync("deepseek");
        await Expect(urlInput).ToHaveValueAsync("https://api.deepseek.com");

        await typeSelect.SelectOptionAsync("openai");
        await Expect(urlInput).ToHaveValueAsync("");

        await Expect(dialog.Locator("#provider-base-url-suggestions option[value='https://openrouter.ai/api/']"))
            .ToHaveCountAsync(1);
    }

    [Test]
    [Category("Providers")]
    public async Task AddProfile_SuggestionsResourceUnavailable_KeepsDialogUsable()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await OverrideProvidersForBaseUrlAsync();

        await Page.RouteAsync("https://app.local/json/provider-base-urls.json", route => route.AbortAsync());

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();
        await Expect(dialog.Locator("#provider-base-url-suggestions option")).ToHaveCountAsync(0);

        var typeSelect = dialog.Locator("[data-setting='providerType']");
        var urlInput = dialog.Locator("[data-setting='customBaseUrl']");

        // Built-in profile URLs do not depend on the JSON resource and must still be filled in.
        await typeSelect.SelectOptionAsync("lmstudio");
        await Expect(urlInput).ToHaveValueAsync("http://localhost:1234");
    }

    [Test]
    [Category("Providers")]
    public async Task AdjustActiveProvider_OwnProfile_OpensFormWithItsValues()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await OverrideProvidersForAdjustAsync(new object[]
        {
            new { id = 10, name = "My Work Ollama", providerType = "ollama", customBaseUrl = "http://work.local", customApiKey = "work-key" }
        });
        await SeedActiveProviderSettingsAsync("ollama", 10, "http://work.local", "work-key");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-adjust-current-btn").ClickAsync();

        // The active provider is a saved profile: it is opened for editing instead of creating a new one.
        await Expect(dialog.Locator("#provider-form-view")).Not.ToHaveClassAsync("hidden");
        await Expect(dialog.Locator("[data-setting='name']")).ToHaveValueAsync("My Work Ollama");
        await Expect(dialog.Locator("[data-setting='providerType']")).ToHaveValueAsync("ollama");
        await Expect(dialog.Locator("[data-setting='customBaseUrl']")).ToHaveValueAsync("http://work.local");
        await Expect(dialog.Locator("[data-setting='customApiKey']")).ToHaveValueAsync("work-key");
    }

    [Test]
    [Category("Providers")]
    public async Task AdjustActiveProvider_BuiltInLocalProvider_CreatesProfileFromSettings()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await OverrideProvidersForAdjustAsync(Array.Empty<object>());
        await SeedActiveProviderSettingsAsync("lmstudio", 0, "http://localhost:1234", "local-key");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-adjust-current-btn").ClickAsync();

        // A built-in provider has no profile: a new one is offered with the values from Settings.
        await Expect(dialog.Locator("#provider-form-view")).Not.ToHaveClassAsync("hidden");
        await Expect(dialog.Locator("[data-setting='name']")).ToHaveValueAsync("LM Studio (local)");
        await Expect(dialog.Locator("[data-setting='providerType']")).ToHaveValueAsync("lmstudio");
        await Expect(dialog.Locator("[data-setting='customBaseUrl']")).ToHaveValueAsync("http://localhost:1234");
        await Expect(dialog.Locator("[data-setting='customApiKey']")).ToHaveValueAsync("local-key");
        await Expect(dialog.Locator("[data-setting='headers']")).ToHaveValueAsync("");

        // Apply adds the profile to the list; the dialog itself stays open until Save.
        await dialog.Locator("#provider-form-save").ClickAsync();

        var cards = dialog.Locator("#providers-list-container .provider-card");
        await Expect(cards).ToHaveCountAsync(1);
        await Expect(cards.First.Locator(".provider-card-name")).ToHaveTextAsync("LM Studio (local)");
        await Expect(cards.First.Locator(".provider-card-meta")).ToHaveTextAsync("http://localhost:1234");
    }

    [Test]
    [Category("Providers")]
    public async Task AdjustActiveProvider_RemoteProvider_SuggestsCloudProfileName()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await OverrideProvidersForAdjustAsync(Array.Empty<object>());
        await SeedActiveProviderSettingsAsync("openai", 3, "https://api.openai.com/v1", "sk-cloud");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-adjust-current-btn").ClickAsync();

        await Expect(dialog.Locator("[data-setting='name']")).ToHaveValueAsync("OpenAI compatible (cloud)");
        await Expect(dialog.Locator("[data-setting='providerType']")).ToHaveValueAsync("openai");
        await Expect(dialog.Locator("[data-setting='customBaseUrl']")).ToHaveValueAsync("https://api.openai.com/v1");
    }

    [Test]
    [Category("Providers")]
    public async Task AdjustActiveProvider_NoActiveProvider_ShowsToast()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await OverrideProvidersForAdjustAsync(Array.Empty<object>());
        await OpenProvidersDialogAsync();

        var dialog = Page.Locator("#providers-dialog");
        await dialog.Locator("#provider-adjust-current-btn").ClickAsync();

        var toast = Page.Locator("#app-toast.show");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(toast).ToContainTextAsync("No active provider selected");
        await Expect(dialog.Locator("#provider-form-view")).ToHaveClassAsync("hidden");
    }

    [Test]
    [Category("Providers")]
    [TestCase("http://192.168.1.10:1234", "OpenAI compatible (local)")]
    [TestCase("http://my-pc:8080", "OpenAI compatible (local)")]
    [TestCase("https://ollama.com", "OpenAI compatible (cloud)")]
    [TestCase("api.openai.com/v1", "OpenAI compatible")]
    public async Task AdjustActiveProvider_SuggestsProfileNameFromBaseUrlHost(string baseUrl, string expectedName)
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await OverrideProvidersForAdjustAsync(Array.Empty<object>());
        await SeedActiveProviderSettingsAsync("openai", 3, baseUrl, "sk-cloud");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-adjust-current-btn").ClickAsync();

        // The suggested suffix follows the host; an unparsable URL leaves the name without a suffix.
        await Expect(dialog.Locator("[data-setting='name']")).ToHaveValueAsync(expectedName);
    }

    [Test]
    [Category("Providers")]
    public async Task AdjustActiveProvider_LegacySettingsWithoutProviderId_OpensMatchingProfile()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await OverrideProvidersForAdjustAsync(new object[]
        {
            new { id = 10, name = "My Work Ollama", providerType = "ollama", customBaseUrl = "http://work.local", customApiKey = "work-key" }
        });
        // Old settings carry no ProviderId, so the profile is found by type, base URL and API key.
        await SeedActiveProviderSettingsAsync("ollama", null, "http://work.local", "work-key");

        await OpenProvidersDialogAsync();
        var dialog = Page.Locator("#providers-dialog");

        await dialog.Locator("#provider-adjust-current-btn").ClickAsync();

        await Expect(dialog.Locator("[data-setting='name']")).ToHaveValueAsync("My Work Ollama");
        await Expect(dialog.Locator("[data-setting='customBaseUrl']")).ToHaveValueAsync("http://work.local");
    }

    /// <summary>
    /// Overrides the providers bridge mock with the built-in profiles and the provider type names the adjust active provider tests rely on.
    /// </summary>
    private async Task OverrideProvidersForAdjustAsync(object[] providers)
    {
        await Page.EvaluateAsync(@"async (providers) => {
            window.__providersOverride = {
                GetProvidersAsync: async () => JSON.stringify({
                    success: true,
                    data: {
                        defaultProviders: [
                            { id: 0, name: 'LM Studio', providerType: 'lmstudio', customBaseUrl: 'http://localhost:1234', customApiKey: '' },
                            { id: 3, name: 'OpenAI', providerType: 'openai', customBaseUrl: '', customApiKey: '' }
                        ],
                        providers,
                        providerTypes: [
                            { key: 'lmstudio', displayName: 'LM Studio (local)' },
                            { key: 'ollama', displayName: 'Ollama (local)' },
                            { key: 'openai', displayName: 'OpenAI compatible' }
                        ]
                    }
                }),
                UpdateProvidersAsync: async (json) => true,
            };
        }", providers);
    }

    /// <summary>
    /// Puts the given provider into the settings store by re-running the app init against overridden settings, because the dialog reads the active provider from that store.
    /// </summary>
    private async Task SeedActiveProviderSettingsAsync(string provider, int? providerId, string baseUrl, string apiKey)
    {
        await Page.EvaluateAsync(@"async (settings) => {
            window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({
                AutoLoadOnStartup: false,
                Provider: settings.provider,
                ProviderId: settings.providerId,
                LmStudioBaseUrl: settings.baseUrl,
                ApiKey: settings.apiKey
            });
            await window.lmInit();
        }", new { provider, providerId, baseUrl, apiKey });
    }
}



