using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace ShardPilot.Editor
{
    /// <summary>
    /// Derive one concrete processor in the game's Editor assembly to opt in.
    /// Supply the same Apple settings as the player build, without initializing the SDK.
    /// </summary>
    public abstract class ShardPilotApplePostbackBuild : IPostprocessBuildWithReport
    {
        private const string Marker = "ShardPilot added Apple postback destinations";
        public int callbackOrder => 1000;
        protected abstract ShardPilotConfig CreateConfig();
        protected virtual string PostbackDomain => "shpl.app";

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.iOS) return;
            var config = CreateConfig();
            var path = Path.Combine(report.summary.outputPath, "Info.plist");
            if (config == null || !config.AppleAttributionEnabled)
            {
                // Never delete another writer's keys. Refuse an unchanged reuse of our own export.
                if (File.Exists(path) && File.ReadAllText(path).Contains("<!--" + Marker + "-->"))
                    throw new BuildFailedException("Use a clean iOS export after disabling Apple postback copies.");
                return;
            }

            var domain = PostbackDomain;
            if (string.IsNullOrEmpty(domain) || domain.Length > 253 ||
                domain.Any(c => c > 127 || !(char.IsLetterOrDigit(c) || c == '-' || c == '.')) ||
                !domain.Contains(".") || domain.Split('.').Any(label =>
                    label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length - 1] == '-') ||
                Uri.CheckHostName(domain) != UriHostNameType.Dns)
                throw new BuildFailedException("Supply the bare registered domain for Apple postback copies.");

            var endpoint = "https://" + domain.ToLowerInvariant();
            // Read the exported XML without resolving Apple's external DTD. Preserve
            // other build steps' dictionaries, comments and value types.
            XDocument plist;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null };
            using (var reader = XmlReader.Create(path, settings))
                plist = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            var root = plist.Root;
            var dict = root?.Elements().SingleOrDefault();
            if (root?.Name != "plist" || dict?.Name != "dict")
                throw new BuildFailedException("Expected an iOS Info.plist with a dictionary root.");

            bool changed = false;
            foreach (string name in new[] { "NSAdvertisingAttributionReportEndpoint", "AttributionCopyEndpoint" })
            {
                var keys = dict.Elements("key").Where(k => k.Value == name).ToArray();
                if (keys.Length == 0)
                {
                    dict.Add(new XElement("key", name), new XElement("string", endpoint));
                    changed = true;
                    continue;
                }
                var value = keys[0].ElementsAfterSelf().FirstOrDefault();
                if (keys.Length != 1 || value?.Name != "string" || value.HasElements || value.Value != endpoint)
                    throw new BuildFailedException("Conflicting Apple postback destination in Info.plist: " + name);
            }
            if (!changed) return;

            dict.Add(new XComment(Marker));
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                // A parsed external DTD can carry an empty subset. Writing it
                // as [] breaks Apple's plist reader. Xcode tools also need
                // the XML declaration at byte zero.
                var type = plist.DocumentType;
                if (type?.InternalSubset == string.Empty) type.InternalSubset = null;
                var output = new XmlWriterSettings
                {
                    Encoding = new System.Text.UTF8Encoding(false),
                    NewLineHandling = NewLineHandling.Entitize
                };
                using (var writer = XmlWriter.Create(temporary, output))
                    plist.Save(writer);
                File.Replace(temporary, path, null);
            }
            finally { File.Delete(temporary); }
        }
    }
}
