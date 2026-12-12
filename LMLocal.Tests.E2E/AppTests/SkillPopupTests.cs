namespace LMLocal.Tests.E2E.AppTests;

/// <summary>The "/" list of skills above the input field.</summary>
[TestFixture]
public partial class SkillPopupTests : AppTestBase
{
    private const string UserInput = "#userInput";
    private const string Popup = ".skill-popup";
    private const string Items = ".skill-popup-item";
    private const string UserMessages = "#chat-container .message.user-message";

    private const string TwoSkills =
        "JSON.stringify({ mode: 'auto', skills: [" +
        "{ name: 'ui-design', description: 'How UI is built here', folder: '.lmlocal/skills', size: 1200, large: false }," +
        "{ name: 'add-setting', description: 'How to add a setting', folder: '.lmlocal/skills', size: 900, large: false }" +
        "], skipped: [] })";

    [GeneratedRegex(@"\bactive\b")]
    private static partial Regex ActiveClassRegex();

    [Test]
    [Category("Skills")]
    public async Task SlashInAnEmptyField_ShowsNameAndDescription()
    {
        await GotoWithSkillsAsync(TwoSkills);

        await Page.Locator(UserInput).FillAsync("/");

        var items = Page.Locator(Items);
        await Expect(items).ToHaveCountAsync(2, new() { Timeout = 5000 });
        await Expect(items.First.Locator(".skill-popup-name")).ToHaveTextAsync("/ui-design");
        await Expect(items.First.Locator(".skill-popup-description")).ToHaveTextAsync("How UI is built here");
    }

    [Test]
    [Category("Skills")]
    public async Task TypingAfterTheSlash_FiltersByNamePrefix()
    {
        await GotoWithSkillsAsync(TwoSkills);

        await Page.Locator(UserInput).FillAsync("/");
        await Expect(Page.Locator(Items)).ToHaveCountAsync(2, new() { Timeout = 5000 });

        await Page.Locator(UserInput).FillAsync("/ad");

        var items = Page.Locator(Items);
        await Expect(items).ToHaveCountAsync(1);
        await Expect(items.First.Locator(".skill-popup-name")).ToHaveTextAsync("/add-setting");
    }

    [Test]
    [Category("Skills")]
    public async Task Arrows_MoveTheSelectionAndWrapOverTheEdge()
    {
        await GotoWithSkillsAsync(TwoSkills);

        var input = Page.Locator(UserInput);
        var items = Page.Locator(Items);

        await input.FillAsync("/");
        await Expect(items).ToHaveCountAsync(2, new() { Timeout = 5000 });
        await Expect(items.Nth(0)).ToHaveClassAsync(ActiveClassRegex());

        await input.PressAsync("ArrowDown");
        await Expect(items.Nth(1)).ToHaveClassAsync(ActiveClassRegex());

        await input.PressAsync("ArrowDown");
        await Expect(items.Nth(0)).ToHaveClassAsync(ActiveClassRegex());

        await input.PressAsync("ArrowUp");
        await Expect(items.Nth(1)).ToHaveClassAsync(ActiveClassRegex());
    }

    [Test]
    [Category("Skills")]
    public async Task Enter_PutsTheNameIntoTheFieldAndDoesNotSend()
    {
        await GotoWithSkillsAsync(TwoSkills);

        var input = Page.Locator(UserInput);

        await input.FillAsync("/ui");
        await Expect(Page.Locator(Items)).ToHaveCountAsync(1, new() { Timeout = 5000 });

        await input.PressAsync("Enter");

        await Expect(input).ToHaveValueAsync("/ui-design ");
        await Expect(Page.Locator(Popup)).ToBeHiddenAsync();
        await Expect(Page.Locator(UserMessages)).ToHaveCountAsync(0);
    }

    [Test]
    [Category("Skills")]
    public async Task Tab_PutsTheNameIntoTheFieldAndDoesNotSend()
    {
        await GotoWithSkillsAsync(TwoSkills);

        var input = Page.Locator(UserInput);

        await input.FillAsync("/ad");
        await Expect(Page.Locator(Items)).ToHaveCountAsync(1, new() { Timeout = 5000 });

        await input.PressAsync("Tab");

        await Expect(input).ToHaveValueAsync("/add-setting ");
        await Expect(Page.Locator(Popup)).ToBeHiddenAsync();
        await Expect(Page.Locator(UserMessages)).ToHaveCountAsync(0);
    }

    [Test]
    [Category("Skills")]
    public async Task Escape_ClosesTheList()
    {
        await GotoWithSkillsAsync(TwoSkills);

        var input = Page.Locator(UserInput);

        await input.FillAsync("/");
        await Expect(Page.Locator(Items)).ToHaveCountAsync(2, new() { Timeout = 5000 });

        await input.PressAsync("Escape");

        await Expect(Page.Locator(Popup)).ToBeHiddenAsync();
        await Expect(input).ToHaveValueAsync("/");
    }

