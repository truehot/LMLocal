using System;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>When the wait for a CMake build may end early because configuring has failed.</summary>
    [TestFixture]
    public class CMakeConfigureFailureWatchTests
    {
        private const string Folder = @"D:\Work\App";
        private const string Ending = "1> [CMake] -- Configuring incomplete, errors occurred!\r\n";

        [Test]
        public void IsSettled_SameFailure_OnlyAfterTheSettleTime()
        {
            var watch = new CMakeConfigureFailureWatch(Folder, Folder);
            string text = ErrorAt("D:/Work/App/CMakeLists.txt") + Ending;

            Assert.That(watch.IsSettled(text, Seconds(1)), Is.False);
            Assert.That(watch.IsSettled(text, Seconds(3.9)), Is.False);
            Assert.That(watch.IsSettled(text, Seconds(4)), Is.True);
        }

        [Test]
        public void IsSettled_OldErrorIsClearedAfterAFix_NeverSettles()
        {
            var watch = new CMakeConfigureFailureWatch(Folder, Folder);

            Assert.That(watch.IsSettled(ErrorAt("D:/Work/App/CMakeLists.txt") + Ending, Seconds(0)), Is.False);
            Assert.That(watch.IsSettled(string.Empty, Seconds(0.25)), Is.False);
            Assert.That(watch.IsSettled("1> CMake generation started", Seconds(5)), Is.False);
            Assert.That(watch.IsSettled("1> CMake generation started", Seconds(20)), Is.False);
        }

        [Test]
        public void IsSettled_TheSameErrorAfterANewRun_CountsFromTheNewRun()
        {
            var watch = new CMakeConfigureFailureWatch(Folder, Folder);
            string text = ErrorAt("D:/Work/App/CMakeLists.txt") + Ending;

            watch.IsSettled(text, Seconds(0));
            watch.IsSettled(null, Seconds(2));

            Assert.That(watch.IsSettled(text, Seconds(3)), Is.False);
            Assert.That(watch.IsSettled(text, Seconds(5)), Is.False);
            Assert.That(watch.IsSettled(text, Seconds(6)), Is.True);
        }

        [Test]
        public void IsSettled_ChangedText_StartsOver()
        {
            var watch = new CMakeConfigureFailureWatch(Folder, Folder);
            string text = ErrorAt("D:/Work/App/CMakeLists.txt") + Ending;

            watch.IsSettled(text, Seconds(0));

            Assert.That(watch.IsSettled(text + "2> CMake generation started", Seconds(4)), Is.False);
            Assert.That(watch.IsSettled(text + "2> CMake generation started", Seconds(7)), Is.True);
        }

        [Test]
        public void IsSettled_ErrorOfARunThatStillGoesOn_NeverSettles()
        {
            Assert.That(SettlesOn(ErrorAt("D:/Work/App/CMakeLists.txt"), Folder), Is.False);
        }

        [TestCase("D:/Work/App/native/CMakeLists.txt", true)]
        [TestCase("D:/Work/App/native/cmake/tools.cmake", true)]
        [TestCase("C:/Program Files/CMake/share/cmake-3.31/Modules/FindPackageHandleStandardArgs.cmake", true)]
        [TestCase("D:/Work/App/second/CMakeLists.txt", false)]
        [TestCase("D:/Work/App/native2/CMakeLists.txt", false)]
        public void IsSettled_NestedProject_IgnoresTheErrorOfAnotherProject(string file, bool expected)
        {
            Assert.That(SettlesOn(ErrorAt(file) + Ending, @"D:\Work\App\native"), Is.EqualTo(expected));
        }

        [Test]
        public void IsSettled_FailedGenerateStep_Settles()
        {
            string text =
                "1> [CMake] CMake Error in D:/Work/App/CMakeLists.txt:\r\n" +
                "1> [CMake]   Target \"a\" INTERFACE_INCLUDE_DIRECTORIES property contains path:\r\n" +
                "1> [CMake] CMake Generate step failed.  Build files cannot be regenerated correctly.\r\n";

            Assert.That(SettlesOn(text, Folder), Is.True);
        }

        [Test]
        public void IsSettled_ErrorTextBelowABareHeader_Settles()
        {
            string text =
                "1> [CMake] CMake Error:\r\n" +
                "1> [CMake]   Running\r\n" +
                "1> [CMake]    ninja: error: build.ninja:127: bad $-escape (literal $ must be written as $$)\r\n" +
                "1> [CMake] CMake Generate step failed.  Build files cannot be regenerated correctly.\r\n";

            Assert.That(SettlesOn(text, Folder), Is.True);
        }

        private static bool SettlesOn(string text, string projectDirectory)
        {
            var watch = new CMakeConfigureFailureWatch(Folder, projectDirectory);
            watch.IsSettled(text, Seconds(0));
            return watch.IsSettled(text, Seconds(10));
        }

        private static string ErrorAt(string file)
        {
            return "1> [CMake] CMake Error at " + file + ":12 (no_such_command):\r\n" +
                   "1> [CMake]   Unknown CMake command \"no_such_command\".\r\n";
        }

        private static TimeSpan Seconds(double value)
        {
            return TimeSpan.FromSeconds(value);
        }
    }
}
