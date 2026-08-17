using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    public class AddInManifestIdentityTests
    {
        private static readonly IReadOnlyDictionary<string, string> ApplicationIds =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["RvtMcp.R22.addin"] = "ee3a01ad-2e01-4a8d-825e-3b24d56075d5",
                ["RvtMcp.R23.addin"] = "43bec7a5-3c7d-4547-9b4a-80b7914d6258",
                ["RvtMcp.R24.addin"] = "460442af-5b1e-4bf8-9f50-f27047ace447",
                ["RvtMcp.R25.addin"] = "5de5a098-6d35-41cd-9280-91380d4f5d46",
                ["RvtMcp.R26.addin"] = "5e077288-82fd-4b2f-9f4e-a1849c38bb00",
                ["RvtMcp.R27.addin"] = "d50b0e16-5a4e-47e6-87ea-fa2890c758e3"
            };

        private const string BridgeId = "d17c9b4a-4e8f-4e02-8e28-7a1c4f6047a2";

        [Fact]
        public void Published_manifest_identities_remain_stable_across_updates()
        {
            var manifestDirectory = Path.Combine(AppContext.BaseDirectory, "Manifests");
            var manifestFiles = Directory.GetFiles(manifestDirectory, "RvtMcp.R*.addin");
            Assert.Equal(ApplicationIds.Count, manifestFiles.Length);

            foreach (var manifestPath in manifestFiles)
            {
                var document = XDocument.Load(manifestPath);
                var addIns = document.Root?.Elements("AddIn").ToArray() ?? Array.Empty<XElement>();
                var application = Assert.Single(addIns.Where(item =>
                    string.Equals((string)item.Attribute("Type"), "Application", StringComparison.Ordinal)));
                var bridge = Assert.Single(addIns.Where(item =>
                    string.Equals((string)item.Attribute("Type"), "Command", StringComparison.Ordinal)));

                var fileName = Path.GetFileName(manifestPath);
                Assert.Equal(ApplicationIds[fileName], NormalizeGuid(application.Element("AddInId")?.Value));
                Assert.Equal(BridgeId, NormalizeGuid(bridge.Element("AddInId")?.Value));
                Assert.Equal("bimwright", application.Element("VendorId")?.Value);
                Assert.Equal("bimwright", bridge.Element("VendorId")?.Value);
            }
        }

        private static string NormalizeGuid(string value) =>
            Guid.Parse(value ?? string.Empty).ToString("D");
    }
}
