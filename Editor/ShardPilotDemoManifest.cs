#if UNITY_ANDROID && UNITY_EDITOR
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor.Android;
using UnityEditor.Build;

namespace ShardPilot.Editor
{
    // The game follows its usual pause/resume path while the opaque demo activity is on top.
    internal sealed class ShardPilotDemoManifest : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 0;
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            const string name = "com.shardpilot.unity.ShardPilotDemo";
            XNamespace android = "http://schemas.android.com/apk/res/android";
            var file = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            var document = XDocument.Load(file);
            var app = document.Root?.Element("application") ?? throw new BuildFailedException("Missing Unity application manifest");
            var entry = app.Elements("activity").SingleOrDefault(e => (string)e.Attribute(android + "name") == name);
            if (entry == null)
            {
                entry = new XElement("activity", new XAttribute(android + "name", name));
                app.Add(entry);
            }
            entry.SetAttributeValue(android + "exported", "false");
            entry.SetAttributeValue(android + "theme", "@android:style/Theme.Material.NoActionBar");
            entry.SetAttributeValue(android + "configChanges", "orientation|screenSize|screenLayout|smallestScreenSize|keyboardHidden");
            document.Save(file);
        }
    }
}
#endif
