using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ClonePCM.Models;

namespace ClonePCM.Core.J2534
{
    public class J2534Adapter : IJ2534Transport
    {
        private IntPtr _hLib = IntPtr.Zero;
        private uint _deviceId;
        private uint _channelId;
        private uint _currentProtocol;
        private bool _hasPrivateCmd;

        private PassThruOpenDelegate _open;
        private PassThruCloseDelegate _close;
        private PassThruConnectDelegate _connect;
        private PassThruDisconnectDelegate _disconnect;
        private PassThruReadMsgsDelegate _readMsgs;
        private PassThruWriteMsgsDelegate _writeMsgs;
        private PassThruStartMsgFilterDelegate _startFilter;
        private PassThruStopMsgFilterDelegate _stopFilter;
        private PassThruIoctlDelegate _ioctl;
        private PassThruReadVersionDelegate _readVersion;
        private PassThruGetLastErrorDelegate _getLastError;
        private PassThruSetProgrammingVoltageDelegate _setVoltage;
        private ExecPrivateCmdDelegate _execPrivateCmd;

        public bool IsConnected { get; private set; }
        public bool IsChannelConnected { get; private set; }
        public bool AutoPowerEnabled { get; set; }
        public J2534DeviceInfo CurrentDevice { get; private set; }
        public string FirmwareVersion { get; private set; } = "N/A";
        public string DllVersion { get; private set; } = "N/A";

        public void ConnectDevice(J2534DeviceInfo device, Action<string> log)
        {
            DisconnectDevice(log);

            if (!File.Exists(device.FunctionLibrary))
                throw new FileNotFoundException($"Không tìm thấy driver J2534 DLL: {device.FunctionLibrary}");

            string dllDir = Path.GetDirectoryName(device.FunctionLibrary);
            if (!string.IsNullOrEmpty(dllDir))
                NativeMethods.SetDllDirectory(dllDir);
            try
            {
                _hLib = NativeMethods.LoadLibraryEx(device.FunctionLibrary, IntPtr.Zero, NativeMethods.LOAD_WITH_ALTERED_SEARCH_PATH);
                if (_hLib == IntPtr.Zero)
                    throw new InvalidOperationException($"Không nạp được DLL 32-bit: {device.FunctionLibrary} (Win32 Error: {Marshal.GetLastWin32Error()})");

                _open = GetProc<PassThruOpenDelegate>("PassThruOpen");
                _close = GetProc<PassThruCloseDelegate>("PassThruClose");
                _connect = GetProc<PassThruConnectDelegate>("PassThruConnect");
                _disconnect = GetProc<PassThruDisconnectDelegate>("PassThruDisconnect");
                _readMsgs = GetProc<PassThruReadMsgsDelegate>("PassThruReadMsgs");
                _writeMsgs = GetProc<PassThruWriteMsgsDelegate>("PassThruWriteMsgs");
                _startFilter = GetProc<PassThruStartMsgFilterDelegate>("PassThruStartMsgFilter");
                _stopFilter = GetProc<PassThruStopMsgFilterDelegate>("PassThruStopMsgFilter");
                _ioctl = GetProc<PassThruIoctlDelegate>("PassThruIoctl");
                _readVersion = GetProc<PassThruReadVersionDelegate>("PassThruReadVersion");
                _getLastError = GetProc<PassThruGetLastErrorDelegate>("PassThruGetLastError");
                _setVoltage = GetProcOptional<PassThruSetProgrammingVoltageDelegate>("PassThruSetProgrammingVoltage");
                _execPrivateCmd = GetProcOptional<ExecPrivateCmdDelegate>("ExecPrivateCmd");
                _hasPrivateCmd = _execPrivateCmd != null;

                int rc = _open(IntPtr.Zero, out _deviceId);
                if (rc != J2534Const.STATUS_NOERROR && !string.IsNullOrWhiteSpace(device.Name))
                {
                    IntPtr pName = Marshal.StringToHGlobalAnsi(device.Name);
                    try
                    {
                        int rc2 = _open(pName, out _deviceId);
                        if (rc2 == J2534Const.STATUS_NOERROR) rc = rc2;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pName);
                    }
                }
                if (rc != J2534Const.STATUS_NOERROR)
                    throw new InvalidOperationException($"PassThruOpen thất bại (Mã {rc}) [{device.FunctionLibrary}]: {ReadLastErrorText()}");
            }
            finally
            {
                NativeMethods.SetDllDirectory(null);
            }

