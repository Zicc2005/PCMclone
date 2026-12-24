using System;
using System.Collections.Generic;
using System.Management;
using System.Text;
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
                    {
                        string viName = TranslatePnPNameToVietnamese(name);
                        found.Add($"{viName} [{devId}]");
                    }
                }
            }
            catch (Exception ex)
            {
                found.Add($"(Không đọc được danh sách thiết bị Windows: {ex.Message})");
            }
            return found;
        }

        private static string TranslatePnPNameToVietnamese(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            return name
                .Replace("蓝牙链接上的标准串行", "Cổng nối tiếp chuẩn qua Bluetooth")
                .Replace("通信端口", "Cổng giao tiếp (COM)")
                .Replace("USB 串行设备", "Thiết bị nối tiếp USB");
        }

        public static async Task<(int ReadyCount, string ReportText)> ProbeAllJ2534Async(List<J2534DeviceInfo> devices, Action<string> log)
        {
            return await Task.Run(() =>
            {
                var sb = new StringBuilder();
                void Emit(string line)
                {
                    sb.AppendLine(line);
                    log?.Invoke(line);
                }

                Emit("=== KẾT QUẢ DÒ PHẦN CỨNG ĐANG CẮM ===");

                var usbList = ListPluggedUsbVciDevices();
                string usbBlob = string.Join("\n", usbList).ToLowerInvariant();

                if (usbList.Count == 0)
                {
                    Emit("[USB/COM] Không thấy thiết bị VCI/COM/Scanmatik nào đang cắm trên Windows.");
                }
                else
                {
                    Emit($"[USB/COM] Phát hiện {usbList.Count} thiết bị liên quan đang cắm:");
                    foreach (var u in usbList)
                        Emit($"   • {u}");
                }

                int readyCount = 0;
                foreach (var dev in devices)
                {
                    if (dev.IsMock) continue;
                    dev.IsPhysicallyDetected = false;

                    // Driver DTS650 / MX2 tự bật hộp thoại tiếng Trung từ bên trong DLL nếu không có cáp USB
                    string lowerName = dev.Name.ToLowerInvariant();
                    if ((lowerName.Contains("dts") || lowerName.Contains("mx2")) && !usbBlob.Contains("dts") && !usbBlob.Contains("mx2"))
                    {
                        Emit($"[J2534 ✖ Chưa cắm] {dev.Name} -> Không thấy phần cứng USB tương ứng đang cắm.");
                        continue;
                    }

                    try
                    {
                        using var adapter = new J2534Adapter();
                        adapter.ConnectDevice(dev, null);
                        double vbatt = adapter.ReadBatteryVoltage();
                        dev.IsPhysicallyDetected = true;
                        readyCount++;
                        Emit($"[J2534 ✅ SẴN SÀNG] {dev.Name} | FW: {adapter.FirmwareVersion} | Điện áp: {vbatt:0.0}V");
                    }
                    catch (Exception ex)
                    {
                        Emit($"[J2534 ✖ Chưa cắm/Lỗi] {dev.Name} -> {ex.Message}");
                    }
                }

                Emit(readyCount > 0
                    ? $"=== TỔNG KẾT: Tìm thấy {readyCount} cáp J2534 thật đang cắm sẵn! ==="
                    : "=== TỔNG KẾT: Không có cáp J2534 thật nào đang cắm vào máy. ===");

                return (readyCount, sb.ToString());
            });
        }
    }
}
