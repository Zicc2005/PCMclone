using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClonePCM.Models;
using Microsoft.Win32;

namespace ClonePCM.Core.J2534
{
    public static class J2534RegistryScanner
    {
        private static readonly string[] AutoPowerKeywords =
        {
            "scanmatik", "sm2", "sm3", "abtx-flash", "ecu-pgmr"
        };

        public static List<J2534DeviceInfo> ScanDevices(bool includeMock = true)
        {
            var devices = new List<J2534DeviceInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var views = new[] { RegistryView.Registry32, RegistryView.Registry64 };
            var regPaths = new[]
            {
                @"SOFTWARE\PassThruSupport.04.04",
                @"SOFTWARE\PassThruSupport.05.00"
            };

            foreach (var view in views)
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    foreach (var path in regPaths)
                    {
                        using var root = hklm.OpenSubKey(path);
                        if (root != null)
                            ScanSubKeyRecursive(root, string.Empty, 0, devices, seen);
                    }
                }
                catch
                {
                    // Bỏ qua nếu không truy cập được nhánh Registry
                }
            }

            // Ưu tiên đưa cáp AutoPower (Scanmatik SM2/SM3/ABTX/ECU-PGMR) lên đầu danh sách
            devices = devices
                .OrderByDescending(d => d.SupportsAutoPower)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (includeMock)
            {
                devices.Add(new J2534DeviceInfo
                {
                    Name = "ClonePCM Virtual J2534 (SM2/OBD)",
                    Vendor = "ClonePCM Simulator",
                    FunctionLibrary = "MOCK",
                    SupportsCan = true,
                    SupportsIso15765 = true,
                    SupportsIso14230 = true,
                    SupportsAutoPower = true,
                    IsMock = true
                });
            }

            return devices;
        }

        private static void ScanSubKeyRecursive(
            RegistryKey key,
            string parentKeyName,
            int depth,
            List<J2534DeviceInfo> devices,
            HashSet<string> seen)
        {
            if (depth > 3) return;

            string dll = key.GetValue("FunctionLibrary") as string;
            if (!string.IsNullOrWhiteSpace(dll))
            {
                string name = key.GetValue("Name") as string;
                if (string.IsNullOrWhiteSpace(name))
                    name = string.IsNullOrWhiteSpace(parentKeyName) ? Path.GetFileNameWithoutExtension(dll) : parentKeyName;

                string vendor = key.GetValue("Vendor") as string ?? string.Empty;
                string dedupKey = $"{name}|{dll}";

                if (seen.Add(dedupKey))
                {
                    bool autoPower = false;
                    string lower = $"{name} {vendor} {Path.GetFileName(dll)}".ToLowerInvariant();
                    foreach (var kw in AutoPowerKeywords)
                    {
                        if (lower.Contains(kw))
                        {
                            autoPower = true;
                            break;
                        }
                    }

                    devices.Add(new J2534DeviceInfo
                    {
                        Name = name,
                        Vendor = vendor,
                        FunctionLibrary = dll,
                        SupportsCan = Convert.ToInt32(key.GetValue("CAN") ?? 0) != 0,
                        SupportsIso15765 = Convert.ToInt32(key.GetValue("ISO15765") ?? 0) != 0,
                        SupportsIso14230 = Convert.ToInt32(key.GetValue("ISO14230") ?? 0) != 0,
                        SupportsAutoPower = autoPower,
                        IsMock = false
                    });
                }
            }

            foreach (var subName in key.GetSubKeyNames())
            {
                try
                {
                    using var sub = key.OpenSubKey(subName);
                    if (sub != null)
                        ScanSubKeyRecursive(sub, subName, depth + 1, devices, seen);
                }
                catch { }
            }
        }
    }
}
