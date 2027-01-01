using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using LanWebcam.VirtualCamera;

namespace LanWebcam.Tests
{
    /// <summary>
    /// Opens the real MainForm off-screen, pumps its message loop for a short
    /// time, renders it with DrawToBitmap for a visual check, then closes it.
    /// </summary>
    internal static class FormSmokeTest
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string outputPath = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ui-smoke.png");
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (MainForm form = new MainForm())
                {
                    form.ShowInTaskbar = false;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-10000, -10000);
                    form.Show();

                    DateTime end = DateTime.UtcNow.AddSeconds(2);
                    while (DateTime.UtcNow < end)
                    {
                        Application.DoEvents();
                        Thread.Sleep(50);
                    }

                    using (Bitmap bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                        bitmap.Save(outputPath, ImageFormat.Png);
                    }
                    form.Close();
                }

                VirtualCameraRegistration.UninstallForCurrentUser();
                Console.WriteLine("FORM OK: " + outputPath);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FORM FAILED: " + ex);
                VirtualCameraRegistration.UninstallForCurrentUser();
                return 1;
            }
        }
    }
}