            CurrentDevice = device;
            IsConnected = true;
            AutoPowerEnabled = device.SupportsAutoPower;

            ReadVersionInfo();
            log?.Invoke($"[J2534] Đã mở cáp: {device.Name} | FW: {FirmwareVersion} | DLL: {DllVersion}");
            if (!device.SupportsAutoPower)
                log?.Invoke("[J2534] Cáp không hỗ trợ AutoPower -> chuyển sang chế độ Nguồn Thủ Công (ManualPower).");
        }

        public void DisconnectDevice(Action<string> log)
        {
            DisconnectChannel(log);
            if (IsConnected && _close != null)
            {
                try { _close(_deviceId); } catch { }
            }
            IsConnected = false;
            if (_hLib != IntPtr.Zero)
            {
                NativeMethods.FreeLibrary(_hLib);
                _hLib = IntPtr.Zero;
            }
            CurrentDevice = null;
        }

        public void SwitchProtocol(uint protocolId, uint baudRate, bool extendedCan, string pins, Action<string> log)
        {
            if (!IsConnected) throw new InvalidOperationException("Chưa kết nối cáp J2534.");
            DisconnectChannel(log);

            uint flags = extendedCan ? J2534Const.CAN_29BIT_ID : 0;
            int rc = _connect(_deviceId, protocolId, flags, baudRate, out _channelId);
            if (rc != J2534Const.STATUS_NOERROR)
                throw new InvalidOperationException($"PassThruConnect thất bại (Proto={protocolId}, Baud={baudRate}, RC={rc}): {ReadLastErrorText()}");

            _currentProtocol = protocolId;
            IsChannelConnected = true;
            ClearBuffers();
            log?.Invoke($"[J2534] Đã kết nối kênh: Protocol={protocolId}, Baud={baudRate}, 29-bit={extendedCan}, Chân={pins}");
        }

        public void DisconnectChannel(Action<string> log)
        {
            if (IsChannelConnected && _disconnect != null)
            {
                try
                {
                    _ioctl?.Invoke(_channelId, J2534Const.CLEAR_MSG_FILTERS, IntPtr.Zero, IntPtr.Zero);
                    _disconnect(_channelId);
                }
                catch { }
            }
            IsChannelConnected = false;
        }

        public void SetupIso15765Filter(uint txId, uint rxId, bool extendedCan, Action<string> log)
        {
            if (!IsChannelConnected) return;
            _ioctl(_channelId, J2534Const.CLEAR_MSG_FILTERS, IntPtr.Zero, IntPtr.Zero);

            uint txFlags = J2534Const.ISO15765_FRAME_PAD | (extendedCan ? J2534Const.TX_CAN_29BIT_ID : 0);
            byte[] maskBytes = { 0xFF, 0xFF, 0xFF, 0xFF };
            byte[] patternBytes = ToBigEndianId(rxId);
            byte[] flowBytes = ToBigEndianId(txId);

            var maskMsg = PASSTHRU_MSG.Create(_currentProtocol, maskBytes, txFlags);
            var patternMsg = PASSTHRU_MSG.Create(_currentProtocol, patternBytes, txFlags);
            var flowMsg = PASSTHRU_MSG.Create(_currentProtocol, flowBytes, txFlags);

            IntPtr pMask = AllocMsg(maskMsg);
            IntPtr pPat = AllocMsg(patternMsg);
            IntPtr pFlow = AllocMsg(flowMsg);
            try
            {
                int rc = _startFilter(_channelId, J2534Const.FLOW_CONTROL_FILTER, pMask, pPat, pFlow, out uint filterId);
                if (rc != J2534Const.STATUS_NOERROR)
                    throw new InvalidOperationException($"StartMsgFilter ISO15765 thất bại (RC={rc}): {ReadLastErrorText()}");
                log?.Invoke($"[J2534] Đã cài bộ lọc ISO15765: Tx=0x{txId:X}, Rx=0x{rxId:X} (FilterID={filterId})");
            }
            finally
            {
                Marshal.FreeHGlobal(pMask);
                Marshal.FreeHGlobal(pPat);
                Marshal.FreeHGlobal(pFlow);
            }
        }

