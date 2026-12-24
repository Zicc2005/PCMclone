using System;
using System.Runtime.InteropServices;

namespace ClonePCM.Core.J2534
{
    public static class J2534Const
    {
        // Protocol IDs (SAE J2534-1)
        public const uint J1850VPW = 1;
        public const uint J1850PWM = 2;
        public const uint ISO9141 = 3;
        public const uint ISO14230 = 4;
        public const uint CAN = 5;
        public const uint ISO15765 = 6;
        public const uint CAN_PS = 0x8004;
        public const uint ISO15765_PS = 0x8005;

        // Connect Flags
        public const uint CAN_29BIT_ID = 0x00000100;
        public const uint ISO9141_NO_CHECKSUM = 0x00000200;
        public const uint CAN_ID_BOTH = 0x00000800;

        // Tx Flags
        public const uint ISO15765_FRAME_PAD = 0x00000040;
        public const uint TX_CAN_29BIT_ID = 0x00000100;

        // Filter Types
        public const uint PASS_FILTER = 1;
        public const uint BLOCK_FILTER = 2;
        public const uint FLOW_CONTROL_FILTER = 3;

        // IOCTL IDs
        public const uint GET_CONFIG = 0x01;
        public const uint SET_CONFIG = 0x02;
        public const uint READ_VBATT = 0x03;
        public const uint FIVE_BAUD_INIT = 0x04;
        public const uint FAST_INIT = 0x05;
        public const uint CLEAR_TX_BUFFER = 0x07;
        public const uint CLEAR_RX_BUFFER = 0x08;
        public const uint CLEAR_MSG_FILTERS = 0x0A;

        // Config Parameter IDs
        public const uint DATA_RATE = 0x01;
        public const uint LOOPBACK = 0x03;
        public const uint J1962_PINS = 0x8001;

        // Status Codes
        public const int STATUS_NOERROR = 0x00;
        public const int ERR_BUFFER_EMPTY = 0x10;
        public const int ERR_TIMEOUT = 0x09;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PASSTHRU_MSG
    {
        public uint ProtocolID;
        public uint RxStatus;
        public uint TxFlags;
        public uint Timestamp;
        public uint DataSize;
        public uint ExtraDataIndex;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4128)]
        public byte[] Data;

        public static PASSTHRU_MSG Create(uint protocolId, byte[] payload, uint txFlags = 0)
        {
            var buf = new byte[4128];
            int len = payload != null ? Math.Min(payload.Length, 4128) : 0;
            if (len > 0) Buffer.BlockCopy(payload, 0, buf, 0, len);
            return new PASSTHRU_MSG
            {
                ProtocolID = protocolId,
                TxFlags = txFlags,
                DataSize = (uint)len,
                Data = buf
            };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SCONFIG
    {
        public uint Parameter;
        public uint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SCONFIG_LIST
    {
        public uint NumOfParams;
        public IntPtr ConfigPtr;
    }

    public static class NativeMethods
    {
        public const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hReservedNull, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetDllDirectory(string lpPathName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        public static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FreeLibrary(IntPtr hModule);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruOpenDelegate(IntPtr pName, out uint pDeviceID);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruCloseDelegate(uint DeviceID);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruConnectDelegate(uint DeviceID, uint ProtocolID, uint Flags, uint BaudRate, out uint pChannelID);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruDisconnectDelegate(uint ChannelID);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruReadMsgsDelegate(uint ChannelID, IntPtr pMsg, ref uint pNumMsgs, uint Timeout);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruWriteMsgsDelegate(uint ChannelID, IntPtr pMsg, ref uint pNumMsgs, uint Timeout);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruStartMsgFilterDelegate(uint ChannelID, uint FilterType, IntPtr pMaskMsg, IntPtr pPatternMsg, IntPtr pFlowControlMsg, out uint pFilterID);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruStopMsgFilterDelegate(uint ChannelID, uint FilterID);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruIoctlDelegate(uint HandleID, uint IoctlID, IntPtr pInput, IntPtr pOutput);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruReadVersionDelegate(uint DeviceID, IntPtr pFirmwareVersion, IntPtr pDllVersion, IntPtr pApiVersion);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruGetLastErrorDelegate(IntPtr pErrorDescription);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PassThruSetProgrammingVoltageDelegate(uint DeviceID, uint PinNumber, uint Voltage);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int ExecPrivateCmdDelegate(uint DeviceID, uint CmdID, IntPtr pIn, uint InLen, IntPtr pOut, ref uint OutLen);
}
