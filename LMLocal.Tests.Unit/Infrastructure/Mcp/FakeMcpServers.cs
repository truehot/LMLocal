using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Tests.Unit.Infrastructure.Mcp
{
    /// <summary>
    /// MCP servers answered in memory at the HTTP level, so the real client and tool manager run without a network. A server
    /// named <c>docs</c> lives at <c>https://docs.test/mcp</c>, and its tool <c>search</c> is described as <c>search on docs</c>.
    /// </summary>
    internal sealed class FakeMcpServers : IHttpClientWrapper
    {
        private readonly object _lock = new object();
        private readonly Dictionary<string, string[]> _tools = new Dictionary<string, string[]>();
        private readonly Dictionary<string, string> _failures = new Dictionary<string, string>();
        private readonly List<string> _requests = new List<string>();
        private readonly List<FakeMcpCall> _calls = new List<FakeMcpCall>();

        /// <summary>Text the next tool calls fail with; null when they succeed.</summary>
        public string ToolError { get; set; }

        /// <summary>Every request as <c>server method</c>; the end of a session is <c>server DELETE</c>.</summary>
        public IReadOnlyList<string> Requests
        {
            get { lock (_lock) { return _requests.ToArray(); } }
        }

        /// <summary>The <c>tools/call</c> requests in the order they came.</summary>
        public IReadOnlyList<FakeMcpCall> Calls
        {
            get { lock (_lock) { return _calls.ToArray(); } }
        }

        public FakeMcpServers Add(string server, params string[] tools)
        {
            _tools[server] = tools;
            return this;
        }

        /// <summary>Makes one method of a server, such as <c>initialize</c>, answer with HTTP 500.</summary>
        public FakeMcpServers Fail(string server, string method)
        {
            _failures[server] = method;
            return this;
        }

        public static string DescriptionOf(string server, string tool)
        {
            return tool + " on " + server;
        }

        public static McpConfigFile Config(params JProperty[] servers)
        {
            return new McpConfigFile
            {
                EnableMcp = true,
                McpApprovalMode = ToolApprovalModes.Ask,
                McpServersJson = new JObject(new JProperty("mcpServers", new JObject(servers))).ToString()
            };
        }

        /// <summary>One server of the configuration; a permission is written as <c>tool=disable</c>.</summary>
        public static JProperty Server(string name, params string[] permissions)
        {
            return new JProperty(name, new JObject(
                new JProperty("type", "http"),
                new JProperty("url", "https://" + name + ".test/mcp"),
                new JProperty("permissions", new JObject(permissions.Select(p => new JProperty(p.Split('=')[0], p.Split('=')[1]))))));
        }

        public static JProperty DisabledServer(string name)
        {
            JProperty server = Server(name);
            server.Value["disabled"] = true;
            return server;
        }

        public async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead,
            CancellationToken cancellationToken = default)
        {
            string server = request.RequestUri.Host.Split('.')[0];

            if (request.Method == HttpMethod.Delete)
            {
                Record(server, "DELETE");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            JObject message = JObject.Parse(await request.Content.ReadAsStringAsync().ConfigureAwait(false));
            string method = (string)message["method"];
            Record(server, method);

            if (!_tools.ContainsKey(server) || (_failures.TryGetValue(server, out string failing) && failing == method))
                return Json(HttpStatusCode.InternalServerError, new JObject(new JProperty("error", server + " is down")));

            switch (method)
            {
                case "initialize":
                    HttpResponseMessage started = Answer(message, new JObject());
                    started.Headers.Add("Mcp-Session-Id", "session-" + server);
                    return started;

                case "tools/list":
                    return Answer(message, new JObject(new JProperty("tools", new JArray(_tools[server].Select(t => ToolJson(server, t))))));

                case "tools/call":
                    return Answer(message, Call(server, (JObject)message["params"]));

                default:
                    return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
        }

        public void Dispose()
        {
        }

        private JObject Call(string server, JObject parameters)
        {
            string tool = (string)parameters["name"];

            lock (_lock)
                _calls.Add(new FakeMcpCall(server, tool, (JObject)parameters["arguments"]));

            return new JObject(
                new JProperty("content", new JArray(new JObject(
                    new JProperty("type", "text"),
                    new JProperty("text", ToolError ?? "answer of " + DescriptionOf(server, tool))))),
                new JProperty("isError", ToolError != null));
        }

        private void Record(string server, string method)
        {
            lock (_lock)
                _requests.Add(server + " " + method);
        }

        private static JObject ToolJson(string server, string tool)
        {
            return new JObject(
                new JProperty("name", tool),
                new JProperty("description", DescriptionOf(server, tool)),
                new JProperty("inputSchema", JObject.Parse(
                    "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\",\"description\":\"What to find\"}},\"required\":[\"query\"]}")));
        }

        private static HttpResponseMessage Answer(JObject request, JObject result)
        {
            return Json(HttpStatusCode.OK, new JObject(
                new JProperty("jsonrpc", "2.0"),
                new JProperty("id", request["id"]),
                new JProperty("result", result)));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, JObject body)
        {
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json")
            };
        }
    }

    /// <summary>One <c>tools/call</c> request as the server received it.</summary>
    internal sealed class FakeMcpCall
    {
        public FakeMcpCall(string server, string tool, JObject arguments)
        {
            Server = server;
            Tool = tool;
            Arguments = arguments;
        }

        public string Server { get; }

        public string Tool { get; }

        public JObject Arguments { get; }
    }
}
