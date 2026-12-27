using System.Text.Json;

namespace LMLocal.Tests.E2E.AppTests;

/// <summary>
/// Every window that shows a saved provider must find the same profile: by type and ID first, by the connection only when there is no such ID.
/// The seeded profiles contain look-alikes: "First Proxy" shares the ID with the built-in Ollama and the connection with "Team Proxy".
/// </summary>
[TestFixture]
public class ProviderLookupTests : AppTestBase
{
    private const string SharedUrl = "https://proxy.example.com";
    private const string SharedKey = "shared-key";

    private const string ProvidersJson = """
        {
          "defaultProviders": [
            { "id": 0, "providerType": "lmstudio", "name": "LM Studio", "customBaseUrl": "http://localhost:1234", "customApiKey": "" },
            { "id": 1, "providerType": "ollama", "name": "Ollama", "customBaseUrl": "http://localhost:11434", "customApiKey": "" },
            { "id": 3, "providerType": "openai", "name": "OpenAI compatible", "customBaseUrl": "", "customApiKey": "" }
          ],
          "providers": [
            { "id": 1, "providerType": "openai", "name": "First Proxy", "customBaseUrl": "https://proxy.example.com", "customApiKey": "shared-key" },
            { "id": 7, "providerType": "openai", "name": "Team Proxy", "customBaseUrl": "https://proxy.example.com", "customApiKey": "shared-key" },
            { "id": 105, "providerType": "openai", "name": "Edited Proxy", "customBaseUrl": "https://new.example.com", "customApiKey": "new-key" }
          ],
          "providerTypes": [
            { "key": "lmstudio", "displayName": "LM Studio (local)" },
            { "key": "ollama", "displayName": "Ollama (local)" },
            { "key": "openai", "displayName": "OpenAI compatible" }
          ]
        }
        """;

    private const string OwnUrl = "https://own.example.com";
    private const string OwnKey = "own-key";

    private const string ProvidersJsonWithOwnOpenAi3 = """
        {
          "defaultProviders": [
            { "id": 0, "providerType": "lmstudio", "name": "LM Studio", "customBaseUrl": "http://localhost:1234", "customApiKey": "" },
            { "id": 1, "providerType": "ollama", "name": "Ollama", "customBaseUrl": "http://localhost:11434", "customApiKey": "" },
            { "id": 3, "providerType": "openai", "name": "OpenAI compatible", "customBaseUrl": "", "customApiKey": "" }
          ],
          "providers": [
            { "id": 3, "providerType": "openai", "name": "Own OpenAI", "customBaseUrl": "https://own.example.com", "customApiKey": "own-key", "headers": { "X-Team": "backend" } }
          ],
          "providerTypes": [
            { "key": "lmstudio", "displayName": "LM Studio (local)" },
            { "key": "ollama", "displayName": "Ollama (local)" },
            { "key": "openai", "displayName": "OpenAI compatible" }
          ]
        }
        """;

    private const string ProvidersJsonWithSmallIds = """
        {
          "defaultProviders": [
            { "id": 0, "providerType": "lmstudio", "name": "LM Studio", "customBaseUrl": "http://localhost:1234", "customApiKey": "" },
            { "id": 3, "providerType": "openai", "name": "OpenAI compatible", "customBaseUrl": "", "customApiKey": "" }
          ],
          "providers": [
            { "id": 7, "providerType": "openai", "name": "Team Proxy", "customBaseUrl": "https://proxy.example.com", "customApiKey": "shared-key" }
          ],
          "providerTypes": [
            { "key": "openai", "displayName": "OpenAI compatible" },
            { "key": "ollama", "displayName": "Ollama (local)" }
          ]
        }
        """;

    private const string ProvidersJsonWithDeepSeek2 = """
        {
          "defaultProviders": [
            { "id": 0, "providerType": "lmstudio", "name": "LM Studio", "customBaseUrl": "http://localhost:1234", "customApiKey": "" },
            { "id": 2, "providerType": "jan", "name": "Jan (local)", "customBaseUrl": "http://localhost:1337", "customApiKey": "" }
          ],
          "providers": [
            { "id": 2, "providerType": "deepseek", "name": "My DeepSeek", "customBaseUrl": "https://api.deepseek.com", "customApiKey": "deepseek-key" }
          ],
          "providerTypes": [
            { "key": "deepseek", "displayName": "DeepSeek" },
            { "key": "jan", "displayName": "Jan (local)" },
            { "key": "openai", "displayName": "OpenAI compatible" }
          ]
        }
        """;

