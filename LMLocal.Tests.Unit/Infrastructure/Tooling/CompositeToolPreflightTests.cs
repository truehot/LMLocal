using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.Tooling.Scripts;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>The check before the card of every tool goes to the source that knows the tool: scripts first, commands next, and a tool of neither is not checked at all.</summary>
    [TestFixture]
    public class CompositeToolPreflightTests
    {
        [Test]
        public async Task ScriptCall_IsAnsweredByTheScriptCheck()
        {
            var scripts = new Mock<IToolPreflight>();
            var commands = new Mock<IToolPreflight>();
            scripts
                .Setup(p => p.CheckAsync("csharp_script", "{}", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "Console.WriteLine(1);" });

            var composite = new CompositeToolPreflight(scripts.Object, commands.Object);
            ToolPreflightResult result = await composite.CheckAsync("csharp_script", "{}", CancellationToken.None);

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Code, Is.EqualTo("Console.WriteLine(1);"));
            commands.Verify(p => p.CheckAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task CommandCall_IsAnsweredByTheCommandCheck()
        {
            var scripts = new Mock<IToolPreflight>();
            scripts
                .Setup(p => p.CheckAsync("run_command", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ToolPreflightResult)null);
            var commands = new Mock<IToolPreflight>();
            commands
                .Setup(p => p.CheckAsync("run_command", "{}", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolPreflightResult { Code = "dotnet build" });

            var composite = new CompositeToolPreflight(scripts.Object, commands.Object);
            ToolPreflightResult result = await composite.CheckAsync("run_command", "{}", CancellationToken.None);

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Code, Is.EqualTo("dotnet build"));
            scripts.Verify(p => p.CheckAsync("run_command", "{}", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task OtherTool_IsNotChecked()
        {
            var scripts = new Mock<IToolPreflight>();
            scripts
                .Setup(p => p.CheckAsync("read_file_lines", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ToolPreflightResult)null);
            var commands = new Mock<IToolPreflight>();
            commands
                .Setup(p => p.CheckAsync("read_file_lines", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ToolPreflightResult)null);

            var composite = new CompositeToolPreflight(scripts.Object, commands.Object);

            Assert.That(await composite.CheckAsync("read_file_lines", "{}", CancellationToken.None), Is.Null);
        }
    }
}
