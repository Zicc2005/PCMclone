using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClonePCM.Core.Checksum;
using ClonePCM.Core.Files;
using ClonePCM.Core.J2534;
using ClonePCM.Core.Protocols;
using ClonePCM.Data;

namespace ClonePCM.Tests
{
    public static class SelfTestRunner
    {
        public static async Task<int> RunAll()
        {
            int passed = 0;
            int failed = 0;

            void Assert(bool cond, string name)
            {
                if (cond)
                {
                    passed++;
                    Console.WriteLine($"[PASS] {name}");
                }
                else
                {
                    failed++;
                    Console.WriteLine($"[FAIL] {name}");
                }
            }

            try
            {
                Console.WriteLine("=== ClonePCM Self-Test Suite ===");

                // 1. Catalog & Bootloaders (embedded single-exe check)
                var ecus = EcuCatalog.LoadAll();
                Assert(ecus.Count >= 20, $"Load ecus.json ({ecus.Count} ECU profiles)");

                using (var zs = EcuCatalog.OpenBootZipStream())
                using (var zf = new ZipArchive(zs, ZipArchiveMode.Read))
                {
                    Assert(zf.Entries.Count == 67, $"Embedded boot.zip contains all 67 bootloaders (found {zf.Entries.Count})");
                    var missingBoots = ecus
                        .Where(e => !string.IsNullOrWhiteSpace(e.BootloaderFile) && zf.GetEntry(e.BootloaderFile) == null)
                        .Select(e => e.BootloaderFile)
                        .ToList();
                    Assert(missingBoots.Count == 0, $"Every ECU bootloader maps to real file in boot.zip (missing: {string.Join(",", missingBoots)})");
                }

                // 2. J2534 Registry Scanner
                var devices = J2534RegistryScanner.ScanDevices(includeMock: true);
                Assert(devices.Any(d => d.IsMock), $"J2534 Registry scanner returned {devices.Count} device(s)");

                // 3. FirmwareFileConverter (Intel HEX & S19)
                byte[] hexData = FirmwareFileConverter.ParseIntelHex(new[]
                {
                    ":04000000112233444E",
                    ":00000001FF"
                });
                Assert(hexData.Length == 4 && hexData[0] == 0x11 && hexData[3] == 0x44, "Intel HEX parser");

                byte[] s19Data = FirmwareFileConverter.ParseMotorolaSRecord(new[]
                {
                    "S1070000AABBCCDD00",
                    "S9030000FC"
                });
                Assert(s19Data.Length == 4 && s19Data[0] == 0xAA && s19Data[3] == 0xDD, "Motorola S19 parser");

                // 4. ChecksumEngine & BinaryDiffAnalyzer
                byte[] orig = new byte[64];
                for (int i = 0; i < orig.Length; i++) orig[i] = (byte)i;
                byte[] mod = (byte[])orig.Clone();
                mod[10] ^= 0xFF;

                var skipRes = ChecksumEngine.Process((byte[])mod.Clone(), "CRC32", enableAutoChecksum: false);
                Assert(!skipRes.Applied, "ChecksumEngine Skip mode preserves bytes");

                var crcRes = ChecksumEngine.Process(mod, "CRC32", enableAutoChecksum: true);
                Assert(crcRes.Applied, $"ChecksumEngine CRC32 applied ({crcRes.NewValueHex})");

                var diffs = BinaryDiffAnalyzer.Compare(orig, mod);
                Assert(diffs.Count == 2 && diffs[1].Offset == 60 && diffs[1].Length == 4, $"BinaryDiffAnalyzer detected data + 4-byte checksum block (blocks={diffs.Count})");

                // 5. End-to-End Mock J2534 Read/Diag/Write Flash
                using var mock = new MockJ2534Adapter();
                var mockDev = devices.First(d => d.IsMock);
                mock.ConnectDevice(mockDev, null);
                var engine = new EcuFlashEngine(mock);
                var testEcu = ecus.First(e => e.Id == "bosch_edc17_tc1767_bench");

                var info = await engine.ReadEcuInfoAsync(testEcu, null, CancellationToken.None);
                Assert(info.ContainsKey("Số khung (VIN)"), $"Mock ReadEcuInfo ({info.Count} fields)");

                var dtcs = await engine.ReadDtcsAsync(testEcu, null, CancellationToken.None);
                Assert(dtcs.Count == 2, $"Mock ReadDTC ({dtcs.Count} DTCs)");

                bool cleared = await engine.ClearDtcsAsync(testEcu, null, CancellationToken.None);
                Assert(cleared, "Mock ClearDTC");

                string tmpRead = Path.Combine(Path.GetTempPath(), "clonepcm_test_read.bin");
                var readRes = await engine.ReadFlashAsync(testEcu, tmpRead, null, null, CancellationToken.None);
                Assert(readRes.Success && File.Exists(tmpRead) && readRes.BytesTransferred == 65536, $"Mock ReadFlash ({readRes.BytesTransferred} bytes)");

                var writeRes = await engine.WriteFlashAsync(testEcu, tmpRead, enableAutoChecksum: true, passwordFilePath: null, log: null, progress: null, ct: CancellationToken.None);
                Assert(writeRes.Success && writeRes.BytesTransferred == 65536, $"Mock WriteFlash + AutoChecksum ({writeRes.BytesTransferred} bytes)");

                // 6. AutoUpdater version comparison
                Assert(ClonePCM.Core.Updater.GitHubAutoUpdater.IsNewerVersion("1.0.1", "1.0.0"), "AutoUpdater detects newer version 1.0.1 > 1.0.0");
                Assert(!ClonePCM.Core.Updater.GitHubAutoUpdater.IsNewerVersion("1.0.0", "1.0.0"), "AutoUpdater ignores same version 1.0.0 == 1.0.0");

                if (File.Exists(tmpRead)) File.Delete(tmpRead);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"[EXCEPTION] {ex}");
            }

            Console.WriteLine($"=== RESULT: {passed} PASSED, {failed} FAILED ===");
            return failed == 0 ? 0 : 1;
        }
    }
}