        public void SetupCanPassFilter(uint rxId, uint mask, bool extendedCan, Action<string> log)
        {
            if (!IsChannelConnected) return;
            _ioctl(_channelId, J2534Const.CLEAR_MSG_FILTERS, IntPtr.Zero, IntPtr.Zero);

            uint txFlags = extendedCan ? J2534Const.TX_CAN_29BIT_ID : 0;
            var maskMsg = PASSTHRU_MSG.Create(_currentProtocol, ToBigEndianId(mask), txFlags);
            var patMsg = PASSTHRU_MSG.Create(_currentProtocol, ToBigEndianId(rxId), txFlags);

            IntPtr pMask = AllocMsg(maskMsg);
            IntPtr pPat = AllocMsg(patMsg);
            try
            {
                int rc = _startFilter(_channelId, J2534Const.PASS_FILTER, pMask, pPat, IntPtr.Zero, out uint filterId);
                if (rc != J2534Const.STATUS_NOERROR)
                    throw new InvalidOperationException($"StartMsgFilter CAN thất bại (RC={rc}): {ReadLastErrorText()}");
                log?.Invoke($"[J2534] Đã cài bộ lọc CAN: Rx=0x{rxId:X}, Mask=0x{mask:X} (FilterID={filterId})");
            }
            finally
            {
                Marshal.FreeHGlobal(pMask);
                Marshal.FreeHGlobal(pPat);
            }
        }

        public void ClearBuffers()
        {
            if (!IsChannelConnected) return;
            _ioctl(_channelId, J2534Const.CLEAR_TX_BUFFER, IntPtr.Zero, IntPtr.Zero);
            _ioctl(_channelId, J2534Const.CLEAR_RX_BUFFER, IntPtr.Zero, IntPtr.Zero);
        }

        public void SendRaw(byte[] payload, uint canId, bool extendedCan)
        {
            if (!IsChannelConnected) throw new InvalidOperationException("Chưa mở kênh giao thức.");
            byte[] full = new byte[4 + payload.Length];
            Buffer.BlockCopy(ToBigEndianId(canId), 0, full, 0, 4);
            Buffer.BlockCopy(payload, 0, full, 4, payload.Length);

            uint txFlags = (_currentProtocol == J2534Const.ISO15765 ? J2534Const.ISO15765_FRAME_PAD : 0)
                           | (extendedCan ? J2534Const.TX_CAN_29BIT_ID : 0);

            var msg = PASSTHRU_MSG.Create(_currentProtocol, full, txFlags);
            IntPtr pMsg = AllocMsg(msg);
            try
            {
                uint num = 1;
                int rc = _writeMsgs(_channelId, pMsg, ref num, 1000);
                if (rc != J2534Const.STATUS_NOERROR)
                    throw new InvalidOperationException($"PassThruWriteMsgs thất bại (RC={rc}): {ReadLastErrorText()}");
            }
            finally
            {
                Marshal.FreeHGlobal(pMsg);
            }
        }

        public byte[] SendAndReceive(byte[] payload, uint canId, bool extendedCan, int timeoutMs = 2000)
        {
            SendRaw(payload, canId, extendedCan);
            var msgs = ReadPending(timeoutMs);
            return msgs.Count > 0 ? msgs[msgs.Count - 1] : null;
        }

