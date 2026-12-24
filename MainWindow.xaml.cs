using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClonePCM.Core.Checksum;
using ClonePCM.Core.Files;
using ClonePCM.Core.J2534;
using ClonePCM.Core.Protocols;
using ClonePCM.Core.Updater;
using ClonePCM.Data;
using ClonePCM.Models;
using ClonePCM.Views;
using Microsoft.Win32;

namespace ClonePCM
{
    public partial class MainWindow : Window
    {
        private List<EcuProfile> _allEcus = new List<EcuProfile>();
        private IJ2534Transport _transport;
        private CancellationTokenSource _cts;
        private string _diffBeforePath;
        private string _diffAfterPath;

        public MainWindow()
        {
            InitializeComponent();
            Title = $"ClonePCM Pro v{GitHubAutoUpdater.CurrentVersion} — Chẩn đoán & Nạp ECU J2534 (Tiếng Việt)";
            LoadCatalog();
            RefreshDevices();
            AppendLog("ClonePCM Pro (Tiếng Việt) đã sẵn sàng. Chọn cáp J2534 hoặc cáp Giả lập Test ở thanh trên cùng.");
        }

        private void LoadCatalog()
        {
            _allEcus = EcuCatalog.LoadAll();
            BrandFilterCombo.ItemsSource = EcuCatalog.GetBrands(_allEcus);
            BrandFilterCombo.SelectedIndex = 0;
            ApplyEcuFilter();
        }

        private void RefreshDevices()
        {
            var devs = J2534RegistryScanner.ScanDevices(includeMock: true);
            DeviceCombo.ItemsSource = devs;
            if (devs.Count > 0) DeviceCombo.SelectedIndex = 0;
            AppendLog($"Đã quét thấy {devs.Count} thiết bị J2534 (bao gồm chế độ Giả lập Test).");
        }

        private void ApplyEcuFilter()
        {
            if (_allEcus == null) return;
            string brand = BrandFilterCombo.SelectedItem as string;
            string q = (SearchBox?.Text ?? string.Empty).Trim().ToLowerInvariant();

            var filtered = _allEcus.Where(e =>
                (string.IsNullOrEmpty(brand) || brand == "Tất cả hãng" || e.Brand == brand) &&
                (string.IsNullOrEmpty(q) ||
                 e.Name.ToLowerInvariant().Contains(q) ||
                 e.Mcu.ToLowerInvariant().Contains(q) ||
                 e.Brand.ToLowerInvariant().Contains(q) ||
                 (e.BootloaderFile ?? "").ToLowerInvariant().Contains(q)))
                .ToList();

            EcuListBox.ItemsSource = filtered;
            EcuCountText.Text = $"Hiển thị {filtered.Count} / {_allEcus.Count} dòng ECU (67 bootloader sẵn trong boot.zip)";
            if (filtered.Count > 0 && EcuListBox.SelectedItem == null)
                EcuListBox.SelectedIndex = 0;
        }

        private void FilterChanged(object sender, EventArgs e) => ApplyEcuFilter();

        private void EcuListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var ecu = EcuListBox.SelectedItem as EcuProfile;
            if (ecu == null) return;

            SelectedEcuTitle.Text = ecu.Name;
            SelectedEcuSpecs.Text =
                $"Hãng: {ecu.Brand} | Chip MCU: {ecu.Mcu} | Chế độ: {ecu.Mode}\n" +
                $"Giao thức: {ecu.Protocol} ({ecu.BaudRate} bps) | Chân OBD: {ecu.Pins} | Tx/Rx: {ecu.TxIdHex} / {ecu.RxIdHex}\n" +
                $"Dung lượng chuẩn: {ecu.ExpectedSizeText} | Bootloader: {(string.IsNullOrEmpty(ecu.BootloaderFile) ? "Không cần" : ecu.BootloaderFile)} | Checksum: {ecu.ChecksumBadge}";
            SelectedEcuNote.Text = string.IsNullOrWhiteSpace(ecu.ConfigSourceNote) ? "" : $"Lưu ý: {ecu.ConfigSourceNote}";

            RbChecksumAuto.IsChecked = ecu.ChecksumPolicy == ChecksumPolicy.AutoCalculate;
            RbChecksumSkip.IsChecked = ecu.ChecksumPolicy != ChecksumPolicy.AutoCalculate;

            string img = EcuCatalog.ResolveWiringImagePath(ecu.WiringImage);
            WiringBtn.IsEnabled = !string.IsNullOrEmpty(img);
        }

        private void ScanDevices_Click(object sender, RoutedEventArgs e) => RefreshDevices();

