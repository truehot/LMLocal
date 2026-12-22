namespace LMLocal.Tests.E2E.AppTests;

/// <summary>
/// Renders Markdown through the real Marked web worker and puts the produced HTML into the DOM, then checks that raw
/// HTML and images stay text and that only absolute http(s) links reach the document.
/// </summary>
[TestFixture]
public class MarkdownSecurityTests : AppTestBase
{
    private const string HostId = "security-test-host";
    private const string HostSelector = "#" + HostId;

    /// <summary>
    /// Parses <paramref name="markdown"/> steps with the real worker and assigns every intermediate result to a host element,
    /// so a partially streamed answer is checked as well as the final one.
    /// </summary>
    private async Task MountMarkdownAsync(params string[] markdownSteps)
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"async ({ hostId, steps }) => {
            const { MarkedWorkerClient } = await import('/js/workers/marked/marked.worker.client.js');

            const host = document.createElement('div');
            host.id = hostId;
            document.body.appendChild(host);

            const client = new MarkedWorkerClient();
            client.start();
            try {
                for (const markdown of steps) {
                    host.innerHTML = await client.parse(markdown);
                }
            } finally {
                client.stop();
            }
        }", new { hostId = HostId, steps = markdownSteps });
    }

    private Task<int> CountAsync(string selector) => Page.Locator(selector).CountAsync();

    private Task<bool> IsUndefinedAsync(string globalName) =>
        Page.EvaluateAsync<bool>($"() => typeof {globalName} === 'undefined'");

    [Test]
    [Category("Security")]
    public async Task RawHtml_BlockAndInlineTags_AreRenderedAsTextWithoutElements()
    {
        await MountMarkdownAsync(
            "<img src=x onerror=\"window.__xssBlock=1\">\n\nand inline <b onclick=\"window.__xssInline=1\">bold</b> text");

        string text = await Page.Locator(HostSelector).InnerTextAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(text, Does.Contain("<img src=x"), "the escaped tag must stay visible as text");
            Assert.That(await CountAsync($"{HostSelector} img"), Is.Zero, "a raw <img> must not create an element");
            Assert.That(await CountAsync($"{HostSelector} b"), Is.Zero, "a raw <b> must not create an element");
            Assert.That(await IsUndefinedAsync("window.__xssBlock"), Is.True, "the img error handler must never run");
            Assert.That(await IsUndefinedAsync("window.__xssInline"), Is.True, "the b click handler must never run");
        }
    }

    [Test]
    [Category("Security")]
    public async Task RawHtml_SvgAndScript_AreRenderedAsTextWithoutElements()
    {
        await MountMarkdownAsync(
            "<svg onload=\"window.__xssSvg=1\"></svg>\n\n<script>window.__xssScript=1</script>");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await CountAsync($"{HostSelector} svg"), Is.Zero, "a raw <svg> must not create an element");
            Assert.That(await CountAsync($"{HostSelector} script"), Is.Zero, "a raw <script> must not create an element");
            Assert.That(await IsUndefinedAsync("window.__xssSvg"), Is.True);
            Assert.That(await IsUndefinedAsync("window.__xssScript"), Is.True);
        }
    }

    [TestCase("code")]
    [TestCase("kbd")]
    [TestCase("pre")]
    [TestCase("script")]
    [Category("Security")]
    public async Task RawHtml_MalformedTagAfterRawTextTag_IsRenderedAsTextWithoutElements(string tag)
    {
        // Marked leaves text after these inline tags unescaped, and browsers accept a slash instead of a space in a tag.
        await MountMarkdownAsync($"text <{tag}><img/src=x onerror=\"window.__xssRaw=1\">");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await CountAsync($"{HostSelector} img"), Is.Zero);
            Assert.That(await Page.Locator(HostSelector).InnerTextAsync(), Does.Contain("<img/src=x"));
        }
    }

    [Test]
    [Category("Security")]
    public async Task RawHtml_PartialTagThenCompleted_StaysTextAtEveryStep()
    {
        // First step is an unterminated tag, exactly what a streamed answer produces mid-tag.
        await MountMarkdownAsync(
            "<img src=x onerror=\"window.__xssSplit=1\"",
            "<img src=x onerror=\"window.__xssSplit=1\">");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await CountAsync($"{HostSelector} img"), Is.Zero);
            Assert.That(await IsUndefinedAsync("window.__xssSplit"), Is.True);
            Assert.That(await Page.Locator(HostSelector).InnerTextAsync(), Does.Contain("<img src=x"));
        }
    }

    [Test]
    [Category("Security")]
    public async Task RawHtmlBlockOnly_StaysVisibleThroughTheStreamingRenderer()
    {
        await GotoWithMockAsync("webview-mock.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        // The chat streams every answer through the block-tail renderer, which only keeps element children.
        string text = await Page.EvaluateAsync<string>(@"async (markdown) => {
            const { MarkedWorkerClient } = await import('/js/workers/marked/marked.worker.client.js');
            const { createStreamingRenderer, StreamingMode } = await import('/js/streaming/streaming.renderer.js');

            const container = document.createElement('div');
            document.body.appendChild(container);

            const client = new MarkedWorkerClient();
            client.start();
            const html = await client.parse(markdown);
            client.stop();

            const renderer = createStreamingRenderer({ mode: StreamingMode.BLOCK_TAIL, onUpdate: () => {} });
            renderer.start(container);
            renderer.write(markdown, html);
            renderer.stop();

            const result = container.innerText;
            container.remove();
            return result;
        }", "<img src=x onerror=\"window.__xssBlock=1\">");

        Assert.That(text, Does.Contain("<img src=x"), "a raw HTML block must stay visible in the streamed answer");
    }

    [Test]
    [Category("Security")]
    public async Task SafeLink_KeepsHrefTitleAndFormattedLabel()
    {
        await MountMarkdownAsync("[**Example** & more](https://example.com/a?x=1&y=2 \"T\")");

        var link = Page.Locator($"{HostSelector} a");
        await Expect(link).ToHaveCountAsync(1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await link.GetAttributeAsync("href"), Is.EqualTo("https://example.com/a?x=1&y=2"));
            Assert.That(await link.GetAttributeAsync("title"), Is.EqualTo("T"));
            Assert.That(await link.InnerTextAsync(), Is.EqualTo("Example & more"));
            Assert.That(await link.Locator("strong").CountAsync(), Is.EqualTo(1), "inline formatting inside the label must survive");
        }
    }

    [TestCase("javascript:alert(1)")]
    [TestCase("JaVaScRiPt:alert(1)")]
    [TestCase("vbscript:msgbox(1)")]
    [TestCase("data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==")]
    [TestCase("file:///C:/Windows/win.ini")]
    [TestCase("/relative/path.md")]
    [TestCase("//example.com/protocol-relative")]
    [TestCase("&#106;avascript:alert(1)")]
    [TestCase("https:example.com")]
    [Category("Security")]
    public async Task UnsafeLink_IsRenderedAsPlainTextWithoutAnchor(string url)
    {
        await MountMarkdownAsync($"[click me]({url})");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await CountAsync($"{HostSelector} a"), Is.Zero, $"'{url}' must not become a link");
            Assert.That(await Page.Locator(HostSelector).InnerTextAsync(), Does.Contain("click me"));
        }
    }

    [Test]
    [Category("Security")]
    public async Task Autolink_WithHttpsScheme_StaysAnAnchor()
    {
        await MountMarkdownAsync("visit https://example.org/page please");

        var link = Page.Locator($"{HostSelector} a");
        await Expect(link).ToHaveCountAsync(1);
        Assert.That(await link.GetAttributeAsync("href"), Is.EqualTo("https://example.org/page"));
    }

    [Test]
    [Category("Security")]
    public async Task Image_IsRenderedAsTextAndLoadsNothing()
    {
        var requestedUrls = new List<string>();
        Page.Request += (_, request) => requestedUrls.Add(request.Url);

        await MountMarkdownAsync("first ![tracker](https://images.invalid/track.png) then ![js](javascript:alert(1))");

        string text = await Page.Locator(HostSelector).InnerTextAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await CountAsync($"{HostSelector} img"), Is.Zero, "an image must not create an element");
            Assert.That(text, Does.Contain("![tracker](https://images.invalid/track.png)"));
            Assert.That(text, Does.Contain("![js](javascript:alert(1))"));
            Assert.That(requestedUrls.Any(url => url.Contains("images.invalid")), Is.False, "an image must not be requested");
        }
    }

    [Test]
    [Category("Security")]
    public async Task AttachedFile_ContentWithFourBackticks_GetsLongerFence()
    {
        await GotoWithMockAsync("webview-mock.js");

        string markdown = await Page.EvaluateAsync<string>(@"async (content) => {
            const { wrapAsCodeFence } = await import('/js/lib/file.fence.js');
            return wrapAsCodeFence('a.md', content);
        }", "````\ncode");

        Assert.That(markdown, Is.EqualTo("\n`````markdown\n# file: a.md\n````\ncode\n`````\n"));
    }

    [Test]
    [Category("Security")]
    public async Task CodeFenceAndFileLink_StillRender()
    {
        await MountMarkdownAsync("See `src\\app.js:12` for details.\n\n```js\nconst x = 1;\n```");

        await Expect(Page.Locator($"{HostSelector} code.file-link")).ToHaveTextAsync("src\\app.js:12");
        await Expect(Page.Locator($"{HostSelector} pre code")).ToContainTextAsync("const x = 1;");
    }
}
