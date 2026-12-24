using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;
using ClonePCM.Models;

namespace ClonePCM.Data
{
    public static class EcuCatalog
    {
        public static string CatalogPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "ecus.json");
        public static string BootZipPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "boot.zip");

        public static List<EcuProfile> LoadAll()
        {
            byte[] jsonBytes = null;
            if (File.Exists(CatalogPath))
            {
                jsonBytes = File.ReadAllBytes(CatalogPath);
            }
            else
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ClonePCM.Data.ecus.json");
                if (stream != null)
                {
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    jsonBytes = ms.ToArray();
                }
            }

            if (jsonBytes == null || jsonBytes.Length == 0)
                return new List<EcuProfile>();

            var serializer = new DataContractJsonSerializer(typeof(List<EcuProfile>));
            using var readStream = new MemoryStream(jsonBytes);
            return (List<EcuProfile>)serializer.ReadObject(readStream) ?? new List<EcuProfile>();
        }

        public static Stream OpenBootZipStream()
        {
            if (File.Exists(BootZipPath))
                return File.OpenRead(BootZipPath);

            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ClonePCM.Assets.boot.zip");
            if (stream == null)
                throw new FileNotFoundException("Không tìm thấy kho bootloader (boot.zip) bên trong ứng dụng.");
            return stream;
        }

        public static List<string> GetBrands(IEnumerable<EcuProfile> profiles)
        {
            var brands = new List<string> { "Tất cả hãng" };
            brands.AddRange(profiles.Select(p => p.Brand).Distinct().OrderBy(b => b));
            return brands;
        }

        public static string ResolveWiringImagePath(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;

            var candidates = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "wiring", fileName),
                Path.Combine(@"D:\quanh\PCMFlashPro\resources\icon", fileName)
            };

            return candidates.FirstOrDefault(File.Exists);
        }
    }
}
