using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace ClonePCM.Core.Updater
{
    [DataContract]
    public class ReleaseManifest
    {
        [DataMember(Name = "version")]
        public string Version { get; set; }

        [DataMember(Name = "url")]
        public string Url { get; set; }

        [DataMember(Name = "sha256")]
        public string Sha256 { get; set; }

        [DataMember(Name = "notes")]
        public string Notes { get; set; }
    }

    public static class GitHubAutoUpdater
    {
        public const string CurrentVersion = "1.0.2";

        // Đổi thành "username/clonePCM" sau khi tạo repo GitHub (hoặc đặt file update_repo.txt cạnh .exe)
        public const string DefaultRepo = "Zicc2005/PCMclone";

        public static string ResolveRepo()
        {
            string overrideFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update_repo.txt");
            if (File.Exists(overrideFile))
            {
                string val = File.ReadAllText(overrideFile).Trim();
                if (!string.IsNullOrWhiteSpace(val)) return val;
            }
            return DefaultRepo;
        }

        public static string GetManifestUrl(string repo) =>
            $"https://github.com/{repo}/releases/latest/download/latest.json";

        public static async Task<ReleaseManifest> CheckForUpdateAsync(string repo = null)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            string targetRepo = string.IsNullOrWhiteSpace(repo) ? ResolveRepo() : repo;
            if (targetRepo.StartsWith("YOUR_GITHUB_USER/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Chưa cấu hình repo GitHub (owner/repo). Hãy cập nhật DefaultRepo hoặc tạo file update_repo.txt cạnh .exe.");

            using var wc = new WebClient();
            wc.Headers.Add("User-Agent", $"ClonePCM/{CurrentVersion}");
            byte[] jsonBytes = await wc.DownloadDataTaskAsync(GetManifestUrl(targetRepo));

            var serializer = new DataContractJsonSerializer(typeof(ReleaseManifest));
            using var ms = new MemoryStream(jsonBytes);
            return (ReleaseManifest)serializer.ReadObject(ms);
        }

        public static bool IsNewerVersion(string remoteVersion, string localVersion = CurrentVersion)
        {
            if (string.IsNullOrWhiteSpace(remoteVersion)) return false;
            string r = remoteVersion.Trim().TrimStart('v', 'V');
            string l = localVersion.Trim().TrimStart('v', 'V');
            if (Version.TryParse(r, out var rv) && Version.TryParse(l, out var lv))
                return rv > lv;
            return !string.Equals(r, l, StringComparison.OrdinalIgnoreCase);
        }

        public static async Task DownloadAndApplyUpdateAsync(ReleaseManifest manifest, Action<int> onProgress, Action<string> log)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            string currentExe = Process.GetCurrentProcess().MainModule.FileName;
            string tempExe = Path.Combine(Path.GetTempPath(), $"ClonePCM_update_{Guid.NewGuid():N}.exe");

            log?.Invoke($"[Update] Đang tải phiên bản {manifest.Version} từ {manifest.Url}...");
            using (var wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", $"ClonePCM/{CurrentVersion}");
                wc.DownloadProgressChanged += (_, e) => onProgress?.Invoke(e.ProgressPercentage);
                await wc.DownloadFileTaskAsync(new Uri(manifest.Url), tempExe);
            }

            // Kiểm tra SHA-256 nếu manifest có cung cấp
            if (!string.IsNullOrWhiteSpace(manifest.Sha256))
            {
                string actualHash = ComputeSha256(tempExe);
                if (!string.Equals(actualHash, manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tempExe);
                    throw new InvalidDataException($"Sai mã kiểm tra SHA-256! Mong đợi: {manifest.Sha256}, thực tế: {actualHash}");
                }
                log?.Invoke($"[Update] Xác thực SHA-256 hợp lệ: {actualHash}");
            }

            // Tạo script tự thay thế .exe đang chạy và khởi động lại
            string batPath = Path.Combine(Path.GetTempPath(), $"clonepcm_swap_{Guid.NewGuid():N}.cmd");
            int pid = Process.GetCurrentProcess().Id;
            string script =
                "@echo off\r\n" +
                $"echo Dang cap nhat ClonePCM {manifest.Version}...\r\n" +
                ":wait\r\n" +
                $"tasklist /FI \"PID eq {pid}\" 2>NUL | find /I \"{pid}\" >NUL\r\n" +
                "if not errorlevel 1 (\r\n" +
                "  timeout /t 1 /nobreak >NUL\r\n" +
                "  goto wait\r\n" +
                ")\r\n" +
                $"move /Y \"{tempExe}\" \"{currentExe}\" >NUL\r\n" +
                $"start \"\" \"{currentExe}\"\r\n" +
                "del \"%~f0\"\r\n";

            File.WriteAllText(batPath, script, Encoding.ASCII);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/C \"{batPath}\"",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            });
        }

        public static string ComputeSha256(string filePath)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(filePath);
            byte[] hash = sha.ComputeHash(fs);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