        private async void ProbeDevices_Click(object sender, RoutedEventArgs e)
        {
            if (_transport != null && _transport.IsConnected)
            {
                MessageBox.Show("Hãy bấm 'Ngắt kết nối' trước khi dò toàn bộ cáp.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ProbeBtn.IsEnabled = false;
            try
            {
                var devs = J2534RegistryScanner.ScanDevices(includeMock: true);
                var (ready, report) = await HardwareProbe.ProbeAllJ2534Async(devs, AppendLog);

                devs = devs
                    .OrderByDescending(d => d.IsPhysicallyDetected)
                    .ThenBy(d => d.IsMock)
                    .ThenByDescending(d => d.SupportsAutoPower)
                    .ToList();

                DeviceCombo.ItemsSource = devs;
                if (devs.Count > 0) DeviceCombo.SelectedIndex = 0;

                FooterStatusText.Text = ready > 0
                    ? $"Dò thấy {ready} cáp J2534 thật đang cắm sẵn."
                    : "Không phát hiện cáp J2534 thật nào đang cắm vào máy.";

                MessageBox.Show(report, "Kết quả dò cáp J2534", MessageBoxButton.OK,
                    ready > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            finally
            {
                ProbeBtn.IsEnabled = true;
            }
        }

        private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            UpdateBtn.IsEnabled = false;
            try
            {
                AppendLog($"[Update] Đang kiểm tra phiên bản mới (hiện tại v{GitHubAutoUpdater.CurrentVersion})...");
                var manifest = await GitHubAutoUpdater.CheckForUpdateAsync();
                if (manifest == null || !GitHubAutoUpdater.IsNewerVersion(manifest.Version))
                {
                    AppendLog($"[Update] Bạn đang dùng bản mới nhất (v{GitHubAutoUpdater.CurrentVersion}).");
                    MessageBox.Show($"Bạn đang dùng phiên bản mới nhất (v{GitHubAutoUpdater.CurrentVersion}).", "Cập nhật ClonePCM", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var ask = MessageBox.Show(
                    $"Đã có phiên bản mới: v{manifest.Version} (hiện tại: v{GitHubAutoUpdater.CurrentVersion})\n\nGhi chú: {manifest.Notes}\n\nBạn có muốn tải về và tự động cập nhật ngay không?",
                    "Có bản cập nhật mới", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (ask != MessageBoxResult.Yes) return;

                await GitHubAutoUpdater.DownloadAndApplyUpdateAsync(manifest, SetProgress, AppendLog);
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                AppendLog($"[Update LỖI] {ex.Message}");
                MessageBox.Show($"Không kiểm tra/tải được bản cập nhật:\n{ex.Message}", "Lỗi cập nhật", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                UpdateBtn.IsEnabled = true;
            }
        }

        private void ConnectDevice_Click(object sender, RoutedEventArgs e)
        {
            if (_transport != null && _transport.IsConnected)
            {
                _transport.DisconnectDevice(AppendLog);
                _transport.Dispose();
                _transport = null;
                ConnectBtn.Content = "Kết nối";
                VoltageText.Text = "Điện áp: --.- V";
                PowerModeText.Text = "Nguồn: Chưa kết nối";
                FooterStatusText.Text = "Đã ngắt kết nối cáp J2534.";
                return;
            }

            var dev = DeviceCombo.SelectedItem as J2534DeviceInfo;
            if (dev == null)
            {
                MessageBox.Show("Hãy chọn một cáp J2534 trước.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                _transport = dev.IsMock ? (IJ2534Transport)new MockJ2534Adapter() : new J2534Adapter();
                _transport.ConnectDevice(dev, AppendLog);
                double vbatt = _transport.ReadBatteryVoltage();
                VoltageText.Text = $"Điện áp: {vbatt:0.0} V";
                PowerModeText.Text = _transport.AutoPowerEnabled ? "Nguồn: AutoPower (T15)" : "Nguồn: Thủ công (Manual)";
                ConnectBtn.Content = "Ngắt kết nối";
                FooterStatusText.Text = $"Đang kết nối: {dev.Name}";
            }
            catch (Exception ex)
            {
                AppendLog($"[LỖI KẾT NỐI] {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi kết nối cáp J2534", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void ReadEcuInfo_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureReady(out var ecu)) return;
            BeginOp();
            try
            {
                var engine = new EcuFlashEngine(_transport);
                var info = await engine.ReadEcuInfoAsync(ecu, AppendLog, _cts.Token);
                FooterStatusText.Text = $"Đọc thông tin ECU hoàn tất ({info.Count} trường).";
            }
            catch (Exception ex) { HandleOpError(ex); }
            finally { EndOp(); }
        }

        private async void ReadDtcs_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureReady(out var ecu)) return;
            BeginOp();
            try
            {
                var engine = new EcuFlashEngine(_transport);
                var dtcs = await engine.ReadDtcsAsync(ecu, AppendLog, _cts.Token);
                DtcGrid.ItemsSource = dtcs;
                FooterStatusText.Text = $"Đã đọc {dtcs.Count} mã lỗi từ ECU.";
            }
            catch (Exception ex) { HandleOpError(ex); }
            finally { EndOp(); }
        }

        private async void ClearDtcs_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureReady(out var ecu)) return;
            BeginOp();
            try
            {
                var engine = new EcuFlashEngine(_transport);
                bool ok = await engine.ClearDtcsAsync(ecu, AppendLog, _cts.Token);
                if (ok) DtcGrid.ItemsSource = null;
                FooterStatusText.Text = ok ? "Đã xóa mã lỗi thành công." : "Xóa mã lỗi thất bại.";
            }
            catch (Exception ex) { HandleOpError(ex); }
            finally { EndOp(); }
        }

        private async void ReadFlash_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureReady(out var ecu)) return;

            var sfd = new SaveFileDialog
            {
                Title = "Lưu file Flash gốc (.bin)",
                Filter = "Binary Firmware (*.bin)|*.bin",
                FileName = $"{ecu.Id}_{DateTime.Now:yyyyMMdd_HHmm}.bin"
            };
            if (sfd.ShowDialog() != true) return;

            BeginOp();
            try
            {
                var engine = new EcuFlashEngine(_transport);
                var res = await engine.ReadFlashAsync(ecu, sfd.FileName, AppendLog, SetProgress, _cts.Token);
                FooterStatusText.Text = res.Summary;
                MessageBox.Show($"{res.Summary}\nFile: {res.OutputFilePath}", "Đọc ECU thành công", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { HandleOpError(ex); }
            finally { EndOp(); }
        }

        private async void WriteFlash_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureReady(out var ecu)) return;

            var ofd = new OpenFileDialog
            {
                Title = "Chọn file nạp ECU (.bin / .hex / .s19 / .zip)",
                Filter = "Firmware ECU (*.bin;*.hex;*.s19;*.mot;*.zip)|*.bin;*.hex;*.s19;*.mot;*.zip|Tất cả (*.*)|*.*"
            };
            if (ofd.ShowDialog() != true) return;

            string pwdFile = null;
            if (ecu.RequiresPasswordFile)
            {
                var pwdDlg = new OpenFileDialog
                {
                    Title = "Chọn file Password ECU (.bin) cho SID208/SID209",
                    Filter = "Password BIN (*.bin)|*.bin"
                };
                if (pwdDlg.ShowDialog() != true) return;
                pwdFile = pwdDlg.FileName;
            }

            bool autoChecksum = RbChecksumAuto.IsChecked == true;
            var confirm = MessageBox.Show(
                $"Xác nhận NẠP ECU?\n\nECU: {ecu.Name}\nFile: {Path.GetFileName(ofd.FileName)}\nChecksum: {(autoChecksum ? $"Tự động tính ({ecu.ChecksumAlgorithm})" : "Bỏ qua (File zin / Đã checksum)")}\n\nLưu ý: Giữ ổn định nguồn điện 12V-14V trong suốt quá trình nạp!",
                "Xác nhận nạp ECU", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            BeginOp();
            try
            {
                var engine = new EcuFlashEngine(_transport);
                var res = await engine.WriteFlashAsync(ecu, ofd.FileName, autoChecksum, pwdFile, AppendLog, SetProgress, _cts.Token);
                FooterStatusText.Text = res.Summary;
                MessageBox.Show(res.Summary, "Nạp ECU thành công", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { HandleOpError(ex); }
            finally { EndOp(); }
        }

        private void CancelOp_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            AppendLog("[HỦY] Đang yêu cầu dừng thao tác...");
        }

        private void OpenWiring_Click(object sender, RoutedEventArgs e)
        {
            var ecu = EcuListBox.SelectedItem as EcuProfile;
            if (ecu == null) return;
            string path = EcuCatalog.ResolveWiringImagePath(ecu.WiringImage);
            if (string.IsNullOrEmpty(path))
            {
                MessageBox.Show("Dòng ECU này chưa có ảnh sơ đồ đấu dây đi kèm.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var win = new WiringDiagramWindow(ecu.Name, path) { Owner = this };
            win.ShowDialog();
        }

        private void ConvertAndChecksumFile_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Title = "Chọn file cần chuyển đổi / tính Checksum",
                Filter = "Firmware (*.bin;*.hex;*.s19;*.mot;*.zip)|*.bin;*.hex;*.s19;*.mot;*.zip"
            };
            if (ofd.ShowDialog() != true) return;

            try
            {
                string alg = (ChecksumAlgCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "CRC32";
                var logs = new List<string>();
                byte[] data = FirmwareFileConverter.LoadFirmware(ofd.FileName, 0, s => logs.Add(s));
                var cs = ChecksumEngine.Process(data, alg, enableAutoChecksum: alg != "None");
                logs.Add(cs.Message);

                var sfd = new SaveFileDialog
                {
                    Title = "Lưu file .bin đầu ra",
                    Filter = "Binary (*.bin)|*.bin",
                    FileName = Path.GetFileNameWithoutExtension(ofd.FileName) + $"_{alg}.bin"
                };
                if (sfd.ShowDialog() == true)
                {
                    File.WriteAllBytes(sfd.FileName, data);
                    logs.Add($"Đã lưu file: {sfd.FileName} ({data.Length:N0} bytes)");
                }
                ConverterOutputBox.Text = string.Join(Environment.NewLine, logs);
            }
            catch (Exception ex)
            {
                ConverterOutputBox.Text = $"LỖI: {ex.Message}";
            }
        }

        private void PickBeforeFile_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog { Title = "Chọn File Trước (Zin gốc)", Filter = "BIN (*.bin)|*.bin|*.*|*.*" };
            if (ofd.ShowDialog() == true) { _diffBeforePath = ofd.FileName; UpdateDiffLabel(); }
        }

        private void PickAfterFile_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog { Title = "Chọn File Sau (Đã sửa / Đã Checksum)", Filter = "BIN (*.bin)|*.bin|*.*|*.*" };
            if (ofd.ShowDialog() == true) { _diffAfterPath = ofd.FileName; UpdateDiffLabel(); }
        }

        private void UpdateDiffLabel() =>
            DiffFilesText.Text = $"Trước: {(string.IsNullOrEmpty(_diffBeforePath) ? "(chưa chọn)" : Path.GetFileName(_diffBeforePath))}  |  Sau: {(string.IsNullOrEmpty(_diffAfterPath) ? "(chưa chọn)" : Path.GetFileName(_diffAfterPath))}";

        private void RunDiffAnalyzer_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_diffBeforePath) || string.IsNullOrEmpty(_diffAfterPath))
            {
                MessageBox.Show("Hãy chọn đủ cả 2 file Trước và Sau.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            byte[] b1 = File.ReadAllBytes(_diffBeforePath);
            byte[] b2 = File.ReadAllBytes(_diffAfterPath);
            var blocks = BinaryDiffAnalyzer.Compare(b1, b2);
            DiffGrid.ItemsSource = blocks;
            FooterStatusText.Text = $"Phát hiện {blocks.Count} vùng khác biệt giữa 2 file.";
        }

        private void GoDiagnostics_Click(object sender, MouseButtonEventArgs e) => MainTabs.SelectedIndex = 2;
        private void GoProgrammer_Click(object sender, MouseButtonEventArgs e) => MainTabs.SelectedIndex = 1;
        private void GoChecksum_Click(object sender, MouseButtonEventArgs e) => MainTabs.SelectedIndex = 3;

        private bool EnsureReady(out EcuProfile ecu)
        {
            ecu = EcuListBox.SelectedItem as EcuProfile ?? _allEcus.FirstOrDefault();
            if (ecu == null)
            {
                MessageBox.Show("Chưa có cấu hình ECU nào.", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (_transport == null || !_transport.IsConnected)
            {
                MessageBox.Show("Chưa kết nối cáp J2534. Hãy bấm nút 'Kết nối' ở thanh trên cùng trước.", "Chưa kết nối cáp", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        private void BeginOp()
        {
            _cts = new CancellationTokenSource();
            CancelOpBtn.IsEnabled = true;
            SetProgress(0);
        }

        private void EndOp()
        {
            CancelOpBtn.IsEnabled = false;
            _cts?.Dispose();
            _cts = null;
        }

        private void HandleOpError(Exception ex)
        {
            AppendLog($"[LỖI] {ex.Message}");
            FooterStatusText.Text = $"Lỗi: {ex.Message}";
            MessageBox.Show(ex.Message, "Thao tác thất bại", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void SetProgress(int pct) => Dispatcher.Invoke(() =>
        {
            FlashProgressBar.Value = pct;
            ProgressPercentText.Text = $"{pct}%";
        });

        private void AppendLog(string msg) => Dispatcher.Invoke(() =>
        {
            LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
            LogTextBox.ScrollToEnd();
        });

        protected override void OnClosed(EventArgs e)
        {
            _transport?.Dispose();
            base.OnClosed(e);
        }
    }
}
