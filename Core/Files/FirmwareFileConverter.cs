using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace ClonePCM.Core.Files
{
    public static class FirmwareFileConverter
    {
        public static byte[] LoadFirmware(string filePath, int expectedSize = 0, Action<string> log = null)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("Không tìm thấy file firmware.", filePath);

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".bin")
            {
                byte[] raw = File.ReadAllBytes(filePath);
                log?.Invoke($"[File] Đã nạp BIN: {Path.GetFileName(filePath)} ({raw.Length:N0} bytes)");
                return raw;
            }
            if (ext == ".hex")
            {
                byte[] data = ParseIntelHex(File.ReadAllLines(filePath));
                log?.Invoke($"[File] Đã chuyển Intel HEX -> BIN ({data.Length:N0} bytes)");
                return data;
            }
            if (ext == ".s19" || ext == ".srec" || ext == ".mot")
            {
                byte[] data = ParseMotorolaSRecord(File.ReadAllLines(filePath));
                log?.Invoke($"[File] Đã chuyển Motorola S19/MOT -> BIN ({data.Length:N0} bytes)");
                return data;
            }
            if (ext == ".zip")
            {
                using var archive = ZipFile.OpenRead(filePath);
                var binEntries = archive.Entries
                    .Where(e => !string.IsNullOrEmpty(e.Name) && e.Name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (binEntries.Count == 0)
                    throw new InvalidDataException("File ZIP không chứa file .bin nào.");

                ZipArchiveEntry picked = expectedSize > 0
                    ? binEntries.FirstOrDefault(e => e.Length == expectedSize) ?? binEntries[0]
                    : binEntries[0];

                using var ms = new MemoryStream();
                using (var s = picked.Open()) s.CopyTo(ms);
                byte[] data = ms.ToArray();
                log?.Invoke($"[File] Đã giải nén từ ZIP: {picked.Name} ({data.Length:N0} bytes)");
                return data;
            }

            throw new NotSupportedException($"Định dạng file không được hỗ trợ: {ext}");
        }

        public static byte[] ParseIntelHex(string[] lines)
        {
            var chunks = new SortedDictionary<uint, byte[]>();
            uint upperAddr = 0;
            uint minAddr = uint.MaxValue;
            uint maxEnd = 0;

            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line[0] != ':') continue;

                int count = int.Parse(line.Substring(1, 2), NumberStyles.HexNumber);
                uint addr = uint.Parse(line.Substring(3, 4), NumberStyles.HexNumber);
                int type = int.Parse(line.Substring(7, 2), NumberStyles.HexNumber);

                if (type == 0x00) // Data
                {
                    byte[] bytes = new byte[count];
                    for (int i = 0; i < count; i++)
                        bytes[i] = byte.Parse(line.Substring(9 + i * 2, 2), NumberStyles.HexNumber);
                    uint fullAddr = upperAddr + addr;
                    chunks[fullAddr] = bytes;
                    if (fullAddr < minAddr) minAddr = fullAddr;
                    if (fullAddr + (uint)count > maxEnd) maxEnd = fullAddr + (uint)count;
                }
                else if (type == 0x04 && count == 2) // Extended Linear Address
                {
                    upperAddr = uint.Parse(line.Substring(9, 4), NumberStyles.HexNumber) << 16;
                }
                else if (type == 0x01) // EOF
                {
                    break;
                }
            }

            if (chunks.Count == 0 || maxEnd <= minAddr)
                throw new InvalidDataException("File Intel HEX không có dữ liệu hợp lệ.");

            uint totalLen = maxEnd - minAddr;
            if (totalLen > 32 * 1024 * 1024)
                throw new InvalidDataException($"Vùng địa chỉ HEX quá lớn ({totalLen:N0} bytes).");

            byte[] output = new byte[totalLen];
            for (int i = 0; i < output.Length; i++) output[i] = 0xFF;

            foreach (var kv in chunks)
                Buffer.BlockCopy(kv.Value, 0, output, (int)(kv.Key - minAddr), kv.Value.Length);

            return output;
        }

        public static byte[] ParseMotorolaSRecord(string[] lines)
        {
            var chunks = new SortedDictionary<uint, byte[]>();
            uint minAddr = uint.MaxValue;
            uint maxEnd = 0;

            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length < 10 || line[0] != 'S') continue;
                char recType = line[1];
                int addrBytes = recType switch { '1' => 2, '2' => 3, '3' => 4, _ => 0 };
                if (addrBytes == 0) continue;

                int byteCount = int.Parse(line.Substring(2, 2), NumberStyles.HexNumber);
                uint addr = uint.Parse(line.Substring(4, addrBytes * 2), NumberStyles.HexNumber);
                int dataLen = byteCount - addrBytes - 1;
                if (dataLen <= 0) continue;

                byte[] bytes = new byte[dataLen];
                int dataStart = 4 + addrBytes * 2;
                for (int i = 0; i < dataLen; i++)
                    bytes[i] = byte.Parse(line.Substring(dataStart + i * 2, 2), NumberStyles.HexNumber);

                chunks[addr] = bytes;
                if (addr < minAddr) minAddr = addr;
                if (addr + (uint)dataLen > maxEnd) maxEnd = addr + (uint)dataLen;
            }

            if (chunks.Count == 0 || maxEnd <= minAddr)
                throw new InvalidDataException("File Motorola S19/MOT không có dữ liệu hợp lệ.");

            uint totalLen = maxEnd - minAddr;
            if (totalLen > 32 * 1024 * 1024)
                throw new InvalidDataException($"Vùng địa chỉ S19 quá lớn ({totalLen:N0} bytes).");

            byte[] output = new byte[totalLen];
            for (int i = 0; i < output.Length; i++) output[i] = 0xFF;

            foreach (var kv in chunks)
                Buffer.BlockCopy(kv.Value, 0, output, (int)(kv.Key - minAddr), kv.Value.Length);

            return output;
        }
    }
}
