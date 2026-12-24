using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClonePCM.Core.Checksum;
using ClonePCM.Core.Files;
using ClonePCM.Core.J2534;
using ClonePCM.Data;
using ClonePCM.Models;

namespace ClonePCM.Core.Protocols
{
    public class EcuFlashEngine
    {
        private readonly IJ2534Transport _transport;

        public EcuFlashEngine(IJ2534Transport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public async Task<Dictionary<string, string>> ReadEcuInfoAsync(EcuProfile ecu, Action<string> log, CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                EnsureChannel(ecu, log);
                uint txId = ParseHexId(ecu.TxIdHex);
                var info = new Dictionary<string, string>();

                log?.Invoke("[ECU] Đang mở phiên chẩn đoán (UDS 0x10 0x03)...");
                _transport.SendAndReceive(new byte[] { 0x10, 0x03 }, txId, ecu.IsExtendedCan);

                var dids = new (ushort Did, string Label)[]
                {
                    (0xF190, "Số khung (VIN)"),
                    (0xF187, "Mã phần cứng (Part No)"),
                    (0xF189, "Phiên bản phần mềm (SW)"),
                    (0xF180, "Bootloader ID")
                };

                foreach (var (did, label) in dids)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] resp = _transport.SendAndReceive(new byte[] { 0x22, (byte)(did >> 8), (byte)(did & 0xFF) }, txId, ecu.IsExtendedCan);
                    if (resp != null && resp.Length > 3 && resp[0] == 0x62)
                    {
                        string text = Encoding.ASCII.GetString(resp, 3, resp.Length - 3).Trim('\0', ' ');
                        info[label] = text;
                        log?.Invoke($"  {label}: {text}");
                    }
                }

