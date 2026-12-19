using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ModelsList;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.WebView.Controllers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>
    /// The bridge must pass the context length through as it came: a non-positive value means the window is unknown, not 16384.
    /// </summary>
    [TestFixture]
    public class ModelsControllerTests
    {
        private ActiveModelContext _active;
        private ModelsController _controller;

        [SetUp]
        public void SetUp()
        {
            _active = new ActiveModelContext();
            _controller = new ModelsController(
                new Mock<ISettingsManager>().Object,
                new Mock<IModelsListService>().Object,
                _active);
        }

        [TestCase(0)]
        [TestCase(-1)]
        public async Task SetActiveModel_NonPositiveContext_StoresUnknown(int contextLength)
        {
            bool result = await _controller.SetActiveModelAsync("model-a", contextLength);

            Assert.That(result, Is.True);
            Assert.That(_active.CurrentModelId, Is.EqualTo("model-a"));
            Assert.That(_active.MaxContextLength, Is.EqualTo(0));
        }

        [Test]
        public async Task SetActiveModel_PositiveContext_IsStored()
        {
            bool result = await _controller.SetActiveModelAsync("model-a", 8192);

            Assert.That(result, Is.True);
            Assert.That(_active.MaxContextLength, Is.EqualTo(8192));
        }

        [Test]
        public async Task SetActiveModel_EmptyModelId_ReturnsFalseAndLeavesContextUnchanged()
        {
            _active.SetActiveModel("existing", 8192);

            bool result = await _controller.SetActiveModelAsync(" ", 4096);

            Assert.That(result, Is.False);
            Assert.That(_active.CurrentModelId, Is.EqualTo("existing"));
            Assert.That(_active.MaxContextLength, Is.EqualTo(8192));
        }
    }
}
