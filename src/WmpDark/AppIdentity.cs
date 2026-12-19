using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;

namespace WmpDark
{
    /// <summary>
    /// One place for the facts the About dialog shows. Version, company, product and
    /// copyright are read from this assembly, so the csproj holds the only copy and the
    /// window can never drift from the build.
    /// </summary>
    internal static class AppIdentity
    {
        public const string WindowIcon = "Assets/WmpDark.ico";

        public const string License =
            "MIT License. © 2026 Roberto García Pacheco. Third-party: NAudio and NAudio.Vorbis (MIT); TagLib# and Chromaprint (LGPL-2.1, unmodified).";

        public const string FeedbackUrl = "https://github.com/robertgarciah910-lgtm/wmpdark/issues";

        private static Assembly Self => Assembly.GetExecutingAssembly();

        public static string Product =>
            Attribute<AssemblyProductAttribute>()?.Product ?? "WmpDark";

        public static string Company =>
            Attribute<AssemblyCompanyAttribute>()?.Company ?? "Roberto García Pacheco";

        public static string Copyright =>
            Attribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;

        /// <summary>The informational version the csproj declares (for example 1.0.0-beta.1).</summary>
        public static string Version
        {
            get
            {
                string? informational =
                    Attribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

                if (!string.IsNullOrWhiteSpace(informational))
                {
                    int plus = informational.IndexOf('+');
                    return plus > 0 ? informational.Substring(0, plus) : informational;
                }

                return Self.GetName().Version?.ToString(3) ?? "0.0.0";
            }
        }

        public static string AssemblyVersion => Self.GetName().Version?.ToString() ?? "0.0.0.0";

        public static string DataPath => ProfilePaths.Directory;

        /// <summary>The pixel sizes inside the icon resource, read from the ICO directory.</summary>
        public static IReadOnlyList<int> IconFrames()
        {
            var frames = new List<int>();

            try
            {
                using Stream? stream = Application.GetResourceStream(
                    new Uri("pack://application:,,,/Assets/WmpDark.ico"))?.Stream;

                if (stream is null)
                {
                    return frames;
                }

                using var reader = new BinaryReader(stream);
                reader.ReadUInt16();            // reserved
                reader.ReadUInt16();            // type: icon
                int count = reader.ReadUInt16();

                for (int i = 0; i < count; i++)
                {
                    byte width = reader.ReadByte();
                    reader.ReadByte();          // height
                    reader.ReadByte();          // palette
                    reader.ReadByte();          // reserved
                    reader.ReadUInt16();        // planes
                    reader.ReadUInt16();        // bits per pixel
                    reader.ReadUInt32();        // payload size
                    reader.ReadUInt32();        // payload offset
                    frames.Add(width == 0 ? 256 : width);
                }
            }
            catch (Exception)
            {
                // No icon resource: the empty list fails the identity gate with a clear detail.
            }

            return frames;
        }

        private static T? Attribute<T>() where T : Attribute => Self.GetCustomAttribute<T>();
    }
}
