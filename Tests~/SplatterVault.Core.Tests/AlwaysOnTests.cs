using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SplatterVault.Core.Tests
{
    /// <summary>AlwaysOn.ReportPlayerCount (Runtime/AlwaysOn.cs): the player count file of an always-on server.</summary>
    [TestClass]
    public class AlwaysOnTests
    {
        private string dir;
        private string saved;

        [TestInitialize]
        public void Setup()
        {
            saved = Environment.GetEnvironmentVariable("SV_STATUS_FILE");
            dir = Path.Combine(Path.GetTempPath(), "sv-status-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            Environment.SetEnvironmentVariable("SV_STATUS_FILE", saved);
            Directory.Delete(dir, true);
        }

        [TestMethod]
        public void WritesPlayersAndTime_LeavesNoTempFile()
        {
            string file = Path.Combine(dir, "status.json");
            Environment.SetEnvironmentVariable("SV_STATUS_FILE", file);
            AlwaysOn.ReportPlayerCount(7);
            StringAssert.StartsWith(File.ReadAllText(file), "{\"players\":7,\"at\":\"");
            AlwaysOn.ReportPlayerCount(0);
            StringAssert.StartsWith(File.ReadAllText(file), "{\"players\":0,");
            Assert.AreEqual(1, Directory.GetFileSystemEntries(dir).Length);
        }

        [TestMethod]
        public void DoesNothingWhenUnset()
        {
            Environment.SetEnvironmentVariable("SV_STATUS_FILE", null);
            AlwaysOn.ReportPlayerCount(3);
            Assert.AreEqual(0, Directory.GetFileSystemEntries(dir).Length);
        }

        [TestMethod]
        public void RefusesCountsOutsideRange_EvenWhenUnset()
        {
            Environment.SetEnvironmentVariable("SV_STATUS_FILE", null);
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => AlwaysOn.ReportPlayerCount(-1));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => AlwaysOn.ReportPlayerCount(100001));
            AlwaysOn.ReportPlayerCount(100000);
        }

        [TestMethod]
        public void SwallowsFileSystemErrors()
        {
            Environment.SetEnvironmentVariable("SV_STATUS_FILE", Path.Combine(dir, "missing", "status.json"));
            AlwaysOn.ReportPlayerCount(2);
            Environment.SetEnvironmentVariable("SV_STATUS_FILE", dir); // a directory
            AlwaysOn.ReportPlayerCount(2);
        }
    }
}