    [Test]
    [Category("Skills")]
    public async Task SpaceAfterTheName_ClosesTheList()
    {
        await GotoWithSkillsAsync(TwoSkills);

        var input = Page.Locator(UserInput);

        await input.FillAsync("/");
        await Expect(Page.Locator(Items)).ToHaveCountAsync(2, new() { Timeout = 5000 });

        await input.FillAsync("/ui-design ");

        await Expect(Page.Locator(Popup)).ToBeHiddenAsync();
    }

    [Test]
    [Category("Skills")]
    public async Task ClickOnARow_PutsTheNameIntoTheField()
    {
        await GotoWithSkillsAsync(TwoSkills);

        var input = Page.Locator(UserInput);
        var items = Page.Locator(Items);

        await input.FillAsync("/add");
        await Expect(items).ToHaveCountAsync(1, new() { Timeout = 5000 });

        await items.First.ClickAsync();

        await Expect(input).ToHaveValueAsync("/add-setting ");
        await Expect(Page.Locator(Popup)).ToBeHiddenAsync();
    }

    [Test]
    [Category("Skills")]
    public async Task SlashNotAtTheStart_DoesNotOpenTheList()
    {
        await GotoWithSkillsAsync(TwoSkills);

        await Page.Locator(UserInput).FillAsync("run /ui");

        await Expect(Page.Locator(Popup)).ToBeHiddenAsync();
        await Expect(Page.Locator(Items)).ToHaveCountAsync(0);
    }

    [Test]
    [Category("Skills")]
    public async Task UnknownPrefix_LeavesNoRows()
    {
        await GotoWithSkillsAsync(TwoSkills);

        var input = Page.Locator(UserInput);
        var items = Page.Locator(Items);

        await input.FillAsync("/");
        await Expect(items).ToHaveCountAsync(2, new() { Timeout = 5000 });

        await input.FillAsync("/zz");

        await Expect(Page.Locator(Popup)).ToBeHiddenAsync();
    }

    [Test]
    [Category("Skills")]
    public async Task ManySkills_TheListScrollsAndTheLastRowIsReached()
    {
        await GotoWithSkillsAsync(ManySkillsJson(32));

        var input = Page.Locator(UserInput);
        var popup = Page.Locator(Popup);
        var items = Page.Locator(Items);

        await input.FillAsync("/");
        await Expect(items).ToHaveCountAsync(32, new() { Timeout = 5000 });

        double maxHeight = await popup.EvaluateAsync<double>("el => parseFloat(getComputedStyle(el).maxHeight)");
        Assert.That(maxHeight, Is.EqualTo(260));

        double cap = await popup.EvaluateAsync<double>(
            "el => { const style = getComputedStyle(el);" +
            " return parseFloat(style.maxHeight) + parseFloat(style.paddingTop) + parseFloat(style.paddingBottom)" +
            " + parseFloat(style.borderTopWidth) + parseFloat(style.borderBottomWidth); }");
        double height = await popup.EvaluateAsync<double>("el => el.getBoundingClientRect().height");
        Assert.That(height, Is.LessThanOrEqualTo(cap + 1));

        bool scrolls = await popup.EvaluateAsync<bool>("el => el.scrollHeight > el.clientHeight + 1");
        Assert.That(scrolls, Is.True);

        for (int i = 0; i < 31; i++) await input.PressAsync("ArrowDown");

        await Expect(items.Last).ToHaveClassAsync(ActiveClassRegex());

        bool lastRowIsVisible = await items.Last.EvaluateAsync<bool>(
            "el => { const list = el.closest('.skill-popup').getBoundingClientRect();" +
            " const row = el.getBoundingClientRect();" +
            " return row.top >= list.top - 1 && row.bottom <= list.bottom + 1; }");
        Assert.That(lastRowIsVisible, Is.True);
    }

    /// <summary>Opens the page with a mock host that returns the given skills JSON.</summary>
    private async Task GotoWithSkillsAsync(string skillsExpression)
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 5000 });

        await Page.EvaluateAsync(
            "() => { window.__hostOverride = Object.assign({}, window.__hostOverride, {" +
            "  GetSkillsInfoAsync: async () => " + skillsExpression +
            "}); }");
    }

    /// <summary>JSON of a catalog with the given number of skills, enough rows to scroll the list.</summary>
    private static string ManySkillsJson(int count)
    {
        string skills = string.Join(",", Enumerable.Range(1, count).Select(i =>
            $"{{ name: 'skill-{i:00}', description: 'Skill {i}', folder: '.lmlocal/skills', size: 1000, large: false }}"));

        return "JSON.stringify({ mode: 'auto', skills: [" + skills + "], skipped: [] })";
    }
}
