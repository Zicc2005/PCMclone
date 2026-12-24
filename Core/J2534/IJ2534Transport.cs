using System;
using System.Collections.Generic;
using ClonePCM.Models;

namespace ClonePCM.Core.J2534
{
    public interface IJ2534Transport : IDisposable
    {
        bool IsConnected { get; }
        bool IsChannelConnected { get; }
        bool AutoPowerEnabled { get; set; }
        J2534DeviceInfo CurrentDevice { get; }
        string FirmwareVersion { get; }
        string DllVersion { get; }

        void ConnectDevice(J2534DeviceInfo device, Action<string> log);
        void DisconnectDevice(Action<string> log);

        void SwitchProtocol(uint protocolId, uint baudRate, bool extendedCan, string pins, Action<string> log);
        void DisconnectChannel(Action<string> log);

        void SetupIso15765Filter(uint txId, uint rxId, bool extendedCan, Action<string> log);
        void SetupCanPassFilter(uint rxId, uint mask, bool extendedCan, Action<string> log);
        void ClearBuffers();

        byte[] SendAndReceive(byte[] payload, uint canId, bool extendedCan, int timeoutMs = 2000);
        void SendRaw(byte[] payload, uint canId, bool extendedCan);
        List<byte[]> ReadPending(int timeoutMs = 300);

        double ReadBatteryVoltage();
        void SetPower(bool on12V, bool onT15, Action<string> log);
    }
}