        public List<byte[]> ReadPending(int timeoutMs = 300)
        {
            var results = new List<byte[]>();
            if (!IsChannelConnected) return results;

            int msgSize = Marshal.SizeOf(typeof(PASSTHRU_MSG));
            IntPtr pMsg = Marshal.AllocHGlobal(msgSize);
            try
            {
                uint num = 1;
                int rc = _readMsgs(_channelId, pMsg, ref num, (uint)timeoutMs);
                if (rc == J2534Const.STATUS_NOERROR && num > 0)
                {
                    var rx = Marshal.PtrToStructure<PASSTHRU_MSG>(pMsg);
                    if (rx.DataSize > 4)
                    {
                        byte[] body = new byte[rx.DataSize - 4];
                        Buffer.BlockCopy(rx.Data, 4, body, 0, body.Length);
                        results.Add(body);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pMsg);
            }
            return results;
        }

        public double ReadBatteryVoltage()
        {
            if (!IsConnected || _ioctl == null) return 0;
            IntPtr pMv = Marshal.AllocHGlobal(4);
            try
            {
                int rc = _ioctl(_deviceId, J2534Const.READ_VBATT, IntPtr.Zero, pMv);
                if (rc == J2534Const.STATUS_NOERROR)
                {
                    uint mv = (uint)Marshal.ReadInt32(pMv);
                    return mv / 1000.0;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pMv);
            }
            return 0;
        }

        public void SetPower(bool on12V, bool onT15, Action<string> log)
        {
            if (!IsConnected) return;
            if (AutoPowerEnabled && _hasPrivateCmd)
            {
                // Lệnh private cho SM2/SM3 (nếu driver hỗ trợ ExecPrivateCmd)
                byte[] cmd = { (byte)(on12V ? 1 : 0), (byte)(onT15 ? 1 : 0) };
                IntPtr pIn = Marshal.AllocHGlobal(cmd.Length);
                Marshal.Copy(cmd, 0, pIn, cmd.Length);
                uint outLen = 0;
                try
                {
                    _execPrivateCmd(_deviceId, 0x0001, pIn, (uint)cmd.Length, IntPtr.Zero, ref outLen);
                    log?.Invoke($"[AutoPower] Đã gửi lệnh nguồn cáp SM2/SM3: 12V={(on12V ? "BẬT" : "TẮT")}, T15={(onT15 ? "BẬT" : "TẮT")}");
                    return;
                }
                finally
                {
                    Marshal.FreeHGlobal(pIn);
                }
            }

            if (_setVoltage != null)
            {
                uint mv = onT15 ? 12000u : 0xFFFFFFFFu;
                _setVoltage(_deviceId, 16, mv);
            }
            log?.Invoke($"[ManualPower] Hãy {(onT15 ? "BẬT" : "TẮT")} công tắc nguồn T15/12V trên dây bench.");
        }

        private void ReadVersionInfo()
        {
            IntPtr pFw = Marshal.AllocHGlobal(256);
            IntPtr pDll = Marshal.AllocHGlobal(256);
            IntPtr pApi = Marshal.AllocHGlobal(256);
            try
            {
                if (_readVersion(_deviceId, pFw, pDll, pApi) == J2534Const.STATUS_NOERROR)
                {
                    FirmwareVersion = Marshal.PtrToStringAnsi(pFw) ?? "N/A";
                    DllVersion = Marshal.PtrToStringAnsi(pDll) ?? "N/A";
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pFw);
                Marshal.FreeHGlobal(pDll);
                Marshal.FreeHGlobal(pApi);
            }
        }

        private string ReadLastErrorText()
        {
            if (_getLastError == null) return string.Empty;
            IntPtr pErr = Marshal.AllocHGlobal(256);
            try
            {
                _getLastError(pErr);
                return Marshal.PtrToStringAnsi(pErr) ?? string.Empty;
            }
            finally
            {
                Marshal.FreeHGlobal(pErr);
            }
        }

        private T GetProc<T>(string name) where T : Delegate
        {
            IntPtr p = NativeMethods.GetProcAddress(_hLib, name);
            if (p == IntPtr.Zero) throw new MissingMethodException($"Driver J2534 thiếu hàm {name}");
            return Marshal.GetDelegateForFunctionPointer<T>(p);
        }

        private T GetProcOptional<T>(string name) where T : Delegate
        {
            IntPtr p = NativeMethods.GetProcAddress(_hLib, name);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
        }

        private static byte[] ToBigEndianId(uint id) => new[]
        {
            (byte)((id >> 24) & 0xFF),
            (byte)((id >> 16) & 0xFF),
            (byte)((id >> 8) & 0xFF),
            (byte)(id & 0xFF)
        };

        private static IntPtr AllocMsg(PASSTHRU_MSG msg)
        {
            IntPtr ptr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(PASSTHRU_MSG)));
            Marshal.StructureToPtr(msg, ptr, false);
            return ptr;
        }

        public void Dispose() => DisconnectDevice(null);
    }
}
