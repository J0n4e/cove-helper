using System;
using System.Collections.Generic;
using System.IO;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using CoveHelper.Configuration;

namespace CoveHelper
{
    public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, IHasThumbImage
    {
        public const string PluginName = "Cove Helper";
        public const string PluginGuid = "4918235a-c0e2-445d-9b1d-8d8e8b9d472d";
        public static Plugin Instance { get; private set; }

        public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
            : base(applicationPaths, xmlSerializer)
        {
            Instance = this;
        }

        public override string Name => PluginName;

        public override string Description =>
            "Server helper for the Cove app (works with every client): keeps paused sessions alive, keeps short resume points, scans new subtitle files, tells apps about new movies and episodes, fills missing intro/credits markers, explains playback (server load, hardware transcoding) before it starts, pre-computes Cove's Insights, Year in review and Cleanup, can announce a server switch on users' screens, updates itself from signed GitHub releases.";

        /// <summary>The Cove app icon on the plugin's tile in Dashboard → Plugins.</summary>
        public Stream GetThumbImage() => GetType().Assembly.GetManifestResourceStream(GetType().Namespace + ".thumb.png");

        public ImageFormat ThumbImageFormat => ImageFormat.Png;

        public override void UpdateConfiguration(BasePluginConfiguration configuration)
        {
            base.UpdateConfiguration(configuration);
            try { SubtitleWatcher.Reconfigure(); } catch { }
        }

        public override Guid Id => new Guid(PluginGuid);

        public IEnumerable<PluginPageInfo> GetPages()
        {
            return new[]
            {
                new PluginPageInfo
                {
                    Name = "covehelper",
                    EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
                    IsMainConfigPage = true
                },
                new PluginPageInfo
                {
                    Name = "covehelperjs",
                    EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.js"
                }
            };
        }
    }
}