    /// <summary>
    /// Replaces the provider and settings mocks and runs the app init again, so both stores hold the seeded values.
    /// </summary>
    private async Task SeedAsync(string provider, int? providerId, string baseUrl, string apiKey, string providersJson = ProvidersJson)
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"async (args) => {
            window.__savedProviders = null;
            window.__savedSettings = null;
            window.__providersOverride = {
                GetProvidersAsync: async () => args.providersJson,
                UpdateProvidersAsync: async (json) => { window.__savedProviders = json; return true; },
            };
            window.__settingsOverride.GetSettingsAsync = async () => JSON.stringify({
                AutoLoadOnStartup: true,
                StreamInactivityTimeoutSeconds: 20,
                Provider: args.provider,
                ProviderId: args.providerId,
                LmStudioBaseUrl: args.baseUrl,
                ApiKey: args.apiKey
            });
            window.__settingsOverride.UpdateSettingsAsync = async (json) => { window.__savedSettings = json; return true; };
            await window.lmInit();
        }", new { providersJson, provider, providerId, baseUrl, apiKey });
    }

    private async Task<ILocator> OpenFromMenuAsync(string action, string dialogSelector)
    {
        await Page.Locator("#menu-btn").ClickAsync();
        await Page.Locator($"button[data-action='{action}']").ClickAsync();

        var dialog = Page.Locator(dialogSelector);
        await Expect(dialog).ToBeVisibleAsync(new() { Timeout = 5000 });
        return dialog;
    }

    private async Task ExpectSelectedAsync(string selectId, string expectedName)
    {
        await Expect(Page.Locator($"#{selectId} option:checked")).ToHaveTextAsync(expectedName);
    }

    private async Task<JsonElement> ReadSavedAsync(string variable)
    {
        var json = await Page.EvaluateAsync<string?>("name => window[name] ?? null", variable);
        Assert.That(json, Is.Not.Null, $"{variable} was not sent to the bridge");
        return JsonDocument.Parse(json!).RootElement;
    }

    private static void AssertConnection(JsonElement saved, string type, int id, string url, string key)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.GetProperty("Provider").GetString(), Is.EqualTo(type));
            Assert.That(saved.GetProperty("ProviderId").GetInt32(), Is.EqualTo(id));
            Assert.That(saved.GetProperty("LmStudioBaseUrl").GetString(), Is.EqualTo(url));
            Assert.That(saved.GetProperty("ApiKey").GetString(), Is.EqualTo(key));
        }
    }

    // Settings

    [TestCase("openai", 7, SharedUrl, SharedKey, "Team Proxy", SharedUrl, SharedKey, TestName = "Settings_AnotherProfileWithTheSameConnection_TheIdWins")]
    [TestCase("openai", 1, SharedUrl, SharedKey, "First Proxy", SharedUrl, SharedKey, TestName = "Settings_IdSharedWithABuiltInOfAnotherType_OwnProfileIsSelected")]
    [TestCase("ollama", 1, "http://localhost:11434", "", "Ollama", "http://localhost:11434", "", TestName = "Settings_IdSharedWithAnOwnProfileOfAnotherType_BuiltInIsSelected")]
    [TestCase("openai", 105, SharedUrl, SharedKey, "Edited Proxy", SharedUrl, SharedKey, TestName = "Settings_ProfileEditedAfterItWasChosen_KeepsTheSavedConnection")]
    [TestCase("openai", null, SharedUrl, SharedKey, "First Proxy", SharedUrl, SharedKey, TestName = "Settings_WithoutProviderId_FallsBackToTheConnection")]
    [Category("ProviderLookup")]
    public async Task Settings_SelectsTheSavedProfile(
        string provider, int? providerId, string baseUrl, string apiKey, string expectedName, string expectedUrl, string expectedKey)
    {
        await SeedAsync(provider, providerId, baseUrl, apiKey);
        var dialog = await OpenFromMenuAsync("open-settings", "#settings-dialog");

        await ExpectSelectedAsync("provider-select", expectedName);
        await Expect(dialog.Locator("[data-setting='LmStudioBaseUrl']")).ToHaveValueAsync(expectedUrl);
        await Expect(dialog.Locator("[data-setting='ApiKey']")).ToHaveValueAsync(expectedKey);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Settings_SaveWithoutChanges_KeepsTheProfile()
    {
        await SeedAsync("openai", 7, SharedUrl, SharedKey);
        var dialog = await OpenFromMenuAsync("open-settings", "#settings-dialog");
        await ExpectSelectedAsync("provider-select", "Team Proxy");

        await dialog.Locator(".modal-footer button.btn-primary").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        AssertConnection(await ReadSavedAsync("__savedSettings"), "openai", 7, SharedUrl, SharedKey);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Settings_RemovedProfile_SaveKeepsTheOldValues()
    {
        await SeedAsync("openai", 42, "https://removed.example.com", "removed-key");
        var dialog = await OpenFromMenuAsync("open-settings", "#settings-dialog");

        await ExpectSelectedAsync("provider-select", "Removed provider");
        await dialog.Locator(".modal-footer button.btn-primary").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        AssertConnection(await ReadSavedAsync("__savedSettings"), "openai", 42, "https://removed.example.com", "removed-key");
    }

    [TestCase("First Proxy", "openai", 1, SharedUrl, SharedKey)]
    [TestCase("Edited Proxy", "openai", 105, "https://new.example.com", "new-key")]
    [TestCase("Ollama", "ollama", 1, "http://localhost:11434", "")]
    [Category("ProviderLookup")]
    public async Task Settings_SwitchingTheProfile_SavesTheChosenOne(string name, string type, int id, string url, string key)
    {
        await SeedAsync("openai", 7, SharedUrl, SharedKey);
        var dialog = await OpenFromMenuAsync("open-settings", "#settings-dialog");
        await ExpectSelectedAsync("provider-select", "Team Proxy");

        await dialog.Locator("#provider-select").SelectOptionAsync(new SelectOptionValue { Label = name });
        await dialog.Locator(".modal-footer button.btn-primary").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        AssertConnection(await ReadSavedAsync("__savedSettings"), type, id, url, key);
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync(name);
    }

    // Select Model and the status bar

    [TestCase("openai", 7, SharedUrl, SharedKey, "Team Proxy")]
    [TestCase("openai", 1, SharedUrl, SharedKey, "First Proxy")]
    [TestCase("openai", 105, SharedUrl, SharedKey, "Edited Proxy")]
    [TestCase("openai", null, SharedUrl, SharedKey, "First Proxy")]
    [Category("ProviderLookup")]
    public async Task SelectModelAndStatusBar_ShowTheSavedProfile(string provider, int? providerId, string baseUrl, string apiKey, string expectedName)
    {
        await SeedAsync(provider, providerId, baseUrl, apiKey);

        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync(expectedName);

        await Page.Locator("#model-name").ClickAsync();
        await Expect(Page.Locator("#model-selector-dialog")).ToBeVisibleAsync();
        await ExpectSelectedAsync("model-provider-select", expectedName);
    }

    [TestCase("First Proxy", "openai", 1, SharedUrl, SharedKey)]
    [TestCase("Edited Proxy", "openai", 105, "https://new.example.com", "new-key")]
    [TestCase("Ollama", "ollama", 1, "http://localhost:11434", "")]
    [Category("ProviderLookup")]
    public async Task SelectModel_SwitchingTheProfile_SavesTheChosenOne(string name, string type, int id, string url, string key)
    {
        await SeedAsync("openai", 7, SharedUrl, SharedKey);
        await Page.Locator("#model-name").ClickAsync();
        await Expect(Page.Locator("#model-selector-dialog")).ToBeVisibleAsync();
        await ExpectSelectedAsync("model-provider-select", "Team Proxy");

        await Page.Locator("#model-provider-select").SelectOptionAsync(new SelectOptionValue { Label = name });
        await Page.WaitForFunctionAsync("() => window.__savedSettings !== null");

        AssertConnection(await ReadSavedAsync("__savedSettings"), type, id, url, key);
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync(name);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_RemovedProfile_ShowsRemovedProvider()
    {
        await SeedAsync("openai", 42, "https://removed.example.com", "removed-key");
        await Page.Locator("#model-name").ClickAsync();
        await Expect(Page.Locator("#model-selector-dialog")).ToBeVisibleAsync();

        await ExpectSelectedAsync("model-provider-select", "Removed provider");
    }

    // Autocompletions

    [TestCase(7, "Team Proxy")]
    [TestCase(1, "First Proxy")]
    [Category("ProviderLookup")]
    public async Task Autocompletions_ShowsSelectsAndSavesTheSavedProfile(int providerId, string expectedName)
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "");
        await Page.EvaluateAsync(@"(providerId) => {
            window.__savedCompletions = null;
            window.__autocompletionsOverride = {
                GetConfigAsync: async () => JSON.stringify({ enabled: true, providerId, providerType: 'openai', modelId: 'fim-model', debounceDelayMs: 300 }),
                UpdateConfigAsync: async (json) => { window.__savedCompletions = json; return true; },
                ListModelsForProviderAsync: async () => JSON.stringify({ models: [{ id: 'fim-model', name: 'FIM Model', isLoaded: true }], supportsIsLoaded: true }),
            };
        }", providerId);

        var dialog = await OpenFromMenuAsync("open-fim", "#autocompletions-selector-dialog");
        await Expect(dialog.Locator("#autocompletions-provider-name")).ToHaveTextAsync(expectedName);

        await dialog.Locator("#autocompletions-change-btn").ClickAsync();
        await ExpectSelectedAsync("autocompletions-provider-select", expectedName);
        await dialog.Locator(".model-card").First.ClickAsync();
        await Expect(dialog.Locator("#autocompletions-provider-name")).ToHaveTextAsync(expectedName);

        await dialog.Locator("#autocompletions-save-btn").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var saved = await ReadSavedAsync("__savedCompletions");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.GetProperty("providerType").GetString(), Is.EqualTo("openai"));
            Assert.That(saved.GetProperty("providerId").GetInt32(), Is.EqualTo(providerId));
        }
    }

    // Models

    [TestCase(7, "Team Proxy")]
    [TestCase(1, "First Proxy")]
    [Category("ProviderLookup")]
    public async Task Models_CardAndForm_KeepTheSavedProfile(int providerId, string expectedName)
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "");
        await Page.EvaluateAsync(@"(providerId) => {
            window.__savedModels = null;
            window.__modelsConfigOverride.GetModelsConfigAsync = async () => JSON.stringify({
                models: [{ id: 1, modelId: 'proxy-model', providerType: 'openai', providerId, displayName: 'Proxy Model', isCustom: true, enabled: true }]
            });
            window.__modelsConfigOverride.UpdateModelsConfigAsync = async (json) => { window.__savedModels = json; return true; };
        }", providerId);

        var dialog = await OpenFromMenuAsync("open-models", "#models-config-dialog");
        var card = dialog.Locator(".provider-card");
        await Expect(card).ToHaveCountAsync(1);
        await Expect(card.Locator(".provider-card-meta")).ToContainTextAsync(expectedName);

        await card.GetByText("Edit", new() { Exact = true }).ClickAsync();
        await Expect(dialog.Locator("#model-form-view select option:checked").Filter(new() { HasText = expectedName })).ToHaveCountAsync(1);

        await dialog.Locator("#model-form-save").ClickAsync();
        await dialog.Locator("#models-config-modal-confirm").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var model = (await ReadSavedAsync("__savedModels")).GetProperty("models")[0];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(model.GetProperty("providerType").GetString(), Is.EqualTo("openai"));
            Assert.That(model.GetProperty("providerId").GetInt32(), Is.EqualTo(providerId));
        }
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Models_SwitchingTheProfileInTheForm_SavesTheChosenOne()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "");
        await Page.EvaluateAsync(@"() => {
            window.__savedModels = null;
            window.__modelsConfigOverride.GetModelsConfigAsync = async () => JSON.stringify({
                models: [{ id: 1, modelId: 'proxy-model', providerType: 'openai', providerId: 7, displayName: 'Proxy Model', isCustom: true, enabled: true }]
            });
            window.__modelsConfigOverride.UpdateModelsConfigAsync = async (json) => { window.__savedModels = json; return true; };
        }");

        var dialog = await OpenFromMenuAsync("open-models", "#models-config-dialog");
        await dialog.Locator(".provider-card").GetByText("Edit", new() { Exact = true }).ClickAsync();
        await dialog.Locator("#modelsConfigProvider").SelectOptionAsync(new SelectOptionValue { Label = "First Proxy" });
        await dialog.Locator("#model-form-save").ClickAsync();
        await Expect(dialog.Locator(".provider-card-meta")).ToContainTextAsync("First Proxy");
        await dialog.Locator("#models-config-modal-confirm").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var model = (await ReadSavedAsync("__savedModels")).GetProperty("models")[0];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(model.GetProperty("providerType").GetString(), Is.EqualTo("openai"));
            Assert.That(model.GetProperty("providerId").GetInt32(), Is.EqualTo(1));
        }
    }

    // Sub Agents

    [Test]
    [Category("ProviderLookup")]
    public async Task SubAgents_UseActiveModel_TakesTheConnectionOfTheSavedProfile()
    {
        await SeedAsync("openai", 105, SharedUrl, SharedKey);
        await Page.EvaluateAsync(@"() => {
            window.__savedSubAgents = null;
            window.__subAgentsOverride.UpdateSubAgentsAsync = async (json) => { window.__savedSubAgents = json; return JSON.stringify({ success: true }); };
        }");

        var dialog = await OpenFromMenuAsync("open-subagents", "#subagents-dialog");
        await dialog.Locator(".tool-item-card").Nth(1).Locator(".subagent-agent-apply").ClickAsync();
        await dialog.Locator("#subagents-modal-save").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var agent = (await ReadSavedAsync("__savedSubAgents")).GetProperty("agents")[1];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(agent.GetProperty("providerType").GetString(), Is.EqualTo("openai"));
            Assert.That(agent.GetProperty("customBaseUrl").GetString(), Is.EqualTo("https://new.example.com"));
            Assert.That(agent.GetProperty("customApiKey").GetString(), Is.EqualTo("new-key"));
        }
    }

    // Providers

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_ChangingTheType_KeepsAllIds()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "");
        var dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");

        var card = dialog.Locator(".provider-card").Filter(new() { HasText = "Team Proxy" });
        await card.GetByText("Edit", new() { Exact = true }).ClickAsync();
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("ollama");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("http://ollama.example.com");
        await dialog.Locator("#provider-form-save").ClickAsync();

        Assert.That(await SaveProvidersAsync(dialog), Is.EqualTo("openai/1, ollama/7, openai/105"));
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_AddingAProfile_GivesTheNextIdAndKeepsTheOthers()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "");
        var dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();
        await dialog.Locator("[data-setting='name']").FillAsync("New Proxy");
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("https://added.example.com");
        await dialog.Locator("#provider-form-save").ClickAsync();

        Assert.That(await SaveProvidersAsync(dialog), Is.EqualTo("openai/1, openai/7, openai/105, openai/106"));
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_AddedProfile_CanBeChosenInSettingsRightAway()
    {
        await SeedAsync("openai", 7, SharedUrl, SharedKey);
        var providers = await OpenFromMenuAsync("open-providers", "#providers-dialog");
        await providers.Locator("#provider-add-btn").ClickAsync();
        await providers.Locator("[data-setting='name']").FillAsync("New Proxy");
        await providers.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await providers.Locator("[data-setting='customBaseUrl']").FillAsync("https://added.example.com");
        await providers.Locator("[data-setting='customApiKey']").FillAsync("added-key");
        await providers.Locator("#provider-form-save").ClickAsync();
        await SaveProvidersAsync(providers);

        var settings = await OpenFromMenuAsync("open-settings", "#settings-dialog");
        await ExpectSelectedAsync("provider-select", "Team Proxy");
        await settings.Locator("#provider-select").SelectOptionAsync(new SelectOptionValue { Label = "New Proxy" });
        await settings.Locator(".modal-footer button.btn-primary").ClickAsync();
        await Expect(settings).ToBeHiddenAsync(new() { Timeout = 3000 });

        AssertConnection(await ReadSavedAsync("__savedSettings"), "openai", 106, "https://added.example.com", "added-key");
    }

    // Own profile with the pair of a built-in profile

    [Test]
    [Category("ProviderLookup")]
    public async Task Settings_OwnProfileWithTheBuiltInPair_ShowsTheOwnProfile()
    {
        await SeedAsync("openai", 3, OwnUrl, OwnKey, ProvidersJsonWithOwnOpenAi3);
        var dialog = await OpenFromMenuAsync("open-settings", "#settings-dialog");

        await ExpectSelectedAsync("provider-select", "Own OpenAI");
        await Expect(dialog.Locator("[data-setting='LmStudioBaseUrl']")).ToHaveValueAsync(OwnUrl);
        await Expect(dialog.Locator("[data-setting='ApiKey']")).ToHaveValueAsync(OwnKey);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Settings_BuiltInWithAnotherAddress_ShowsTheBuiltIn()
    {
        await SeedAsync("openai", 3, "https://typed.example.com", "typed-key", ProvidersJsonWithOwnOpenAi3);
        var dialog = await OpenFromMenuAsync("open-settings", "#settings-dialog");

        await ExpectSelectedAsync("provider-select", "OpenAI compatible");
        await Expect(dialog.Locator("[data-setting='LmStudioBaseUrl']")).ToHaveValueAsync("https://typed.example.com");
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModelAndStatusBar_OwnProfileWithTheBuiltInPair_ShowsTheOwnProfile()
    {
        await SeedAsync("openai", 3, OwnUrl, OwnKey, ProvidersJsonWithOwnOpenAi3);

        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Own OpenAI");

        await Page.Locator("#model-name").ClickAsync();
        await Expect(Page.Locator("#model-selector-dialog")).ToBeVisibleAsync();
        await ExpectSelectedAsync("model-provider-select", "Own OpenAI");
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Autocompletions_OwnProfileWithTheBuiltInPair_ShowsTheOwnProfile()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "", ProvidersJsonWithOwnOpenAi3);
        await Page.EvaluateAsync(@"() => {
            window.__savedCompletions = null;
            window.__autocompletionsOverride = {
                GetConfigAsync: async () => JSON.stringify({ enabled: true, providerId: 3, providerType: 'openai', modelId: 'fim-model', debounceDelayMs: 300 }),
                UpdateConfigAsync: async (json) => { window.__savedCompletions = json; return true; },
                ListModelsForProviderAsync: async () => JSON.stringify({ models: [{ id: 'fim-model', name: 'FIM Model', isLoaded: true }], supportsIsLoaded: true }),
            };
        }");

        var dialog = await OpenFromMenuAsync("open-fim", "#autocompletions-selector-dialog");
        await Expect(dialog.Locator("#autocompletions-provider-name")).ToHaveTextAsync("Own OpenAI");

        await dialog.Locator("#autocompletions-change-btn").ClickAsync();
        await ExpectSelectedAsync("autocompletions-provider-select", "Own OpenAI");
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Models_OwnProfileWithTheBuiltInPair_ShowsTheOwnProfile()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "", ProvidersJsonWithOwnOpenAi3);
        await Page.EvaluateAsync(@"() => {
            window.__savedModels = null;
            window.__modelsConfigOverride.GetModelsConfigAsync = async () => JSON.stringify({
                models: [{ id: 1, modelId: 'own-model', providerType: 'openai', providerId: 3, displayName: 'Own Model', isCustom: true, enabled: true }]
            });
            window.__modelsConfigOverride.UpdateModelsConfigAsync = async (json) => { window.__savedModels = json; return true; };
        }");

        var dialog = await OpenFromMenuAsync("open-models", "#models-config-dialog");
        var card = dialog.Locator(".provider-card");
        await Expect(card).ToHaveCountAsync(1);
        await Expect(card.Locator(".provider-card-meta")).ToContainTextAsync("Own OpenAI");

        await card.GetByText("Edit", new() { Exact = true }).ClickAsync();
        await Expect(dialog.Locator("#model-form-view select option:checked").Filter(new() { HasText = "Own OpenAI" })).ToHaveCountAsync(1);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_OwnProfileWithTheBuiltInPair_HidesTheBuiltInWithoutAddress()
    {
        await SeedAsync("openai", 3, OwnUrl, OwnKey, ProvidersJsonWithOwnOpenAi3);

        await Page.Locator("#model-name").ClickAsync();
        await Expect(Page.Locator("#model-selector-dialog")).ToBeVisibleAsync();

        await ExpectSelectedAsync("model-provider-select", "Own OpenAI");
        await Expect(Page.Locator("#model-provider-select option")).ToHaveTextAsync(["LM Studio", "Ollama", "Own OpenAI"]);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_BuiltInWithAnotherAddress_ShowsTheBuiltIn()
    {
        await SeedAsync("openai", 3, "https://typed.example.com", "typed-key", ProvidersJsonWithOwnOpenAi3);

        await Page.Locator("#model-name").ClickAsync();
        await Expect(Page.Locator("#model-selector-dialog")).ToBeVisibleAsync();

        await ExpectSelectedAsync("model-provider-select", "OpenAI compatible");
        await Expect(Page.Locator("#model-provider-select option")).ToHaveTextAsync(["LM Studio", "Ollama", "OpenAI compatible", "Own OpenAI"]);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_AdjustActiveProvider_OwnProfileWithTheBuiltInPair_OpensTheOwnProfile()
    {
        await SeedAsync("openai", 3, OwnUrl, OwnKey, ProvidersJsonWithOwnOpenAi3);
        var dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");

        await dialog.Locator("#provider-adjust-current-btn").ClickAsync();

        await Expect(dialog.Locator("[data-setting='name']")).ToHaveValueAsync("Own OpenAI");
        await Expect(dialog.Locator("[data-setting='customBaseUrl']")).ToHaveValueAsync(OwnUrl);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_AdjustActiveProvider_BuiltInWithAnotherAddress_AddsANewProfile()
    {
        await SeedAsync("openai", 3, "https://typed.example.com", "typed-key", ProvidersJsonWithOwnOpenAi3);
        var dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");

        await dialog.Locator("#provider-adjust-current-btn").ClickAsync();

        await Expect(dialog.Locator("[data-setting='customBaseUrl']")).ToHaveValueAsync("https://typed.example.com");
        await Expect(dialog.Locator("[data-setting='customApiKey']")).ToHaveValueAsync("typed-key");
        await dialog.Locator("#provider-form-save").ClickAsync();

        Assert.That(await SaveProvidersAsync(dialog), Is.EqualTo("openai/3, openai/100"));

        var saved = (await ReadSavedAsync("__savedProviders")).GetProperty("providers");
        Assert.That(saved[0].GetProperty("customBaseUrl").GetString(), Is.EqualTo(OwnUrl), "the own profile must stay unchanged");
    }

    // New profile IDs

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_FirstNewProfile_StartsAtId100()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "", ProvidersJsonWithSmallIds);
        var dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");

        await dialog.Locator("#provider-add-btn").ClickAsync();
        await dialog.Locator("[data-setting='name']").FillAsync("New Proxy");
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("https://added.example.com");
        await dialog.Locator("#provider-form-save").ClickAsync();

        Assert.That(await SaveProvidersAsync(dialog), Is.EqualTo("openai/7, openai/100"));
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_TypeChangedToABuiltInPair_GivesANewId()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "", ProvidersJsonWithDeepSeek2);
        var dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");

        var card = dialog.Locator(".provider-card").Filter(new() { HasText = "My DeepSeek" });
        await card.GetByText("Edit", new() { Exact = true }).ClickAsync();
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("jan");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("https://jan.example.com");
        await dialog.Locator("#provider-form-save").ClickAsync();

        Assert.That(await SaveProvidersAsync(dialog), Is.EqualTo("jan/100"));
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_RemovedAndSavedProfile_ItsIdIsNotGivenAgain()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "");
        await Page.EvaluateAsync(@"(providersJson) => {
            window.__providersOverride.GetProvidersAsync = async () =>
                JSON.stringify({ ...JSON.parse(providersJson), ...JSON.parse(window.__savedProviders ?? '{}') });
        }", ProvidersJson);

        var dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");
        await RemoveProfileAsync(dialog, "Edited Proxy");
        Assert.That(await SaveProvidersAsync(dialog), Is.EqualTo("openai/1, openai/7"));

        dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");
        await AddProfileAsync(dialog, "New Proxy");
        Assert.That(await SaveProvidersAsync(dialog), Is.EqualTo("openai/1, openai/7, openai/106"));
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task Providers_ProfileRemovedBeforeSave_ItsIdIsNotGivenAgain()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234", "");
        var dialog = await OpenFromMenuAsync("open-providers", "#providers-dialog");

        await RemoveProfileAsync(dialog, "Edited Proxy");
        await AddProfileAsync(dialog, "New Proxy");

        Assert.That(await SaveProvidersAsync(dialog), Is.EqualTo("openai/1, openai/7, openai/106"));
    }

    private async Task AddProfileAsync(ILocator dialog, string name)
    {
        await dialog.Locator("#provider-add-btn").ClickAsync();
        await dialog.Locator("[data-setting='name']").FillAsync(name);
        await dialog.Locator("[data-setting='providerType']").SelectOptionAsync("openai");
        await dialog.Locator("[data-setting='customBaseUrl']").FillAsync("https://added.example.com");
        await dialog.Locator("#provider-form-save").ClickAsync();
        await Expect(dialog.Locator(".provider-card").Filter(new() { HasText = name })).ToHaveCountAsync(1);
    }

    private async Task RemoveProfileAsync(ILocator dialog, string name)
    {
        var card = dialog.Locator(".provider-card").Filter(new() { HasText = name });
        await card.GetByText("Remove", new() { Exact = true }).ClickAsync();
        await Expect(card).ToHaveCountAsync(0);
    }

    private async Task<string> SaveProvidersAsync(ILocator dialog)
    {
        await dialog.Locator("#providers-modal-confirm").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 3000 });

        var providers = (await ReadSavedAsync("__savedProviders")).GetProperty("providers").EnumerateArray();
        return string.Join(", ", providers.Select(p => $"{p.GetProperty("providerType").GetString()}/{p.GetProperty("id").GetInt32()}"));
    }

    private const string TypedUrl = "https://typed.example.com";
    private const string TypedKey = "typed-key";

    private async Task OpenSelectModelAsync(string expectedProvider)
    {
        await Page.Locator("#model-name").ClickAsync();
        await Expect(Page.Locator("#model-selector-dialog")).ToBeVisibleAsync();
        await ExpectSelectedAsync("model-provider-select", expectedProvider);
        await Expect(Page.Locator("#model-selector-dialog .model-card").First).ToBeVisibleAsync();
    }

    private async Task SwitchProviderAsync(string name) =>
        await Page.Locator("#model-provider-select").SelectOptionAsync(new SelectOptionValue { Label = name });

    private async Task WaitForSavedSettingsAsync() =>
        await Page.WaitForFunctionAsync("() => window.__savedSettings !== null");

    private async Task ExpectNothingSavedAsync()
    {
        Assert.That(await Page.EvaluateAsync<bool>("() => window.__savedSettings === null && window.__savedProviders === null"), Is.True,
            "neither the settings nor the profiles must be saved");
    }

    // Behavior that must stay the same when a built-in provider with its own connection asks before the switch.

    [TestCase(SharedUrl)]
    [TestCase(SharedUrl + "/")]
    [Category("ProviderLookup")]
    public async Task SelectModel_ConnectionAlreadySavedAsProfile_SwitchesWithoutAQuestion(string baseUrl)
    {
        await SeedAsync("openai", 3, baseUrl, SharedKey, ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("OpenAI compatible");

        await SwitchProviderAsync("LM Studio");
        await WaitForSavedSettingsAsync();

        AssertConnection(await ReadSavedAsync("__savedSettings"), "lmstudio", 0, "http://localhost:1234", "");
        await Expect(Page.Locator("#save-profile-dialog")).ToBeHiddenAsync();
        Assert.That(await Page.EvaluateAsync<bool>("() => window.__savedProviders === null"), Is.True);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_StandardAddressWithASlash_SwitchesWithoutAQuestion()
    {
        await SeedAsync("lmstudio", 0, "http://localhost:1234/", "", ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("LM Studio");

        await SwitchProviderAsync("Team Proxy");
        await WaitForSavedSettingsAsync();

        AssertConnection(await ReadSavedAsync("__savedSettings"), "openai", 7, SharedUrl, SharedKey);
        await Expect(Page.Locator("#save-profile-dialog")).ToBeHiddenAsync();
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_SettingsNotSaved_KeepsThePreviousProvider()
    {
        await SeedAsync("openai", 7, SharedUrl, SharedKey);
        await OpenSelectModelAsync("Team Proxy");
        await Page.EvaluateAsync("() => { window.__settingsOverride.UpdateSettingsAsync = async () => false; }");

        await SwitchProviderAsync("Ollama");

        await Expect(Page.Locator("#model-selector-dialog .error-placeholder")).ToBeVisibleAsync();
        await ExpectSelectedAsync("model-provider-select", "Team Proxy");
        await Expect(Page.Locator("#model-provider-select")).ToBeEnabledAsync();
    }

    // The question asked before a built-in provider with its own connection is replaced.

    [TestCase(null, 100)]
    [TestCase(140, 141)]
    [Category("ProviderLookup")]
    public async Task SelectModel_SaveAsProfile_AddsTheProfileAndSwitches(int? lastId, int expectedId)
    {
        string providers = lastId == null
            ? ProvidersJsonWithSmallIds
            : ProvidersJsonWithSmallIds.Replace("\"defaultProviders\"", $"\"lastId\": {lastId}, \"defaultProviders\"");
        await SeedAsync("openai", 3, TypedUrl, TypedKey, providers);
        await OpenSelectModelAsync("OpenAI compatible");

        await SwitchProviderAsync("LM Studio");
        var question = Page.Locator("#save-profile-dialog");
        await Expect(question).ToBeVisibleAsync();
        await ExpectNothingSavedAsync();

        await question.Locator("#save-profile-name").FillAsync("My server");
        await question.Locator("#save-profile-confirm").ClickAsync();
        await WaitForSavedSettingsAsync();

        await Expect(question).ToBeHiddenAsync();
        AssertConnection(await ReadSavedAsync("__savedSettings"), "lmstudio", 0, "http://localhost:1234", "");

        var saved = await ReadSavedAsync("__savedProviders");
        var profiles = saved.GetProperty("providers");
        Assert.That(profiles.GetArrayLength(), Is.EqualTo(2));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(profiles[0].GetProperty("name").GetString(), Is.EqualTo("Team Proxy"));
            Assert.That(profiles[1].GetProperty("id").GetInt32(), Is.EqualTo(expectedId));
            Assert.That(profiles[1].GetProperty("name").GetString(), Is.EqualTo("My server"));
            Assert.That(profiles[1].GetProperty("providerType").GetString(), Is.EqualTo("openai"));
            Assert.That(profiles[1].GetProperty("customBaseUrl").GetString(), Is.EqualTo(TypedUrl));
            Assert.That(profiles[1].GetProperty("customApiKey").GetString(), Is.EqualTo(TypedKey));
            Assert.That(saved.GetProperty("lastId").GetInt32(), Is.EqualTo(expectedId));
        }

        await ExpectSelectedAsync("model-provider-select", "LM Studio");
        await Expect(Page.Locator("#model-provider-select option", new() { HasText = "My server" })).ToHaveCountAsync(1);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_DoNotSave_SwitchesWithoutAProfile()
    {
        await SeedAsync("openai", 3, TypedUrl, TypedKey, ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("OpenAI compatible");

        await SwitchProviderAsync("Team Proxy");
        await Page.Locator("#save-profile-skip").ClickAsync();
        await WaitForSavedSettingsAsync();

        AssertConnection(await ReadSavedAsync("__savedSettings"), "openai", 7, SharedUrl, SharedKey);
        await Expect(Page.Locator("#save-profile-dialog")).ToBeHiddenAsync();
        Assert.That(await Page.EvaluateAsync<bool>("() => window.__savedProviders === null"), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("ProviderLookup")]
    public async Task SelectModel_CancelTheQuestion_KeepsThePreviousProvider(bool withEscape)
    {
        await SeedAsync("openai", 3, TypedUrl, TypedKey, ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("OpenAI compatible");

        await SwitchProviderAsync("Team Proxy");
        var question = Page.Locator("#save-profile-dialog");
        await Expect(question).ToBeVisibleAsync();

        if (withEscape)
            await Page.Keyboard.PressAsync("Escape");
        else
            await question.Locator("#save-profile-cancel").ClickAsync();

        await Expect(question).ToBeHiddenAsync();
        await Expect(Page.Locator("#model-selector-dialog")).ToBeVisibleAsync();
        await ExpectSelectedAsync("model-provider-select", "OpenAI compatible");
        await Expect(Page.Locator("#model-selector-dialog .model-card").First).ToBeVisibleAsync();
        await Expect(Page.Locator("#model-provider-select")).ToBeEnabledAsync();
        await ExpectNothingSavedAsync();
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_SaveAsProfileWithoutAName_KeepsTheQuestionOpen()
    {
        await SeedAsync("openai", 3, TypedUrl, TypedKey, ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("OpenAI compatible");

        await SwitchProviderAsync("Team Proxy");
        var question = Page.Locator("#save-profile-dialog");
        await question.Locator("#save-profile-name").FillAsync("  ");
        await question.Locator("#save-profile-confirm").ClickAsync();

        await Expect(question).ToBeVisibleAsync();
        await ExpectNothingSavedAsync();
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_ProfileNotSaved_KeepsThePreviousProvider()
    {
        await SeedAsync("openai", 3, TypedUrl, TypedKey, ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("OpenAI compatible");
        await Page.EvaluateAsync("() => { window.__providersOverride.UpdateProvidersAsync = async () => false; }");

        await SwitchProviderAsync("Team Proxy");
        await Page.Locator("#save-profile-confirm").ClickAsync();

        await Expect(Page.Locator("#model-selector-dialog .error-placeholder")).ToBeVisibleAsync();
        await ExpectSelectedAsync("model-provider-select", "OpenAI compatible");
        await ExpectNothingSavedAsync();
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_SettingsWithoutProviderId_AskAboutTheTypedConnection()
    {
        await SeedAsync("openai", null, TypedUrl, TypedKey, ProvidersJsonWithSmallIds);
        await Page.Locator("#model-name").ClickAsync();
        await Expect(Page.Locator("#model-selector-dialog .model-card").First).ToBeVisibleAsync();

        await SwitchProviderAsync("Team Proxy");
        await Expect(Page.Locator("#save-profile-message")).ToContainTextAsync("OpenAI compatible");
        await Page.Locator("#save-profile-confirm").ClickAsync();
        await WaitForSavedSettingsAsync();

        AssertConnection(await ReadSavedAsync("__savedSettings"), "openai", 7, SharedUrl, SharedKey);
        var profile = (await ReadSavedAsync("__savedProviders")).GetProperty("providers")[1];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(profile.GetProperty("customBaseUrl").GetString(), Is.EqualTo(TypedUrl));
            Assert.That(profile.GetProperty("customApiKey").GetString(), Is.EqualTo(TypedKey));
        }
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_SettingsWithoutProviderId_SavedConnectionSwitchesWithoutAQuestion()
    {
        await SeedAsync("openai", null, SharedUrl, SharedKey, ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("Team Proxy");

        await SwitchProviderAsync("LM Studio");
        await WaitForSavedSettingsAsync();

        AssertConnection(await ReadSavedAsync("__savedSettings"), "lmstudio", 0, "http://localhost:1234", "");
        await Expect(Page.Locator("#save-profile-dialog")).ToBeHiddenAsync();
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_SaveAsProfileWithoutLastId_SkipsTheIdsInTheList()
    {
        await SeedAsync("openai", 3, TypedUrl, TypedKey, ProvidersJsonWithSmallIds.Replace("\"id\": 7,", "\"id\": 105,"));
        await OpenSelectModelAsync("OpenAI compatible");

        await SwitchProviderAsync("LM Studio");
        await Page.Locator("#save-profile-confirm").ClickAsync();
        await WaitForSavedSettingsAsync();

        var profiles = (await ReadSavedAsync("__savedProviders")).GetProperty("providers");
        Assert.That(profiles[1].GetProperty("id").GetInt32(), Is.EqualTo(106));
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_ProfilesCannotBeRead_DoesNotOverwriteThem()
    {
        await SeedAsync("openai", 3, TypedUrl, TypedKey, ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("OpenAI compatible");
        await Page.EvaluateAsync(@"() => {
            const read = window.__providersOverride.GetProvidersAsync;
            window.__providersOverride.GetProvidersAsync = async () => JSON.stringify({ ...JSON.parse(await read()), providers: [] });
        }");

        // The second attempt must not see the empty list of the first one as the real one.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await SwitchProviderAsync("LM Studio");
            await Page.Locator("#save-profile-confirm").ClickAsync();

            await Expect(Page.Locator("#model-selector-dialog .error-placeholder")).ToContainTextAsync("Failed to save the profile");
            await ExpectSelectedAsync("model-provider-select", "OpenAI compatible");
            await ExpectNothingSavedAsync();
        }
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_ProfileSavedButSettingsNot_NamesTheSettings()
    {
        await SeedAsync("openai", 3, TypedUrl, TypedKey, ProvidersJsonWithSmallIds);
        await OpenSelectModelAsync("OpenAI compatible");
        await Page.EvaluateAsync("() => { window.__settingsOverride.UpdateSettingsAsync = async () => false; }");

        await SwitchProviderAsync("Team Proxy");
        await Page.Locator("#save-profile-confirm").ClickAsync();

        await Expect(Page.Locator("#model-selector-dialog .error-placeholder")).ToContainTextAsync("Failed to save settings");
        await ExpectSelectedAsync("model-provider-select", "OpenAI compatible");
    }

    [TestCase("lmstudio", 0, "LM Studio", "http://192.168.1.10:1234", "LM Studio (192.168.1.10:1234)")]
    [TestCase("openai", 3, "OpenAI compatible", "https://typed.example.com/v1", "OpenAI compatible (typed.example.com)")]
    [TestCase("openai", 3, "OpenAI compatible", "https://api.groq.com/openai/v1", "Groq")]
    [Category("ProviderLookup")]
    public async Task SelectModel_Question_SuggestsTheProfileName(string type, int id, string provider, string baseUrl, string expectedName)
    {
        await SeedAsync(type, id, baseUrl, "", ProvidersJsonWithSmallIds.Replace(
            "\"providerTypes\": [", "\"providerTypes\": [ { \"key\": \"lmstudio\", \"displayName\": \"LM Studio (local)\" },"));
        await OpenSelectModelAsync(provider);

        await SwitchProviderAsync("Team Proxy");

        await Expect(Page.Locator("#save-profile-name")).ToHaveValueAsync(expectedName);
    }

    [Test]
    [Category("ProviderLookup")]
    public async Task SelectModel_Question_NumbersATakenName()
    {
        await SeedAsync("openai", 3, "https://api.groq.com/openai/", TypedKey, ProvidersJsonWithSmallIds.Replace("Team Proxy", "Groq"));
        await OpenSelectModelAsync("OpenAI compatible");

        await SwitchProviderAsync("LM Studio");

        await Expect(Page.Locator("#save-profile-name")).ToHaveValueAsync("Groq 2");
    }
}
