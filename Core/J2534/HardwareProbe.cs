using System;
using System.Collections.Generic;
using System.Management;
using System.Threading.Tasks;
using ClonePCM.Models;

namespace ClonePCM.Core.J2534
{
    public static class HardwareProbe
    {
        private static readonly string[] UsbVciKeywords =
        {
            "scanmatik", "sm2", "sm3", "j2534", "vci", "obd", "can", "kvaser", "peak", "pcan",
            "tactrix", "openport", "dts", "nemesis", "partech", "rp1210", "ftdi", "ch340", "cp210", "usb serial", "com"
        };

        public static List<string> ListPluggedUsbVciDevices()
        {
            var found = new List<string>();
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, DeviceID, Status FROM Win32_PnPEntity WHERE Status = 'OK'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString() ?? "";
                    string devId = obj["DeviceID"]?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    string lower = (name + " " + devId).ToLowerInvariant();
                    bool match = false;
                    foreach (var kw in UsbVciKeywords)
                    {
                        if (lower.Contains(kw)) { match = true; break; }
                    }
                    if (match)
                        found.Add($"{name} [{devId}]");
                }
            }
            catch (Exception ex)
            {
                found.Add($"(Không đọc được WMI PnP: {ex.Message})");
            }
            return found;
        }

        public static async Task<int> ProbeAllJ2534Async(List<J2534DeviceInfo> devices, Action<string> log)
        {
            return await Task.Run(() =>
            {
                log?.Invoke("=== BẮT ĐẦU DÒ PHẦN CỨNG ĐANG CẮM ===");

                var usbList = ListPluggedUsbVciDevices();
                if (usbList.Count == 0)
                {
                    log?.Invoke("[USB/COM] Không thấy thiết bị VCI/COM/Scanmatik nào đang cắm trên Windows.");
                }
                else
                {
                    log?.Invoke($"[USB/COM] Phát hiện {usbList.Count} thiết bị liên quan đang cắm:");
                    foreach (var u in usbList)
                        log?.Invoke($"   • {u}");
                }

                int readyCount = 0;
                foreach (var dev in devices)
                {
                    if (dev.IsMock) continue;
                    dev.IsPhysicallyDetected = false;

                    try
                    {
                        using var adapter = new J2534Adapter();
                        adapter.ConnectDevice(dev, null);
                        double vbatt = adapter.ReadBatteryVoltage();
                        dev.IsPhysicallyDetected = true;
                        readyCount++;
                        log?.Invoke($"[J2534 ✅ SẴN SÀNG] {dev.Name} | FW: {adapter.FirmwareVersion} | Điện áp: {vbatt:0.0}V");
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke($"[J2534 ✖ Chưa cắm/Lỗi] {dev.Name} -> {ex.Message}");
                    }
                }

                log?.Invoke(readyCount > 0
                    ? $"=== KẾT QUẢ: Tìm thấy {readyCount} cáp J2534 thật đang cắm sẵn! ==="
                    : "=== KẾT QUẢ: Không có cáp J2534 thật nào đang cắm (hoặc đang bị phần mềm khác giữ cổng). ===");

                return readyCount;
            });
        }
    }
}
