namespace LMLocal.Tests.E2E.AppTests;

/// <summary>Skills lines in the tools mode status tip.</summary>
[TestFixture]
public partial class SkillsStatusTests : AppTestBase
{
    private const string ToolsModeStatus = "#tools-mode-status";

    [GeneratedRegex(@"Skills \(2\): ui-design, add-setting")]
    private static partial Regex TwoSkillsRegex();

    [GeneratedRegex(@"Skills \(12\): skill-01, skill-02, skill-03, skill-04, skill-05, skill-06, skill-07, skill-08, skill-09, skill-10, …")]
    private static partial Regex TwelveSkillsRegex();

    [GeneratedRegex(@"Skills \(1\): ui-design \(large\)\nui-design: large, ~31k chars")]
    private static partial Regex LargeSkillRegex();

    [GeneratedRegex(@"Skipped \(2\):\nbroken: YAML error at line 3\nno-frontmatter: no frontmatter")]
    private static partial Regex SkippedRegex();

    [GeneratedRegex(@"Skipped \(6\):[\s\S]*see log")]
    private static partial Regex ManySkippedRegex();

    [GeneratedRegex(@"Skills: off")]
    private static partial Regex OffRegex();

    [GeneratedRegex(@"Skills: none found")]
    private static partial Regex NoneFoundRegex();

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_TipNamesTheSkillsAndTheirCount()
    {
        await GotoWithSkillsAsync(
            "JSON.stringify({ mode: 'auto', skills: [" +
            "{ name: 'ui-design', description: 'How UI is built here', folder: '.lmlocal/skills', size: 1200, large: false }," +
            "{ name: 'add-setting', description: 'How to add a setting', folder: '.lmlocal/skills', size: 900, large: false }" +
            "], skipped: [] })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", TwoSkillsRegex(), new() { Timeout = 5000 });
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_MoreThanTenSkills_TipShowsTenNamesAndAnEllipsis()
    {
        await GotoWithSkillsAsync(ManySkillsJson(12));

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", TwelveSkillsRegex(), new() { Timeout = 5000 });
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_LargeSkill_TipMarksItAndGivesItsSize()
    {
        await GotoWithSkillsAsync(
            "JSON.stringify({ mode: 'auto', skills: [" +
            "{ name: 'ui-design', description: 'How UI is built here', folder: '.lmlocal/skills', size: 31200, large: true }" +
            "], skipped: [] })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", LargeSkillRegex(), new() { Timeout = 5000 });
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_SkippedFolders_TipGivesEveryReason()
    {
        await GotoWithSkillsAsync(
            "JSON.stringify({ mode: 'auto', skills: [" +
            "{ name: 'ui-design', description: 'How UI is built here', folder: '.lmlocal/skills', size: 1200, large: false }" +
            "], skipped: [" +
            "{ name: 'broken', folder: '.lmlocal/skills/broken', reason: 'YAML error at line 3' }," +
            "{ name: 'no-frontmatter', folder: '.claude/skills/no-frontmatter', reason: 'no frontmatter' }" +
            "] })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", SkippedRegex(), new() { Timeout = 5000 });
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_ManySkippedFolders_TipSaysSeeLog()
    {
        await GotoWithSkillsAsync(
            "JSON.stringify({ mode: 'auto', skills: [" +
            "{ name: 'ui-design', description: 'How UI is built here', folder: '.lmlocal/skills', size: 1200, large: false }" +
            "], skipped: [" +
            string.Join(",", Enumerable.Range(1, 6).Select(i =>
                $"{{ name: 'skip-{i}', folder: '.lmlocal/skills/skip-{i}', reason: 'no frontmatter' }}")) +
            "] })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", ManySkippedRegex(), new() { Timeout = 5000 });
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_ModeOff_TipSaysOff()
    {
        await GotoWithSkillsAsync("JSON.stringify({ mode: 'off', skills: [], skipped: [] })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", OffRegex(), new() { Timeout = 5000 });
    }

    [Test]
    [Category("StatusBar")]
    public async Task AfterARequest_NoSkillsFound_TipSaysNoneFound()
    {
        await GotoWithSkillsAsync("JSON.stringify({ mode: 'auto', skills: [], skipped: [] })");

        await SendAsync();

        await Expect(Page.Locator(ToolsModeStatus))
            .ToHaveAttributeAsync("data-tooltip", NoneFoundRegex(), new() { Timeout = 5000 });
    }

    /// <summary>Opens the page with a mock host that returns the given skills JSON.</summary>
    private async Task GotoWithSkillsAsync(string skillsExpression)
    {
        await GotoWithMockAsync("webview-mock-streaming.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "() => { window.__hostOverride = Object.assign({}, window.__hostOverride, {" +
            "  GetSkillsInfoAsync: async () => " + skillsExpression +
            "}); }");
    }

    private async Task SendAsync()
    {
        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
    }

    /// <summary>JSON of a catalog with the given number of skills.</summary>
    private static string ManySkillsJson(int count)
    {
        string skills = string.Join(",", Enumerable.Range(1, count).Select(i =>
            $"{{ name: 'skill-{i:00}', description: 'Skill {i}', folder: '.lmlocal/skills', size: 1000, large: false }}"));

        return "JSON.stringify({ mode: 'auto', skills: [" + skills + "], skipped: [] })";
    }
}
