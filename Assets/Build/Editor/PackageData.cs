using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Companion.Build
{
    /// <summary>Reads the files that Unity writes into a finished package, for the builder's checks.</summary>
    internal static class PackageData
    {
        /// <summary>
        /// The file with this name in an APK or app bundle (a zip) or in the <c>Data</c> folder of an Xcode project or a macOS
        /// app; null without one.
        /// </summary>
        internal static byte[] Read(string package, string name)
        {
            if (Directory.Exists(package))
            {
                string data = new[] { "Data", "Contents/Resources/Data" }.Select(d => Path.Combine(package, d)).FirstOrDefault(Directory.Exists);
                string file = data != null ? Directory.EnumerateFiles(data, name, SearchOption.AllDirectories).FirstOrDefault() : null;
                return file == null ? null : File.ReadAllBytes(file);
            }
            using (var stream = File.OpenRead(package))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var entry = zip.Entries.FirstOrDefault(e => e.Name == name);
                if (entry == null) return null;
                using (var content = entry.Open())
                using (var bytes = new MemoryStream())
                {
                    content.CopyTo(bytes);
                    return bytes.ToArray();
                }
            }
        }
    }
}
