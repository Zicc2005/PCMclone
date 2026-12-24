using System.Collections.Generic;

namespace ClonePCM.Models
{
    public enum ChecksumPolicy
    {
        None = 0,          // Không cần kiểm tra (file zin hoặc ECU không check)
        AutoCalculate = 1, // Tự động tính Checksum bằng ChecksumEngine local
        ExternalRequired = 2 // Cần file đã checksum ngoài (hoặc bổ sung công thức vào ChecksumEngine)
    }

    public class EcuProfile
    {
        public string Id { get; set; }
        public string Brand { get; set; }           // Hãng ECU (Bosch, Denso, Cummins, Continental, Weichai WISE, Transtron, ...)
        public string Name { get; set; }            // Tên hiển thị tiếng Việt
        public string Mcu { get; set; }             // Dòng chip (TC1767, TC299, SH72546, SPC564A80, MPC5674...)
        public string Mode { get; set; }            // OBD / Bench / Boot
        public string Protocol { get; set; }        // ISO15765 / CAN / J1939 / KWP2000 / XCP
        public int BaudRate { get; set; }           // 250000 / 500000 / 10400
        public string Pins { get; set; }            // VD: "6+14", "3+11", "7 (K-Line)"
        public string TxIdHex { get; set; }         // VD: "0x7E0" hoặc "0x18DA00F9"
        public string RxIdHex { get; set; }         // VD: "0x7E8" hoặc "0x18DAF900"
        public bool IsExtendedCan { get; set; }     // 29-bit CAN hay 11-bit CAN
        public int ExpectedFlashSize { get; set; }  // Dung lượng file chuẩn (bytes), 0 = linh hoạt
        public int SectorSize { get; set; } = 4096; // Kích thước block nạp
        public string BootloaderFile { get; set; }  // Tên file trong Assets\boot.zip (nếu có)
        public string ChecksumAlgorithm { get; set; } // None / CRC32 / CRC16_CCITT / SUM32 / DENSO_SH / BOSCH_EDC17_BLOCK
        public ChecksumPolicy ChecksumPolicy { get; set; }
        public bool RequiresPasswordFile { get; set; } // VD: SID208/SID209
        public bool SupportsRead { get; set; } = true;
        public bool SupportsWrite { get; set; } = true;
        public string WiringImage { get; set; }     // Tên ảnh trong D:\quanh\PCMFlashPro\resources\icon\
        public string ConfigSourceNote { get; set; } // Ghi chú nguồn thông số (Chuẩn ISO/J1939 hay cần xác minh trên hộp thật)
        public List<string> SupportedExtensions { get; set; } = new List<string> { ".bin", ".hex", ".s19" };

        public string ExpectedSizeText => ExpectedFlashSize > 0
            ? (ExpectedFlashSize >= 1048576 ? $"{ExpectedFlashSize / 1048576.0:0.##} MB ({ExpectedFlashSize:N0} B)" : $"{ExpectedFlashSize / 1024.0:0.#} KB ({ExpectedFlashSize:N0} B)")
            : "Linh hoạt theo hộp";

        public string ChecksumBadge => ChecksumPolicy switch
        {
            ChecksumPolicy.None => "Không cần Checksum",
            ChecksumPolicy.AutoCalculate => $"Tự tính ({ChecksumAlgorithm})",
            _ => "Dùng file đã Checksum / Tự bổ sung"
        };
    }

    public class J2534DeviceInfo
    {
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string FunctionLibrary { get; set; }
        public bool SupportsCan { get; set; }
        public bool SupportsIso15765 { get; set; }
        public bool SupportsIso14230 { get; set; }
        public bool SupportsAutoPower { get; set; } // True cho SM2/SM3/ABTX-Flash/ECU-PGMR
        public bool IsMock { get; set; }
        public bool IsPhysicallyDetected { get; set; }

        public string DisplayName => IsMock
            ? $"{Name} [GIẢ LẬP TEST]"
            : $"{(IsPhysicallyDetected ? "✅ [ĐANG CẮM] " : "")}{Name} ({(SupportsAutoPower ? "AutoPower T15" : "ManualPower")})";
    }

    public class FlashOperationResult
    {
        public bool Success { get; set; }
        public string Summary { get; set; }
        public string OutputFilePath { get; set; }
        public int BytesTransferred { get; set; }
        public double ElapsedSeconds { get; set; }
    }

    public class DtcItem
    {
        public string Code { get; set; }
        public string Status { get; set; }
        public string Description { get; set; }
    }
}
