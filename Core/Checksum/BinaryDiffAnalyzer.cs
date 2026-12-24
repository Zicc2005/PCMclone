using System;
using System.Collections.Generic;
using System.Text;

namespace ClonePCM.Core.Checksum
{
    public class DiffBlock
    {
        public int Offset { get; set; }
        public int Length { get; set; }
        public string BeforeHex { get; set; }
        public string AfterHex { get; set; }
        public string Hint { get; set; }
    }

    /// <summary>
    /// Công cụ so sánh cặp file Before/After (file zin vs file đã sửa & checksum chuẩn) để phát hiện vị trí lưu Checksum.
    /// </summary>
    public static class BinaryDiffAnalyzer
    {
        public static List<DiffBlock> Compare(byte[] before, byte[] after, int maxBlocks = 64)
        {
            var blocks = new List<DiffBlock>();
            int len = Math.Min(before.Length, after.Length);
            int i = 0;

            while (i < len && blocks.Count < maxBlocks)
            {
                if (before[i] == after[i])
                {
                    i++;
                    continue;
                }

                int start = i;
                while (i < len && before[i] != after[i] && (i - start) < 32)
                    i++;

                int count = i - start;
                string hint = count switch
                {
                    2 => "Nghi vấn Checksum 16-bit (CRC16 / Sum16)",
                    4 => "Nghi vấn Checksum 32-bit (CRC32 / Sum32 / Complement)",
                    8 => "Nghi vấn cặp Checksum + Inverse 32-bit",
                    _ => "Vùng dữ liệu Map / Code bị chỉnh sửa"
                };

                blocks.Add(new DiffBlock
                {
                    Offset = start,
                    Length = count,
                    BeforeHex = BytesToHex(before, start, count),
                    AfterHex = BytesToHex(after, start, count),
                    Hint = hint
                });
            }

            return blocks;
        }

        private static string BytesToHex(byte[] buf, int offset, int count)
        {
            var sb = new StringBuilder(count * 3);
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(buf[offset + i].ToString("X2"));
            }
            return sb.ToString();
        }
    }
}
