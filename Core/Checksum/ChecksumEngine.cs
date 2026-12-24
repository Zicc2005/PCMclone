using System;

namespace ClonePCM.Core.Checksum
{
    public class ChecksumResult
    {
        public bool Applied { get; set; }
        public string Algorithm { get; set; }
        public string OldValueHex { get; set; }
        public string NewValueHex { get; set; }
        public int Offset { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Bộ máy tính Checksum offline 2 chế độ: Bỏ qua (dùng file zin/đã checksum) hoặc Tự động tính theo thuật toán dòng ECU.
    /// </summary>
    public static class ChecksumEngine
    {
        private static readonly uint[] Crc32Table = BuildCrc32Table();

        public static ChecksumResult Process(byte[] data, string algorithm, bool enableAutoChecksum)
        {
            if (!enableAutoChecksum || string.IsNullOrWhiteSpace(algorithm) || algorithm.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                return new ChecksumResult
                {
                    Applied = false,
                    Algorithm = "None",
                    Message = "Chế độ Bỏ qua Checksum: giữ nguyên dữ liệu gốc (file zin hoặc file đã sửa checksum sẵn)."
                };
            }

            if (data == null || data.Length < 16)
                throw new ArgumentException("Dữ liệu firmware quá nhỏ để tính checksum.");

            string alg = algorithm.ToUpperInvariant();
            switch (alg)
            {
                case "CRC32":
                case "BOSCH_EDC17_BLOCK":
                {
                    int offset = data.Length - 4;
                    uint oldCrc = BitConverter.ToUInt32(data, offset);
                    uint newCrc = ComputeCrc32(data, 0, offset);
                    byte[] crcBytes = BitConverter.GetBytes(newCrc);
                    Buffer.BlockCopy(crcBytes, 0, data, offset, 4);
                    return new ChecksumResult
                    {
                        Applied = true,
                        Algorithm = alg,
                        Offset = offset,
                        OldValueHex = $"0x{oldCrc:X8}",
                        NewValueHex = $"0x{newCrc:X8}",
                        Message = $"Đã tính {alg} tại 0x{offset:X}: 0x{oldCrc:X8} -> 0x{newCrc:X8}"
                    };
                }
                case "CRC16_CCITT":
                {
                    int offset = data.Length - 2;
                    ushort oldCrc = BitConverter.ToUInt16(data, offset);
                    ushort newCrc = ComputeCrc16Ccitt(data, 0, offset);
                    byte[] crcBytes = BitConverter.GetBytes(newCrc);
                    Buffer.BlockCopy(crcBytes, 0, data, offset, 2);
                    return new ChecksumResult
                    {
                        Applied = true,
                        Algorithm = alg,
                        Offset = offset,
                        OldValueHex = $"0x{oldCrc:X4}",
                        NewValueHex = $"0x{newCrc:X4}",
                        Message = $"Đã tính CRC16-CCITT tại 0x{offset:X}: 0x{oldCrc:X4} -> 0x{newCrc:X4}"
                    };
                }
                case "SUM32":
                case "DENSO_SH":
                {
                    // Tổng bù 32-bit Big-Endian (phổ biến trên Renesas SH705x / SH725x)
                    int offset = data.Length - 4;
                    uint oldVal = ReadUInt32BE(data, offset);
                    uint sum = 0;
                    for (int i = 0; i < offset; i += 4)
                    {
                        if (i + 4 <= offset) sum += ReadUInt32BE(data, i);
                    }
                    uint complement = unchecked(0x5AA5A55Au - sum);
                    WriteUInt32BE(data, offset, complement);
                    return new ChecksumResult
                    {
                        Applied = true,
                        Algorithm = alg,
                        Offset = offset,
                        OldValueHex = $"0x{oldVal:X8}",
                        NewValueHex = $"0x{complement:X8}",
                        Message = $"Đã tính {alg} (32-bit BE) tại 0x{offset:X}: 0x{oldVal:X8} -> 0x{complement:X8}"
                    };
                }
                default:
                    return new ChecksumResult
                    {
                        Applied = false,
                        Algorithm = alg,
                        Message = $"Chưa có thuật toán '{alg}' trong ChecksumEngine — hãy dùng file đã checksum từ WinOLS hoặc dùng tab Phân tích Diff để bổ sung."
                    };
            }
        }

        public static uint ComputeCrc32(byte[] data, int offset, int length)
        {
            uint crc = 0xFFFFFFFFu;
            int end = offset + length;
            for (int i = offset; i < end; i++)
                crc = (crc >> 8) ^ Crc32Table[(crc ^ data[i]) & 0xFF];
            return ~crc;
        }

        public static ushort ComputeCrc16Ccitt(byte[] data, int offset, int length)
        {
            ushort crc = 0xFFFF;
            int end = offset + length;
            for (int i = offset; i < end; i++)
            {
                crc ^= (ushort)(data[i] << 8);
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
            return crc;
        }

        private static uint ReadUInt32BE(byte[] buf, int offset) =>
            ((uint)buf[offset] << 24) | ((uint)buf[offset + 1] << 16) | ((uint)buf[offset + 2] << 8) | buf[offset + 3];

        private static void WriteUInt32BE(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)((val >> 24) & 0xFF);
            buf[offset + 1] = (byte)((val >> 16) & 0xFF);
            buf[offset + 2] = (byte)((val >> 8) & 0xFF);
            buf[offset + 3] = (byte)(val & 0xFF);
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
                table[i] = c;
            }
            return table;
        }
    }
}