                return info;
            }, ct);
        }

        public async Task<List<DtcItem>> ReadDtcsAsync(EcuProfile ecu, Action<string> log, CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                EnsureChannel(ecu, log);
                uint txId = ParseHexId(ecu.TxIdHex);
                var dtcs = new List<DtcItem>();

                log?.Invoke("[Chẩn đoán] Đang đọc mã lỗi (UDS 0x19 0x02 0xFF)...");
                byte[] resp = _transport.SendAndReceive(new byte[] { 0x19, 0x02, 0xFF }, txId, ecu.IsExtendedCan);
                if (resp != null && resp.Length >= 7 && resp[0] == 0x59)
                {
                    for (int i = 3; i + 3 < resp.Length; i += 4)
                    {
                        string code = DecodeUdsDtc(resp[i], resp[i + 1], resp[i + 2]);
                        byte statusByte = resp[i + 3];
                        string statusText = (statusByte & 0x08) != 0 ? "Lỗi đã xác nhận (Confirmed)"
                            : (statusByte & 0x01) != 0 ? "Lỗi hiện tại (Active)"
                            : "Lỗi lịch sử (History)";

                        dtcs.Add(new DtcItem
                        {
                            Code = code,
                            Status = statusText,
                            Description = $"Mã lỗi ECU (Status=0x{statusByte:X2})"
                        });
                        log?.Invoke($"  Phát hiện lỗi: {code} - {statusText}");
                    }
                }

                if (dtcs.Count == 0)
                    log?.Invoke("[Chẩn đoán] Không có mã lỗi nào được ghi nhận.");

                return dtcs;
            }, ct);
        }

        public async Task<bool> ClearDtcsAsync(EcuProfile ecu, Action<string> log, CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                EnsureChannel(ecu, log);
                uint txId = ParseHexId(ecu.TxIdHex);
                log?.Invoke("[Chẩn đoán] Đang gửi lệnh xóa mã lỗi (UDS 0x14 FF FF FF)...");
                byte[] resp = _transport.SendAndReceive(new byte[] { 0x14, 0xFF, 0xFF, 0xFF }, txId, ecu.IsExtendedCan);
                bool ok = resp != null && resp.Length > 0 && resp[0] == 0x54;
                log?.Invoke(ok ? "[Chẩn đoán] Đã xóa mã lỗi thành công." : "[Chẩn đoán] Hộp ECU từ chối hoặc không phản hồi lệnh xóa lỗi.");
                return ok;
            }, ct);
        }

        public async Task<FlashOperationResult> ReadFlashAsync(
            EcuProfile ecu,
            string savePath,
            Action<string> log,
            Action<int> progress,
            CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                _transport.SetPower(true, true, log);
                EnsureChannel(ecu, log);

                uint txId = ParseHexId(ecu.TxIdHex);
                int totalSize = ecu.ExpectedFlashSize > 0 ? ecu.ExpectedFlashSize : 65536;
                // Nếu đang ở chế độ Mock thì giới hạn 64KB cho test nhanh < 1 giây
                if (_transport.CurrentDevice != null && _transport.CurrentDevice.IsMock)
                    totalSize = Math.Min(totalSize, 65536);

                log?.Invoke($"[Đọc ECU] Bắt đầu đọc Flash: {ecu.Name} ({totalSize:N0} bytes)...");

                // Bước 1: Mở phiên lập trình & mở khóa Security Access
                _transport.SendAndReceive(new byte[] { 0x10, 0x02 }, txId, ecu.IsExtendedCan);
                PerformSecurityAccess(txId, ecu.IsExtendedCan, log);

                // Bước 2: Nếu ECU có bootloader trong boot.zip, kiểm tra sự tồn tại và nạp vào RAM
                if (!string.IsNullOrWhiteSpace(ecu.BootloaderFile))
                    LoadBootloaderFromZip(ecu.BootloaderFile, log);

                // Bước 3: Đọc từng khối bộ nhớ (UDS 0x23 ReadMemoryByAddress)
                int chunkSize = 256;
                byte[] buffer = new byte[totalSize];
                int offset = 0;

                while (offset < totalSize)
                {
                    ct.ThrowIfCancellationRequested();
                    int reqLen = Math.Min(chunkSize, totalSize - offset);
                    byte[] req =
                    {
                        0x23, 0x24,
                        (byte)((offset >> 24) & 0xFF),
                        (byte)((offset >> 16) & 0xFF),
                        (byte)((offset >> 8) & 0xFF),
                        (byte)(offset & 0xFF),
                        (byte)((reqLen >> 8) & 0xFF),
                        (byte)(reqLen & 0xFF)
                    };

                    byte[] resp = _transport.SendAndReceive(req, txId, ecu.IsExtendedCan, 3000);
                    if (resp == null || resp.Length < 1 + reqLen || resp[0] != 0x63)
                        throw new IOException($"Lỗi đọc dữ liệu tại địa chỉ 0x{offset:X6} (không nhận đủ phản hồi 0x63).");

                    Buffer.BlockCopy(resp, 1, buffer, offset, reqLen);
                    offset += reqLen;
                    progress?.Invoke((int)((long)offset * 100 / totalSize));
                }

                File.WriteAllBytes(savePath, buffer);
                _transport.SetPower(false, false, log);
                sw.Stop();

                log?.Invoke($"[Đọc ECU] Hoàn tất! Đã lưu file gốc: {savePath} ({buffer.Length:N0} bytes, {sw.Elapsed.TotalSeconds:0.2}s)");
                return new FlashOperationResult
                {
                    Success = true,
                    Summary = $"Đọc thành công {buffer.Length:N0} bytes",
                    OutputFilePath = savePath,
                    BytesTransferred = buffer.Length,
                    ElapsedSeconds = sw.Elapsed.TotalSeconds
                };
            }, ct);
        }

        public async Task<FlashOperationResult> WriteFlashAsync(
            EcuProfile ecu,
            string firmwarePath,
            bool enableAutoChecksum,
            string passwordFilePath,
            Action<string> log,
            Action<int> progress,
            CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                if (ecu.RequiresPasswordFile && (string.IsNullOrWhiteSpace(passwordFilePath) || !File.Exists(passwordFilePath)))
                    throw new InvalidOperationException($"Dòng {ecu.Name} bắt buộc phải chọn file Password (.bin) trước khi nạp.");

                // Bước 1: Đọc & chuyển đổi định dạng file (.bin / .hex / .s19 / .zip)
                byte[] fw = FirmwareFileConverter.LoadFirmware(firmwarePath, ecu.ExpectedFlashSize, log);

                // Bước 2: Kiểm tra kích thước (trừ khi đang test với Mock hoặc size linh hoạt)
                bool isMock = _transport.CurrentDevice != null && _transport.CurrentDevice.IsMock;
                if (!isMock && ecu.ExpectedFlashSize > 0 && fw.Length != ecu.ExpectedFlashSize)
                    throw new InvalidDataException($"Sai kích thước file! File hiện tại: {fw.Length:N0} bytes, ECU yêu cầu đúng: {ecu.ExpectedFlashSize:N0} bytes.");

                // Bước 3: Xử lý Checksum theo 2 chế độ (Bỏ qua / Tự tính)
                var csResult = ChecksumEngine.Process(fw, ecu.ChecksumAlgorithm, enableAutoChecksum);
                log?.Invoke($"[Checksum] {csResult.Message}");

                // Bước 4: Cấp nguồn & Mở kênh J2534
                _transport.SetPower(true, true, log);
                EnsureChannel(ecu, log);
                uint txId = ParseHexId(ecu.TxIdHex);

                // Bước 5: Mở phiên lập trình + Security Access + Bootloader
                log?.Invoke($"[Nạp ECU] Bắt đầu quy trình nạp: {ecu.Name} ({fw.Length:N0} bytes)...");
                _transport.SendAndReceive(new byte[] { 0x10, 0x02 }, txId, ecu.IsExtendedCan);
                PerformSecurityAccess(txId, ecu.IsExtendedCan, log);

                if (!string.IsNullOrWhiteSpace(ecu.BootloaderFile))
                    LoadBootloaderFromZip(ecu.BootloaderFile, log);

                // Bước 6: Xóa vùng nhớ Flash (UDS 0x31 RoutineControl Erase)
                log?.Invoke("[Nạp ECU] Đang xóa vùng nhớ Flash (UDS 0x31 0x01 0xFF 0x00)...");
                byte[] eraseResp = _transport.SendAndReceive(new byte[] { 0x31, 0x01, 0xFF, 0x00 }, txId, ecu.IsExtendedCan, 5000);
                if (eraseResp == null || eraseResp.Length == 0 || eraseResp[0] != 0x71)
                    throw new IOException("Lỗi xóa vùng nhớ Flash (ECU không trả về 0x71).");

                // Bước 7: RequestDownload (UDS 0x34)
                byte[] reqDl =
                {
                    0x34, 0x00, 0x44,
                    0x00, 0x00, 0x00, 0x00,
                    (byte)((fw.Length >> 24) & 0xFF),
                    (byte)((fw.Length >> 16) & 0xFF),
                    (byte)((fw.Length >> 8) & 0xFF),
                    (byte)(fw.Length & 0xFF)
                };
                byte[] dlResp = _transport.SendAndReceive(reqDl, txId, ecu.IsExtendedCan, 3000);
                if (dlResp == null || dlResp.Length == 0 || dlResp[0] != 0x74)
                    throw new IOException("ECU từ chối RequestDownload (0x34).");

                // Bước 8: TransferData (UDS 0x36) theo từng block
                int blockSize = Math.Min(Math.Max(ecu.SectorSize, 256), 1024);
                int offset = 0;
                byte blockSeq = 1;
                while (offset < fw.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    int len = Math.Min(blockSize, fw.Length - offset);
                    byte[] pkt = new byte[2 + len];
                    pkt[0] = 0x36;
                    pkt[1] = blockSeq;
                    Buffer.BlockCopy(fw, offset, pkt, 2, len);

                    byte[] resp = _transport.SendAndReceive(pkt, txId, ecu.IsExtendedCan, 3000);
                    if (resp == null || resp.Length < 2 || resp[0] != 0x76)
                        throw new IOException($"Lỗi ghi dữ liệu tại block #{blockSeq} (offset 0x{offset:X6}).");

                    offset += len;
                    blockSeq++;
                    progress?.Invoke((int)((long)offset * 100 / fw.Length));
                }

                // Bước 9: Kết thúc truyền (0x37) & Reset ECU (0x11 0x01)
                _transport.SendAndReceive(new byte[] { 0x37 }, txId, ecu.IsExtendedCan, 3000);
                _transport.SendAndReceive(new byte[] { 0x11, 0x01 }, txId, ecu.IsExtendedCan, 2000);
                _transport.SetPower(false, false, log);
                sw.Stop();

                log?.Invoke($"[Nạp ECU] HOÀN TẤT THÀNH CÔNG! Đã nạp {fw.Length:N0} bytes trong {sw.Elapsed.TotalSeconds:0.2}s.");
                return new FlashOperationResult
                {
                    Success = true,
                    Summary = $"Nạp thành công {fw.Length:N0} bytes",
                    OutputFilePath = firmwarePath,
                    BytesTransferred = fw.Length,
                    ElapsedSeconds = sw.Elapsed.TotalSeconds
                };
            }, ct);
        }

        private void EnsureChannel(EcuProfile ecu, Action<string> log)
        {
            if (!_transport.IsConnected)
                throw new InvalidOperationException("Chưa kết nối cáp J2534. Hãy chọn cáp và bấm Kết nối ở thanh trên cùng.");

            uint protoId = ecu.Protocol.ToUpperInvariant() switch
            {
                "KWP2000" => J2534Const.ISO14230,
                "CAN" or "J1939" => J2534Const.CAN,
                _ => J2534Const.ISO15765
            };

            _transport.SwitchProtocol(protoId, (uint)ecu.BaudRate, ecu.IsExtendedCan, ecu.Pins, log);
            uint txId = ParseHexId(ecu.TxIdHex);
            uint rxId = ParseHexId(ecu.RxIdHex);

            if (protoId == J2534Const.ISO15765)
                _transport.SetupIso15765Filter(txId, rxId, ecu.IsExtendedCan, log);
            else if (protoId == J2534Const.CAN)
                _transport.SetupCanPassFilter(rxId, 0xFFFFFFFFu, ecu.IsExtendedCan, log);
        }

        private void PerformSecurityAccess(uint txId, bool extendedCan, Action<string> log)
        {
            log?.Invoke("[Security] Xin Seed mở khóa ECU (UDS 0x27 0x01)...");
            byte[] seedResp = _transport.SendAndReceive(new byte[] { 0x27, 0x01 }, txId, extendedCan, 2000);
            if (seedResp == null || seedResp.Length < 6 || seedResp[0] != 0x67)
                throw new IOException("Không nhận được Seed từ ECU (0x27 0x01).");

            // Tính Key mẫu (XOR mask chuẩn cho chế độ kiểm thử; ECU thực tế sẽ thay công thức theo từng hãng)
            byte[] keyReq = new byte[6];
            keyReq[0] = 0x27;
            keyReq[1] = 0x02;
            for (int i = 0; i < 4; i++)
                keyReq[2 + i] = (byte)(seedResp[2 + i] ^ 0x5A);

            byte[] keyResp = _transport.SendAndReceive(keyReq, txId, extendedCan, 2000);
            if (keyResp == null || keyResp.Length < 2 || keyResp[0] != 0x67)
                throw new IOException("Mở khóa Security Access thất bại (ECU từ chối Key).");

            log?.Invoke("[Security] Đã mở khóa quyền lập trình ECU thành công.");
        }

        private static byte[] LoadBootloaderFromZip(string fileName, Action<string> log)
        {
            using var zipStream = EcuCatalog.OpenBootZipStream();
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
            var entry = archive.GetEntry(fileName);
            if (entry == null)
                throw new FileNotFoundException($"Không tìm thấy bootloader '{fileName}' trong boot.zip");

            using var ms = new MemoryStream();
            using (var s = entry.Open()) s.CopyTo(ms);
            byte[] data = ms.ToArray();
            log?.Invoke($"[Bootloader] Đã nạp {fileName} từ boot.zip ({data.Length:N0} bytes).");
            return data;
        }

        private static uint ParseHexId(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return 0x7E0;
            string clean = hex.Trim().Replace("0x", "").Replace("0X", "");
            return uint.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint val) ? val : 0x7E0;
        }

        private static string DecodeUdsDtc(byte b0, byte b1, byte b2)
        {
            char prefix = ((b0 >> 6) & 0x03) switch { 0 => 'P', 1 => 'C', 2 => 'B', _ => 'U' };
            int d1 = (b0 >> 4) & 0x03;
            int d2 = b0 & 0x0F;
            return $"{prefix}{d1}{d2:X}{b1:X2}-{b2:X2}";
        }
    }
}
