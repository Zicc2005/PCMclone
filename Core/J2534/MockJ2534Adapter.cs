using System;
using System.Collections.Generic;
using System.Text;
using ClonePCM.Models;

namespace ClonePCM.Core.J2534
{
    /// <summary>
    /// Bộ giả lập J2534 + ECU ảo (UDS ISO15765 / J1939) để kiểm thử toàn bộ luồng đọc/nạp/chẩn đoán khi chưa cắm cáp thật.
    /// </summary>
    public class MockJ2534Adapter : IJ2534Transport
    {
        private readonly byte[] _virtualFlash = new byte[65536];
        private bool _securityUnlocked;
        private int _flashWriteOffset;

        public bool IsConnected { get; private set; }
        public bool IsChannelConnected { get; private set; }
        public bool AutoPowerEnabled { get; set; } = true;
        public J2534DeviceInfo CurrentDevice { get; private set; }
        public string FirmwareVersion => "Virtual-SM2-FW 2.21.22";
        public string DllVersion => "ClonePCM-MockJ2534 1.0.0";

        public MockJ2534Adapter()
        {
            for (int i = 0; i < _virtualFlash.Length; i++)
                _virtualFlash[i] = (byte)((i * 31 + 0x5A) & 0xFF);
        }

        public void ConnectDevice(J2534DeviceInfo device, Action<string> log)
        {
            CurrentDevice = device;
            IsConnected = true;
            AutoPowerEnabled = true;
            log?.Invoke($"[MOCK J2534] Đã kết nối cáp ảo: {device.Name} | Điện áp: 13.8V");
        }

        public void DisconnectDevice(Action<string> log)
        {
            IsChannelConnected = false;
            IsConnected = false;
            CurrentDevice = null;
            log?.Invoke("[MOCK J2534] Đã ngắt kết nối cáp ảo.");
        }

        public void SwitchProtocol(uint protocolId, uint baudRate, bool extendedCan, string pins, Action<string> log)
        {
            IsChannelConnected = true;
            log?.Invoke($"[MOCK J2534] Mở kênh giả lập: Proto={protocolId}, Baud={baudRate}, 29-bit={extendedCan}, Chân={pins}");
        }

        public void DisconnectChannel(Action<string> log) => IsChannelConnected = false;

        public void SetupIso15765Filter(uint txId, uint rxId, bool extendedCan, Action<string> log)
            => log?.Invoke($"[MOCK J2534] Lọc ISO15765: Tx=0x{txId:X}, Rx=0x{rxId:X}");

        public void SetupCanPassFilter(uint rxId, uint mask, bool extendedCan, Action<string> log)
            => log?.Invoke($"[MOCK J2534] Lọc CAN: Rx=0x{rxId:X}, Mask=0x{mask:X}");

        public void ClearBuffers() { }

        public void SendRaw(byte[] payload, uint canId, bool extendedCan) { }

        public List<byte[]> ReadPending(int timeoutMs = 300) => new List<byte[]>();

        public byte[] SendAndReceive(byte[] payload, uint canId, bool extendedCan, int timeoutMs = 2000)
        {
            if (payload == null || payload.Length == 0) return null;
            byte sid = payload[0];

            // UDS 0x10 DiagnosticSessionControl
            if (sid == 0x10) return new byte[] { 0x50, payload.Length > 1 ? payload[1] : (byte)0x01, 0x00, 0x32, 0x01, 0xF4 };

            // UDS 0x22 ReadDataByIdentifier (VIN / PartNo / SW Version)
            if (sid == 0x22 && payload.Length >= 3)
            {
                ushort did = (ushort)((payload[1] << 8) | payload[2]);
                string val = did switch
                {
                    0xF190 => "LVBV3JBB8PN012345",
                    0xF187 => "0281035999-EDC17",
                    0xF189 => "SW-CLONEPCM-V397",
                    _ => "ECU-OK-SIM"
                };
                byte[] ascii = Encoding.ASCII.GetBytes(val);
                byte[] resp = new byte[3 + ascii.Length];
                resp[0] = 0x62; resp[1] = payload[1]; resp[2] = payload[2];
                Buffer.BlockCopy(ascii, 0, resp, 3, ascii.Length);
                return resp;
            }

            // UDS 0x19 ReadDTCInformation
            if (sid == 0x19)
            {
                // Trả về 2 mã lỗi mẫu: P0401 (EGR), P2002 (DPF)
                return new byte[] { 0x59, 0x02, 0xFF, 0x04, 0x01, 0x00, 0x09, 0x20, 0x02, 0x00, 0x08 };
            }

            // UDS 0x14 ClearDiagnosticInformation
            if (sid == 0x14) return new byte[] { 0x54 };

            // UDS 0x27 SecurityAccess (Request Seed / Send Key)
            if (sid == 0x27 && payload.Length >= 2)
            {
                if (payload[1] % 2 == 1)
                    return new byte[] { 0x67, payload[1], 0xA1, 0xB2, 0xC3, 0xD4 };
                _securityUnlocked = true;
                return new byte[] { 0x67, payload[1] };
            }

            // UDS 0x23 ReadMemoryByAddress (đọc flash giả lập)
            if (sid == 0x23 && payload.Length >= 7)
            {
                uint addr = (uint)((payload[2] << 24) | (payload[3] << 16) | (payload[4] << 8) | payload[5]);
                int len = payload[6];
                if (payload.Length >= 8) len = (payload[6] << 8) | payload[7];
                byte[] resp = new byte[1 + len];
                resp[0] = 0x63;
                for (int i = 0; i < len; i++)
                    resp[1 + i] = _virtualFlash[(addr + i) % _virtualFlash.Length];
                return resp;
            }

            // UDS 0x31 RoutineControl (Erase Flash)
            if (sid == 0x31) return _securityUnlocked ? new byte[] { 0x71, 0x01, 0xFF, 0x00, 0x00 } : new byte[] { 0x7F, 0x31, 0x33 };

            // UDS 0x34 RequestDownload
            if (sid == 0x34)
            {
                _flashWriteOffset = 0;
                return new byte[] { 0x74, 0x20, 0x04, 0x00 }; // Max block = 1024
            }

            // UDS 0x36 TransferData
            if (sid == 0x36 && payload.Length >= 2)
            {
                int dataLen = payload.Length - 2;
                if (_flashWriteOffset + dataLen <= _virtualFlash.Length)
                {
                    Buffer.BlockCopy(payload, 2, _virtualFlash, _flashWriteOffset, dataLen);
                    _flashWriteOffset += dataLen;
                }
                return new byte[] { 0x76, payload[1] };
            }

            // UDS 0x37 RequestTransferExit
            if (sid == 0x37) return new byte[] { 0x77 };

            // UDS 0x11 ECUReset
            if (sid == 0x11) return new byte[] { 0x51, 0x01 };

            return new byte[] { (byte)(sid + 0x40) };
        }

        public double ReadBatteryVoltage() => 13.8;

        public void SetPower(bool on12V, bool onT15, Action<string> log)
            => log?.Invoke($"[MOCK AutoPower] Nguồn 12V={(on12V ? "BẬT" : "TẮT")} | T15={(onT15 ? "BẬT" : "TẮT")}");

        public void Dispose() => DisconnectDevice(null);
    }
}
