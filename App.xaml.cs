using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using ClonePCM.Tests;

namespace ClonePCM
{
    public partial class App : Application
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        private void Application_Startup(object sender, StartupEventArgs e)
        {
            if (e.Args.Any(a => a.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
            {
                AttachConsole(-1);
                int code = System.Threading.Tasks.Task.Run(() => SelfTestRunner.RunAll()).GetAwaiter().GetResult();
                Shutdown(code);
                return;
            }

            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var win = new MainWindow();
            win.Show();
        }
    }
}
