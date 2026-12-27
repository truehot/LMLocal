namespace LMLocal.Tests.E2E.AppTests;

[TestFixture]
public class ScriptsSettingsTests : AppTestBase
{
    private const string ReadySandbox = "{ State: 'Ready', Text: 'Isolation works.', IsRunning: false }";
    private static readonly string[] ApprovalModes = ["ask", "session", "allow"];
    private static readonly string[] CardNames = ["find-dead-code.cs", "SearchBench.cs"];
    private static readonly string[] CardFolders = ["./", "Bench/"];
    private static readonly string[] CardSummaries = ["heuristic dead-code finder", "No description"];
    private const string FailedSandbox = "{ State: 'Failed', Text: 'AppContainer is not available (0x80070005).', IsRunning: false }";

    [Test]
    [Category("ScriptsSettings")]
    public async Task Open_FromTheMenu_ShowsTheDialog()
    {
        await StartAsync(Config(enabled: false));

        var dialog = await OpenDialogAsync();

        await Expect(dialog.Locator(".modal-header")).ToHaveTextAsync("C# Scripts");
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

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.ApprovalMode ?? null"), Is.EqualTo("allow"));
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.ScriptFolder ?? null"), Is.EqualTo("Tools/Scripts"));
            Assert.That(await Page.EvaluateAsync<bool>("() => window.__scriptsSaved?.EnableScripts === true"), Is.True);
        }
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ModelFields_AreShownSavedAndShownAgain()
    {
        await StartAsync(Config(
            modelCalls: true,
            model: "{ ProviderType: 'lmstudio', BaseUrl: 'http://localhost:1234', ApiKey: 'sk-script', Headers: { 'X-Title': 'scripts' }, ModelId: 'gemma4' }",
            toolAccess: "read",
            maxCalls: 25));

        var dialog = await OpenDialogAsync();

        await Expect(dialog.Locator("#scripts-dialog-model-container")).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(dialog.Locator("#scripts-dialog-model-provider-type")).ToHaveValueAsync("lmstudio");
        await Expect(dialog.Locator("#scripts-dialog-model-base-url")).ToHaveValueAsync("http://localhost:1234");
        await Expect(dialog.Locator("#scripts-dialog-model-api-key")).ToHaveValueAsync("sk-script");
        await Expect(dialog.Locator("#scripts-dialog-model-headers")).ToHaveValueAsync("X-Title: scripts");
        await Expect(dialog.Locator("#scripts-dialog-model-id")).ToHaveValueAsync("gemma4");
        await Expect(dialog.Locator("#scripts-dialog-model-tool-access")).ToHaveValueAsync("read");
        await Expect(dialog.Locator("#scripts-dialog-model-max-calls")).ToHaveValueAsync("25");

        await dialog.Locator("#scripts-dialog-model-id").FillAsync("gemma5");
        await dialog.Locator("#scripts-dialog-model-tool-access").SelectOptionAsync("none");
        await dialog.Locator("#scripts-dialog-confirm").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<bool>("() => window.__scriptsSaved?.EnableModelCalls === true"), Is.True);
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.Model?.ModelId ?? null"), Is.EqualTo("gemma5"));
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.Model?.ProviderType ?? null"), Is.EqualTo("lmstudio"));
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.Model?.Headers?.['X-Title'] ?? null"), Is.EqualTo("scripts"));
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.ModelToolAccess ?? null"), Is.EqualTo("none"));
            Assert.That(await Page.EvaluateAsync<int>("() => window.__scriptsSaved?.MaxModelCalls ?? 0"), Is.EqualTo(25));
        }
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ModelFields_AreHiddenWhileModelCallsAreOff()
    {
        await StartAsync(Config(modelCalls: false));

        var dialog = await OpenDialogAsync();

        await Expect(dialog.Locator("#scripts-dialog-model-container")).ToBeHiddenAsync();

        await dialog.Locator("label.checkbox-container:has(#scripts-dialog-model-calls-checkbox)").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-model-container")).ToBeVisibleAsync(new() { Timeout = 2000 });
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task FillFromProfile_PutsTheProfileIntoTheFields_AndTheEditIsSaved()
    {
        await StartAsync(Config(
            modelCalls: true,
            model: "{ ProviderType: '', BaseUrl: '', ApiKey: '', Headers: null, ModelId: '' }"));

        await Page.EvaluateAsync(@"() => {
            window.__providersOverride = {
                GetProvidersAsync: async () => JSON.stringify({
                    defaultProviders: [ { id: 7, providerType: 'lmstudio', providerName: 'Local', customBaseUrl: 'http://localhost:1234', customApiKey: 'sk-profile', headers: { 'X-Title': 'profile' } } ],
                    providers: [],
                    providerTypes: [ { key: 'lmstudio', displayName: 'LM Studio' } ]
                }),
                UpdateProvidersAsync: async () => true
            };
        }");

        var dialog = await OpenDialogAsync();

        await Expect(dialog.Locator("#scripts-dialog-model-container")).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(dialog.Locator("#scripts-dialog-model-fill-btn")).ToBeEnabledAsync(new() { Timeout = 2000 });

        await dialog.Locator("#scripts-dialog-model-fill-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-model-provider-type")).ToHaveValueAsync("lmstudio");
        await Expect(dialog.Locator("#scripts-dialog-model-base-url")).ToHaveValueAsync("http://localhost:1234");
        await Expect(dialog.Locator("#scripts-dialog-model-api-key")).ToHaveValueAsync("sk-profile");
        await Expect(dialog.Locator("#scripts-dialog-model-headers")).ToHaveValueAsync("X-Title: profile");

        await dialog.Locator("#scripts-dialog-model-base-url").FillAsync("http://localhost:5678");
        await dialog.Locator("#scripts-dialog-model-id").FillAsync("gemma4");
        await dialog.Locator("#scripts-dialog-confirm").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.Model?.BaseUrl ?? null"), Is.EqualTo("http://localhost:5678"));
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.Model?.ApiKey ?? null"), Is.EqualTo("sk-profile"));
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsSaved?.Model?.ModelId ?? null"), Is.EqualTo("gemma4"));
        }
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task FillFromProfile_ProfilesWithTheSameId_TakesTheChosenOne()
    {
        await StartAsync(Config(modelCalls: true));

        await Page.EvaluateAsync(@"() => {
            window.__providersOverride = {
                GetProvidersAsync: async () => JSON.stringify({
                    defaultProviders: [ { id: 1, providerType: 'lmstudio', providerName: 'Built-in', customBaseUrl: 'http://localhost:1234', customApiKey: 'sk-built-in' } ],
                    providers: [ { id: 1, providerType: 'ollama', providerName: 'Own', customBaseUrl: 'http://localhost:11434', customApiKey: 'sk-own' } ],
                    providerTypes: []
                }),
                UpdateProvidersAsync: async () => true
            };
        }");

        var dialog = await OpenDialogAsync();
        await Expect(dialog.Locator("#scripts-dialog-model-fill-btn")).ToBeEnabledAsync(new() { Timeout = 2000 });

        await dialog.Locator("#scripts-dialog-model-profile").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await dialog.Locator("#scripts-dialog-model-fill-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-model-provider-type")).ToHaveValueAsync("ollama");
        await Expect(dialog.Locator("#scripts-dialog-model-base-url")).ToHaveValueAsync("http://localhost:11434");
        await Expect(dialog.Locator("#scripts-dialog-model-api-key")).ToHaveValueAsync("sk-own");
    }

    [TestCase("", "first-model", "first-model")]
    [TestCase("second-model", "second-model", "second-model")]
    [TestCase("own-model", "own-model", "")]
    [Category("ScriptsSettings")]
    public async Task LoadModels_FieldAndListShowTheSameModel(string stored, string expectedField, string expectedList)
    {
        await StartAsync(Config(
            modelCalls: true,
            model: $"{{ ProviderType: 'lmstudio', BaseUrl: 'http://localhost:1234', ApiKey: '', Headers: null, ModelId: '{stored}' }}"));
        await Page.EvaluateAsync(@"() => {
            window.__scriptsOverride.ListModelsAsync = async () => JSON.stringify({ models: [ { id: 'first-model' }, { id: 'second-model' } ] });
        }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-model-load-btn").ClickAsync();
        var list = dialog.Locator("#scripts-dialog-model-select");
        await Expect(list).ToBeVisibleAsync(new() { Timeout = 2000 });

        await Expect(dialog.Locator("#scripts-dialog-model-id")).ToHaveValueAsync(expectedField);
        await Expect(list).ToHaveValueAsync(expectedList);

        await list.SelectOptionAsync("first-model");
        await Expect(dialog.Locator("#scripts-dialog-model-id")).ToHaveValueAsync("first-model");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task LoadModels_AnswerAfterTheDialogWasClosed_IsDroppedAndTheButtonWorksAgain()
    {
        await StartAsync(Config(
            modelCalls: true,
            model: "{ ProviderType: 'lmstudio', BaseUrl: 'http://localhost:1234', ApiKey: '', Headers: null, ModelId: 'gemma4' }"));
        await Page.EvaluateAsync(@"() => {
            window.__scriptsOverride.ListModelsAsync = () => new Promise(resolve => {
                window.__answerModels = () => resolve(JSON.stringify({ models: [ { id: 'late-model', name: 'late-model' } ] }));
            });
        }");

        var dialog = await OpenDialogAsync();
        var button = dialog.Locator("#scripts-dialog-model-load-btn");
        await button.ClickAsync();
        await Expect(button).ToBeDisabledAsync(new() { Timeout = 2000 });
        await dialog.Locator("#scripts-dialog-cancel").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        dialog = await OpenDialogAsync();
        await Expect(button).ToBeEnabledAsync(new() { Timeout = 2000 });
        await Expect(button).ToHaveTextAsync("Load models");

        await Page.EvaluateAsync("async () => { window.__answerModels(); await new Promise(resolve => setTimeout(resolve, 50)); }");
        await Expect(dialog.Locator("#scripts-dialog-model-select")).ToBeHiddenAsync();
        await Expect(dialog.Locator("#scripts-dialog-model-select option")).ToHaveCountAsync(0);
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

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_WithOffFolder_HidesTheButton()
    {
        await StartAsync(Config(enabled: false, folder: ""));

        var dialog = await OpenDialogAsync();
        var button = dialog.Locator("#scripts-dialog-scripts-btn");

        await Expect(button).ToBeHiddenAsync();
        await Expect(dialog.Locator("#scripts-dialog-folder-hint")).ToHaveCountAsync(0);

        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync(".lmlocal/scripts");

        await Expect(button).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(button).ToBeEnabledAsync();
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_OpensTheListScreenWithCardsWhileScriptsAreOff()
    {
        await StartAsync(
            Config(enabled: false, folder: "Script"),
            listResult: "{ State: 'ok', Folder: 'C:/Solution/Script', Scripts: [ { Name: 'count.cs', Summary: 'Counts errors.' }, { Name: 'sub/plain.cs' } ] }");

        var dialog = await OpenDialogAsync();
        var button = dialog.Locator("#scripts-dialog-scripts-btn");
        await Expect(button).ToBeVisibleAsync();
        await button.ClickAsync();

        await Expect(dialog.Locator("#scripts-list-view")).ToBeVisibleAsync(new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-settings-view")).ToBeHiddenAsync();
        await Expect(dialog.Locator("#scripts-dialog-scripts-note")).ToContainTextAsync("C:/Solution/Script");
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(2);
        await Expect(dialog.Locator(".script-card-summary")).ToHaveCountAsync(2);
        await Expect(dialog.Locator(".script-card-summary.is-empty")).ToHaveCountAsync(1);
        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("count.cs");
        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("Counts errors.");
        await Expect(dialog.Locator("#scripts-dialog-count")).ToHaveTextAsync("2 scripts");
        await Expect(dialog.Locator("#scripts-list-back-btn")).ToBeVisibleAsync();
        await Expect(dialog.Locator("#scripts-dialog-confirm")).ToBeHiddenAsync();
        await Expect(dialog.Locator("#scripts-dialog-config-container")).ToBeHiddenAsync();
        Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsListFolders[0]"), Is.EqualTo("Script"));
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_Cards_ShowFileNameSubfolderAndSummary()
    {
        await StartAsync(
            Config(folder: "Script"),
            listResult: "{ State: 'ok', Folder: 'C:/Solution/Script', Scripts: [ { Name: 'find-dead-code.cs', Summary: 'heuristic dead-code finder' }, { Name: 'Bench/SearchBench.cs' } ] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(2, new() { Timeout = 3000 });

        var names = await dialog.Locator(".script-card-name").EvaluateAllAsync<string[]>("els => els.map(el => el.textContent)");
        Assert.That(names, Is.EqualTo(CardNames));

        var folders = await dialog.Locator(".script-card-folder").EvaluateAllAsync<string[]>("els => els.map(el => el.textContent)");
        Assert.That(folders, Is.EqualTo(CardFolders));

        var summaries = await dialog.Locator(".script-card-summary").EvaluateAllAsync<string[]>("els => els.map(el => el.textContent)");
        Assert.That(summaries, Is.EqualTo(CardSummaries));
        await Expect(dialog.Locator(".script-card-summary.is-empty")).ToHaveTextAsync("No description");

        var heights = await dialog.Locator(".script-card").EvaluateAllAsync<double[]>("els => els.map(el => Math.round(el.getBoundingClientRect().height))");
        Assert.That(heights[0], Is.EqualTo(heights[1]));
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_Back_KeepsTheUnsavedFormChanges()
    {
        await StartAsync(
            Config(folder: "Script", approvalMode: "ask"),
            listResult: "{ State: 'ok', Folder: 'C:\\\\Solution\\\\Script', Scripts: [ { Name: 'count.cs' } ] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-approval-mode").SelectOptionAsync("allow");
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeVisibleAsync(new() { Timeout = 3000 });

        await dialog.Locator("#scripts-list-back-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-settings-view")).ToBeVisibleAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeHiddenAsync();
        await Expect(dialog.Locator("#scripts-dialog-confirm")).ToBeVisibleAsync();
        await Expect(dialog.Locator("#scripts-dialog-approval-mode")).ToHaveValueAsync("allow");
        await Expect(dialog.Locator("#scripts-dialog-scripts-btn")).ToBeFocusedAsync();
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_EscapeOnTheListScreen_GoesBackAndKeepsTheForm()
    {
        await StartAsync(
            Config(folder: "Script", approvalMode: "ask"),
            listResult: "{ State: 'ok', Folder: 'C:\\\\Solution\\\\Script', Scripts: [ { Name: 'count.cs' } ] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-approval-mode").SelectOptionAsync("allow");
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-dialog-filter")).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Escape");

        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator("#scripts-settings-view")).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(dialog.Locator("#scripts-list-view")).ToBeHiddenAsync();
        await Expect(dialog.Locator("#scripts-dialog-approval-mode")).ToHaveValueAsync("allow");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_Filter_NarrowsTheCardsAndSaysWhenNothingMatches()
    {
        await StartAsync(
            Config(folder: "Script"),
            listResult: "{ State: 'ok', Folder: 'C:/Scripts', Scripts: [ { Name: 'count.cs', Summary: 'Counts errors.' }, { Name: 'plain.cs' }, { Name: 'sub/group.cs', Summary: 'Groups values.' } ] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(3, new() { Timeout = 3000 });

        var filter = dialog.Locator("#scripts-dialog-filter");
        await filter.FillAsync("group");

        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(1);
        await Expect(dialog.Locator(".script-card-name")).ToHaveTextAsync("group.cs");
        await Expect(dialog.Locator(".script-card-folder")).ToHaveTextAsync("sub/");
        await Expect(dialog.Locator("#scripts-dialog-count")).ToHaveTextAsync("1 of 3");

        await filter.FillAsync("sub");
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(1);
        await Expect(dialog.Locator(".script-card-name")).ToHaveTextAsync("group.cs");

        await filter.FillAsync("counts");
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(1);
        await Expect(dialog.Locator(".script-card-name")).ToHaveTextAsync("count.cs");

        await filter.FillAsync("nothing-like-this");

        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(0);
        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("No scripts match the filter");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_Refresh_ReadsTheChosenFolderAgain()
    {
        await StartAsync(
            Config(folder: "Script"),
            listResult: "{ State: 'ok', Folder: 'C:/Scripts', Scripts: [ { Name: 'first.cs' } ] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(1, new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "() => { window.__scriptsListCalls = 0; window.__refreshFolders = []; window.__scriptsOverride.ListScriptsAsync = async (folder) => { window.__scriptsListCalls++; window.__refreshFolders.push(folder); " +
            "return JSON.stringify({ State: 'ok', Folder: 'C:/Scripts', Scripts: [ { Name: 'second.cs' } ] }); }; }");
        await dialog.Locator("#scripts-dialog-refresh-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("second.cs", new() { Timeout = 3000 });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<int>("() => window.__scriptsListCalls"), Is.EqualTo(1));
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__refreshFolders[0]"), Is.EqualTo("Script"));
        }
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_EmptyFolder_SaysThereAreNoScripts()
    {
        await StartAsync(
            Config(folder: "Script"),
            listResult: "{ State: 'empty', Folder: 'C:\\\\Scripts', Scripts: [] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("No saved scripts", new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-dialog-scripts-note")).ToContainTextAsync("C:\\Scripts");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_MissingFolder_NamesIt()
    {
        await StartAsync(
            Config(folder: "C:\\\\Scripts"),
            listResult: "{ State: 'missing', Folder: 'C:\\\\Scripts', Scripts: [] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("Folder does not exist yet: C:\\Scripts. It will be created when you save.", new() { Timeout = 3000 });
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_Error_IsShownOnTheListScreen()
    {
        await StartAsync(
            Config(folder: "Script"),
            listResult: "{ State: 'error', Error: 'The saved scripts folder is outside the workspace root.' }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("outside the workspace root", new() { Timeout = 3000 });
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_RelativeFolderWithoutSolution_AsksToOpenTheSolution()
    {
        await StartAsync(
            Config(folder: "Script"),
            listResult: "{ State: 'solution-required', Scripts: [] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("Open the solution", new() { Timeout = 3000 });
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_CutListing_IsMarkedIncomplete()
    {
        await StartAsync(
            Config(folder: "Script"),
            listResult: "{ State: 'ok', Folder: 'C:\\\\Scripts', Truncated: true, Scripts: [ { Name: 'count.cs' } ] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-scripts-note")).ToContainTextAsync("the list is incomplete", new() { Timeout = 3000 });
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(1);
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_EmptyButCutListing_IsMarkedIncomplete()
    {
        await StartAsync(
            Config(folder: "C:\\\\"),
            listResult: "{ State: 'empty', Folder: 'C:\\\\', Truncated: true, Scripts: [] }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();

        await Expect(dialog.Locator("#scripts-dialog-scripts-note")).ToContainTextAsync("the list is incomplete", new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("No saved scripts");
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_ChangingTheFolderInTheForm_ListsItWithoutSave()
    {
        await StartAsync(
            Config(folder: "Script"),
            listResult: "{ State: 'ok', Folder: 'C:/Solution/.claude/scripts', Scripts: [ { Name: 'count.cs' } ] }");

        var dialog = await OpenDialogAsync();
        var button = dialog.Locator("#scripts-dialog-scripts-btn");
        await button.ClickAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeVisibleAsync(new() { Timeout = 3000 });
        await dialog.Locator("#scripts-list-back-btn").ClickAsync();

        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync(".claude/scripts");

        await Expect(button).ToBeEnabledAsync(new() { Timeout = 2000 });
        await button.ClickAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeVisibleAsync(new() { Timeout = 3000 });
        Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsListFolders[1]"), Is.EqualTo(".claude/scripts"));
    }

    [TestCase("auto")]
    [TestCase(".agents/scripts")]
    [TestCase(".lmlocal/scripts")]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_ChoosingAPreset_EnablesTheButtonWithoutSave(string preset)
    {
        await StartAsync(
            Config(folder: ""),
            listResult: "{ State: 'ok', Folder: 'C:/Solution/scripts', Scripts: [ { Name: 'count.cs' } ] }");

        var dialog = await OpenDialogAsync();
        var button = dialog.Locator("#scripts-dialog-scripts-btn");
        await Expect(button).ToBeHiddenAsync();

        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync(preset);

        await Expect(button).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(button).ToBeEnabledAsync();
        await button.ClickAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeVisibleAsync(new() { Timeout = 3000 });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsListFolders[0]"), Is.EqualTo(preset));
            Assert.That(await Page.EvaluateAsync<bool>("() => window.__scriptsSaved === null"), Is.True, "viewing a folder must not save the dialog");
        }
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_CustomFolder_IsBlockedUntilItHasAPath()
    {
        await StartAsync(
            Config(folder: ""),
            listResult: "{ State: 'ok', Folder: 'C:/Tools/Scripts', Scripts: [ { Name: 'count.cs' } ] }");

        var dialog = await OpenDialogAsync();
        var button = dialog.Locator("#scripts-dialog-scripts-btn");
        var input = dialog.Locator("#scripts-dialog-folder");

        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync("custom");
        await Expect(button).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(button).ToBeDisabledAsync();

        await input.FillAsync("Tools/Scripts");
        await Expect(button).ToBeEnabledAsync(new() { Timeout = 2000 });

        await input.FillAsync("   ");
        await Expect(button).ToBeDisabledAsync(new() { Timeout = 2000 });

        await input.FillAsync("Tools/Scripts");
        await button.ClickAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeVisibleAsync(new() { Timeout = 3000 });
        Assert.That(await Page.EvaluateAsync<string?>("() => window.__scriptsListFolders[0]"), Is.EqualTo("Tools/Scripts"));
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_SwitchingTheFormToOff_HidesTheButton()
    {
        await StartAsync(Config(folder: "Script"));

        var dialog = await OpenDialogAsync();
        var button = dialog.Locator("#scripts-dialog-scripts-btn");
        await Expect(button).ToBeVisibleAsync();

        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync("");

        await Expect(button).ToBeHiddenAsync(new() { Timeout = 2000 });
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_BackWhileLoading_IgnoresTheLateAnswer()
    {
        await StartAsync(Config(folder: "Script"));

        await Page.EvaluateAsync(@"() => {
            window.__scriptsListRelease = null;
            window.__scriptsOverride.ListScriptsAsync = () => new Promise(resolve => {
                window.__scriptsListRelease = () => resolve(JSON.stringify({ State: 'ok', Folder: 'C:/Scripts', Scripts: [ { Name: 'late.cs' } ] }));
            });
        }");

        var dialog = await OpenDialogAsync();
        await dialog.Locator("#scripts-dialog-scripts-btn").ClickAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeVisibleAsync(new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-dialog-refresh-btn")).ToBeDisabledAsync();

        await dialog.Locator("#scripts-list-back-btn").ClickAsync();
        await Expect(dialog.Locator("#scripts-settings-view")).ToBeVisibleAsync();

        await Page.EvaluateAsync("() => window.__scriptsListRelease()");
        await Page.EvaluateAsync("() => new Promise(resolve => setTimeout(resolve, 100))");

        await Expect(dialog.Locator("#scripts-settings-view")).ToBeVisibleAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeHiddenAsync();
        await Expect(dialog.Locator(".script-card")).ToHaveCountAsync(0);
    }

    [Test]
    [Category("ScriptsSettings")]
    public async Task ShowScripts_AfterSaveWhenTheIsolationFails_ListsTheChosenFolder()
    {
        await StartAsync(
            Config(folder: ""),
            saveResult: $"{{ Success: true, Sandbox: {FailedSandbox} }}",
            listResult: "{ State: 'ok', Folder: 'C:/Solution/.claude/scripts', Scripts: [ { Name: 'count.cs' } ] }");

        var dialog = await OpenDialogAsync();
        var button = dialog.Locator("#scripts-dialog-scripts-btn");
        await dialog.Locator("#scripts-dialog-folder-preset").SelectOptionAsync(".claude/scripts");
        await Expect(button).ToBeEnabledAsync(new() { Timeout = 2000 });

        await dialog.Locator("#scripts-dialog-confirm").ClickAsync();
        await Expect(dialog.Locator("#scripts-dialog-error")).ToBeVisibleAsync(new() { Timeout = 3000 });
        await Expect(dialog).ToBeVisibleAsync();

        await Expect(button).ToBeEnabledAsync(new() { Timeout = 2000 });
        await button.ClickAsync();
        await Expect(dialog.Locator("#scripts-list-view")).ToBeVisibleAsync(new() { Timeout = 3000 });
        await Expect(dialog.Locator("#scripts-dialog-scripts-list")).ToContainTextAsync("count.cs");
    }

    private static string Config(bool enabled = true, string approvalMode = "ask", string folder = "", string sandbox = ReadySandbox,
        bool modelCalls = false, string? model = null, string toolAccess = "none", int maxCalls = 1000)
    {
        string modelValue = model ?? "{ ProviderType: '', BaseUrl: '', ApiKey: '', Headers: null, ModelId: '' }";
        return $"{{ EnableScripts: {(enabled ? "true" : "false")}, ApprovalMode: '{approvalMode}', ScriptFolder: '{folder}', " +
               $"ReadFolders: '', TimeoutSeconds: 60, MemoryLimitMb: 512, Sandbox: {sandbox}, " +
               $"EnableModelCalls: {(modelCalls ? "true" : "false")}, Model: {modelValue}, ModelToolAccess: '{toolAccess}', MaxModelCalls: {maxCalls} }}";
    }

    /// <summary>
    /// Loads the page and replaces the scripts host with one that returns <paramref name="config"/>; the saved form is kept in
    /// window.__scriptsSaved. Values are JavaScript object literals.
    /// </summary>
    private async Task StartAsync(string config, string? saveResult = null, string? browseResult = null, string? listResult = null)
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        string save = saveResult ?? $"{{ Success: true, Sandbox: {ReadySandbox} }}";
        string browse = browseResult ?? "{ }";
        string list = listResult ?? "{ State: 'empty', Folder: '', Scripts: [] }";

        await Page.EvaluateAsync($@"() => {{
            window.__scriptsSaved = null;
            window.__scriptsListFolders = [];
            window.__scriptsOverride = {{
                GetScriptsConfigAsync: async () => JSON.stringify({config}),
                UpdateScriptsConfigAsync: async (json) => {{ window.__scriptsSaved = JSON.parse(json); return JSON.stringify({save}); }},
                CheckSandboxAsync: async () => JSON.stringify({{ Sandbox: {ReadySandbox} }}),
                ResetSandboxAsync: async () => JSON.stringify({{ Sandbox: {ReadySandbox} }}),
                BrowseScriptFolderAsync: async () => JSON.stringify({browse}),
                ListScriptsAsync: async (folder) => {{
                    window.__scriptsListFolders.push(folder);
                    return JSON.stringify({list});
                }}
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
